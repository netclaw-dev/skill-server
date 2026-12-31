// -----------------------------------------------------------------------
// <copyright file="PluginSourceSync.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SkillServer.Data;

namespace SkillServer.Services;

internal sealed class PluginSourceSync(PluginSourceRepository sources, PluginRevisionRepository revisions,
    GitHubSnapshot github, DatabaseInitializer database, IConfiguration configuration, TimeProvider clock,
    IPluginAutoPublisher publisher)
{
    private readonly Dictionary<string, PluginBinding> _bindings = PluginBinding.Load(configuration);
    private readonly ConcurrentDictionary<string, byte> _checking = new();
    private readonly SemaphoreSlim _staging = new(1);

    private PluginBinding Binding(string id) => _bindings.TryGetValue(id, out var binding)
        ? binding : throw new SourceException(404, "No plugin binding configured.");

    internal async Task ChangeAsync(string id, SourceChange change,
        AuthenticatedOperator actor, CancellationToken ct)
    {
        var binding = Binding(id);
        if (change is SourceChange.Configure config && config.Settings.Validate() is { } reason)
            throw new SourceException(400, reason);

        await _staging.WaitAsync(ct);
        try
        {
            await sources.ChangeAsync(binding, change, actor, ct);
        }
        finally
        {
            _staging.Release();
        }
    }

    internal async Task CheckAsync(string id, bool scheduled, CancellationToken ct)
    {
        var binding = Binding(id);
        if (!_checking.TryAdd(id, 0))
            throw new SourceException(409, "A check is already running. Refresh source status.");
        try
        {
            var source = await sources.GetAsync(id, ct);
            if (!source.Enabled)
                throw new SourceException(409, "Source disabled. Configure it again to enable checks.");
            var now = clock.GetUtcNow();
            if (scheduled && (source.NextCheck is null || source.NextCheck > now))
                return;
            if (source.RetryAfter is { } retry && retry > now)
                throw new SourceException(429, $"GitHub backoff in effect until {retry:O}.");

            try
            {
                if (binding.ManifestName != source.ManifestName)
                    throw new SourceException(409, "Configured manifest changed. Restore the pinned binding.");
                await AcquireAsync(source, binding, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is SourceException or HttpRequestException or
                IOException or InvalidDataException or JsonException or ArgumentException or OperationCanceledException)
            {
                var failure = ex switch
                {
                    SourceException known => known,
                    OperationCanceledException => new SourceException(504, "GitHub request timed out."),
                    HttpRequestException => new SourceException(502, "GitHub download failed or exceeded its size limit."),
                    _ => new SourceException(422, "Invalid GitHub snapshot. Check archive limits, plugin root and manifest.")
                };
                await sources.FinishAsync(source, "failed", null, null, failure, ct);
                throw failure;
            }
        }
        finally
        {
            _checking.TryRemove(id, out _);
        }
    }

    private async Task AcquireAsync(PluginSource source, PluginBinding binding, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var origin = await github.ResolveAsync(source, timeout.Token);
        if (source.Tag is not null)
            await sources.PinTagAsync(source, origin, ct);
        if (source.LastSuccessfulCommit == origin.ResolvedCommit)
        {
            await sources.FinishAsync(source, "unchanged", null, null, null, ct);
            return;
        }

        var package = await github.PackageAsync(source, origin, timeout.Token);
        origin = origin with
        {
            SourceReview = package.Review,
            Intent = source.AutoPublish && !source.Paused ? new PluginOrigin.Promotion(source.Epoch, source.Generation) : null
        };
        StageResult stage;
        // Serialize the final epoch check and staging with policy edits. Downloads never hold this lock.
        await _staging.WaitAsync(ct);
        try
        {
            if ((await sources.GetAsync(source.PluginId, ct)).Epoch != source.Epoch)
                throw PluginSourceRepository.Stale();
            stage = await revisions.StageAsync(binding, package.Archive, origin, ct);
        }
        finally
        {
            _staging.Release();
        }

        var (digest, result) = stage switch
        {
            StageResult.Invalid invalid => throw new SourceException(422, invalid.Reason),
            StageResult.Conflict conflict => throw new SourceException(409, conflict.Reason),
            StageResult.Approved approved => (approved.Digest, "approved"),
            StageResult.Rejected rejected => (rejected.Digest, "rejected"),
            StageResult.Pending pending => (pending.Digest, "pending")
        };
        // A retry needs the original clean, automatic check and its exact policy and generation.
        if (stage is StageResult.Pending { RequiresReview: false } && origin.Intent is not null && package.Review is null)
        {
            await using var db = new SqliteConnection(database.ConnectionString);
            if (await PluginSourceRepository.EligibleAsync(db, null, source, origin, digest, ct) &&
                await publisher.TryPublishAsync(source.PluginId, digest.Value, source.Generation,
                    (connection, transaction, token) => PluginSourceRepository.EligibleAsync(
                        connection, transaction, source, origin, digest, token), ct))
                result = "published";
        }

        await sources.FinishAsync(source, result, origin, digest, null, ct);
    }
}

internal sealed class PluginSourceWorker(PluginSourceRepository sources, PluginSourceSync sync,
    ApiKeyRepository keys, ILogger<PluginSourceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!await keys.AnyKeysExistAsync(stoppingToken))
            return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                await CheckDueAsync(stoppingToken);
            }
            catch (SqliteException ex)
            {
                logger.LogWarning("Cannot read plugin schedule (SQLite {Code})", ex.SqliteErrorCode);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task CheckDueAsync(CancellationToken ct)
    {
        foreach (var id in await sources.DueAsync(ct))
        {
            try
            {
                await sync.CheckAsync(id, scheduled: true, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Plugin check for {PluginId} failed ({Reason})", id,
                    ex is SourceException known ? known.Message : ex.GetType().Name);
            }
        }
    }
}
