// -----------------------------------------------------------------------
// <copyright file="PluginSourceRepository.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Dapper;
using Microsoft.Data.Sqlite;
using SkillServer.Models;
using SkillServer.Services;

namespace SkillServer.Data;

internal sealed class PluginSourceRepository(DatabaseInitializer database, TimeProvider clock)
{
    private const string StatusSql = """
        SELECT s.plugin_id AS PluginId, s.source_id AS SourceId, s.manifest_name AS ManifestName,
            s.repository AS Repository, s.root AS Path, s.branch AS Branch, s.tag AS Tag, s.commit_pin AS [Commit],
            s.interval_minutes AS IntervalMinutes, s.auto_publish AS AutoPublish, s.enabled AS Enabled, s.epoch AS Epoch,
            s.last_check AS LastCheck, s.last_result AS LastResult, s.last_error AS LastError,
            s.last_commit AS LastSuccessfulCommit, s.last_digest AS LastDigest,
            CASE WHEN r.status = 'pending' THEN r.digest END AS PendingDigest,
            s.next_check AS NextCheck, s.retry_after AS RetryAfter,
            COALESCE(a.generation, 0) AS Generation, COALESCE(a.paused, 0) AS Paused, a.release_id AS ActiveReleaseId, live.digest AS ActiveRevision
        FROM plugin_sources s
        LEFT JOIN plugin_revisions r ON r.plugin_id = s.plugin_id AND r.digest = s.last_digest
        LEFT JOIN plugin_active a ON a.plugin_id = s.plugin_id
        LEFT JOIN plugin_releases live ON live.id = a.release_id
        """;

    internal async Task<PluginSource[]> ListAsync(CancellationToken ct)
    {
        await using var db = new SqliteConnection(database.ConnectionString);
        return (await db.QueryAsync<PluginSource>(StatusSql + " ORDER BY s.plugin_id", new { ct })).ToArray();
    }

    internal async Task<PluginSource> GetAsync(string pluginId, CancellationToken ct)
    {
        await using var db = new SqliteConnection(database.ConnectionString);
        return await db.QuerySingleOrDefaultAsync<PluginSource>(StatusSql + " WHERE s.plugin_id = @pluginId",
            new { pluginId, ct }) ?? throw new SourceException(404, "Configure a source first.");
    }

    internal async Task<IEnumerable<string>> DueAsync(CancellationToken ct)
    {
        await using var db = new SqliteConnection(database.ConnectionString);
        return await db.QueryAsync<string>(
            "SELECT plugin_id FROM plugin_sources WHERE enabled = 1 AND next_check <= @now ORDER BY next_check",
            new { now = clock.GetUtcNow().ToString("O"), ct });
    }

    internal async Task ChangeAsync(PluginBinding binding, SourceChange change,
        AuthenticatedOperator actor, CancellationToken ct)
    {
        var pluginId = binding.PluginId;
        var now = clock.GetUtcNow();
        await using var db = new SqliteConnection(database.ConnectionString);
        await db.OpenAsync(ct);
        using var transaction = db.BeginTransaction(deferred: false);
        if (change is SourceChange.Configure { Settings: var config })
        {
            var count = await db.ExecuteAsync(
                """
                INSERT INTO plugin_sources (plugin_id, source_id, manifest_name, repository, root, branch, tag,
                    commit_pin, interval_minutes, auto_publish, next_check)
                VALUES (@pluginId, @sourceId, @manifest, @repository, @root, @branch, @tag, @commit,
                    @interval, @auto, @next)
                ON CONFLICT(plugin_id) DO UPDATE SET
                    epoch = epoch + 1, enabled = 1, branch = excluded.branch, tag = excluded.tag,
                    commit_pin = excluded.commit_pin, interval_minutes = excluded.interval_minutes,
                    auto_publish = excluded.auto_publish,
                    next_check = CASE WHEN @next < retry_after THEN retry_after ELSE @next END
                WHERE repository = excluded.repository COLLATE NOCASE AND root = excluded.root
                    AND manifest_name = excluded.manifest_name
                """,
                new
                {
                    pluginId, sourceId = Guid.NewGuid().ToString("N"), manifest = binding.ManifestName,
                    repository = config.Repository, root = config.Path ?? "", branch = config.Branch, tag = config.Tag,
                    commit = config.Commit?.ToLowerInvariant(), interval = config.IntervalMinutes, auto = config.AutoPublish,
                    next = config.IntervalMinutes is int minutes ? now.AddMinutes(minutes).ToString("O") : null, ct
                }, transaction);
            if (count == 0)
                throw new SourceException(409, "Repository, directory and manifest are pinned. Use a new registry ID.");
        }
        else
        {
            var resume = change is SourceChange.Resume;
            var count = await db.ExecuteAsync(
                """
                UPDATE plugin_sources SET epoch = epoch + 1,
                    enabled = CASE WHEN @resume THEN enabled ELSE 0 END,
                    next_check = CASE WHEN @resume THEN next_check END
                WHERE plugin_id = @pluginId
                """, new { pluginId, resume, ct }, transaction);
            if (count == 0)
                throw new SourceException(404, "Configure a source first.");
            if (resume && await db.ExecuteAsync(
                """
                UPDATE plugin_active SET paused = 0, generation = generation + 1
                WHERE plugin_id = @pluginId AND paused = 1
                """, new { pluginId, ct }, transaction) == 0)
                throw new SourceException(409, "Automatic publication is not paused.");
        }

        var action = change switch
        {
            SourceChange.Configure => "configure",
            SourceChange.Resume => "resume",
            SourceChange.Disable => "disable"
        };
        await db.ExecuteAsync(
            """
            INSERT INTO plugin_source_history (source_id, epoch, operator_key_id, changed_at, action, branch, tag,
                commit_pin, interval_minutes, auto_publish, enabled)
            SELECT source_id, epoch, @actorId, @now, @action, branch, tag, commit_pin, interval_minutes, auto_publish, enabled
            FROM plugin_sources WHERE plugin_id = @pluginId
            """, new { pluginId, actorId = actor.KeyId, now = now.ToString("O"), action, ct }, transaction);
        await transaction.CommitAsync(ct);
    }

    internal async Task PinTagAsync(PluginSource source, PluginOrigin.ServerSync origin, CancellationToken ct)
    {
        await using var db = new SqliteConnection(database.ConnectionString);
        var pinned = await db.QuerySingleOrDefaultAsync<string>(
            """
            INSERT INTO plugin_source_tags (source_id, tag, resolved_commit)
            SELECT source_id, tag, @sha FROM plugin_sources WHERE source_id = @id AND epoch = @epoch AND enabled = 1
            ON CONFLICT(source_id, tag) DO UPDATE SET tag = excluded.tag
            RETURNING resolved_commit
            """, new { id = source.SourceId, epoch = source.Epoch, sha = origin.ResolvedCommit, ct });
        if (pinned is null)
            throw Stale();
        if (pinned != origin.ResolvedCommit)
            throw new SourceException(409, "GitHub tag moved. Select a new tag or pin a full commit.");
    }

    internal async Task FinishAsync(PluginSource source, string result, PluginOrigin.ServerSync? origin, Sha256Digest? digest,
        SourceException? error, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var next = source.IntervalMinutes is int interval ? now.AddMinutes(interval) : (DateTimeOffset?)null;
        if (next < error?.RetryAfter)
            next = error.RetryAfter;
        await using var db = new SqliteConnection(database.ConnectionString);
        if (await db.ExecuteAsync(
            """
            UPDATE plugin_sources SET last_check = @now, last_result = @result, last_error = @error,
                last_commit = COALESCE(@sha, last_commit), last_digest = COALESCE(@digest, last_digest),
                next_check = @next, retry_after = @retry
            WHERE source_id = @id AND epoch = @epoch AND enabled = 1
            """, new
            {
                id = source.SourceId, epoch = source.Epoch, now = now.ToString("O"), result,
                error = error?.Message, sha = origin?.ResolvedCommit, digest = digest?.Value, next = next?.ToString("O"),
                retry = error?.RetryAfter?.ToString("O"), ct
            }) != 0)
            return;

        // GitHub throttles the source even when this check no longer owns the policy.
        if (error?.RetryAfter is { } retryAfter)
        {
            await db.ExecuteAsync(
                """
                UPDATE plugin_sources SET retry_after = @retry,
                    next_check = CASE WHEN next_check < @retry THEN @retry ELSE next_check END
                WHERE source_id = @id AND (retry_after IS NULL OR retry_after < @retry)
                """, new { id = source.SourceId, retry = retryAfter.ToString("O"), ct });
        }
        throw Stale();
    }

    internal static SourceException Stale() => new(409, "Source policy changed. Refresh source status before retrying.");

    internal static async Task<bool> EligibleAsync(SqliteConnection db, SqliteTransaction? transaction,
        PluginSource source, PluginOrigin.ServerSync origin, Sha256Digest digest, CancellationToken ct) =>
        await db.ExecuteScalarAsync<bool>(
            """
            SELECT EXISTS (
                SELECT 1 FROM plugin_sources s
                LEFT JOIN plugin_active a ON a.plugin_id = s.plugin_id
                JOIN plugin_checks c ON c.plugin_id = s.plugin_id AND c.source_id = s.source_id
                JOIN plugin_revisions r ON r.plugin_id = c.plugin_id AND r.digest = c.digest
                WHERE s.plugin_id = @pluginId AND s.source_id = @id AND s.epoch = @epoch
                    AND s.enabled = 1 AND s.auto_publish = 1 AND COALESCE(a.paused, 0) = 0
                    AND COALESCE(a.generation, 0) = @generation AND c.resolved_commit = @sha
                    AND c.auto_epoch = s.epoch AND c.auto_generation = @generation
                    AND c.digest = @digest AND r.status = 'pending' AND r.manifest_name = s.manifest_name
            )
            """, new
            {
                pluginId = source.PluginId, id = origin.SourceId, epoch = source.Epoch, generation = source.Generation,
                sha = origin.ResolvedCommit, digest = digest.Value, ct
            }, transaction);
}
