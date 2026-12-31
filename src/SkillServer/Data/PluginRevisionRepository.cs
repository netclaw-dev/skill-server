// -----------------------------------------------------------------------
// <copyright file="PluginRevisionRepository.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.Data.Sqlite;
using Netclaw.AgentPlugins;
using SkillServer.Models;
using SkillServer.Services;

namespace SkillServer.Data;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PluginInspection))]
internal partial class PluginReportContext : JsonSerializerContext;

internal sealed class PluginRevisionRepository(DatabaseInitializer database)
{
    internal const int PolicyVersion = 1;

    public async Task<StageResult> StageAsync(PluginBinding binding, byte[] archive, PluginOrigin origin, CancellationToken ct)
    {
        PluginInspection inspection;
        try
        {
            inspection = PluginReader.InspectZip(archive);
        }
        catch (InvalidDataException)
        {
            return new StageResult.Invalid("Invalid ZIP or plugin manifest.");
        }

        if (inspection.Name != binding.ManifestName)
            return new StageResult.Conflict("Manifest name does not match the configured binding.");
        if (PluginPackage.GetErrors(inspection, archive: true).FirstOrDefault() is { } error)
            return new StageResult.Invalid(error);

        var revision = Sha256Digest.FromHex(Convert.ToHexStringLower(SHA256.HashData(archive)));
        var pluginId = binding.PluginId;
        var digest = revision.Value;
        // Dapper.AOT needs the type before the JSON source generator runs.
        string report = JsonSerializer.Serialize(inspection, PluginReportContext.Default.PluginInspection);
        var version = inspection.Version;

        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(ct);
        // Acquire the SQLite writer before deciding identity, replay or label contention.
        using var transaction = connection.BeginTransaction(deferred: false);
        var originalName = await connection.QuerySingleOrDefaultAsync<string>(
            "SELECT manifest_name FROM plugin_revisions WHERE plugin_id = @pluginId LIMIT 1",
            new { pluginId, ct }, transaction);
        if (originalName is not null && originalName != inspection.Name)
            return new StageResult.Conflict("Registry ID already bound to a different plugin.");

        if (origin is PluginOrigin.ServerSync sync)
        {
            var originalSource = await connection.QuerySingleOrDefaultAsync<string>(
                "SELECT source_id FROM plugin_checks WHERE plugin_id = @pluginId AND source_id IS NOT NULL LIMIT 1",
                new { pluginId, ct }, transaction);
            if (originalSource is not null && originalSource != sync.SourceId)
                return new StageResult.Conflict("Registry ID already bound to a different sync source.");
        }

        var prior = await connection.QuerySingleOrDefaultAsync<StoredDecision>(
            """
            SELECT status AS Status, (policy = @policy AND report = @report) AS SameReport
            FROM plugin_revisions WHERE plugin_id = @pluginId AND digest = @digest
            """, new { pluginId, digest, policy = PolicyVersion, report, ct }, transaction);
        var contender = await connection.QuerySingleOrDefaultAsync<string>(
            """
            SELECT status FROM plugin_revisions
            WHERE plugin_id = @pluginId AND version = @version AND digest <> @digest AND status <> 'rejected'
            ORDER BY status = 'approved' DESC LIMIT 1
            """, new { pluginId, version, digest, ct }, transaction);

        var decision = StageResult.Decide(revision, prior, contender, inspection.RequiresReview);
        if (decision is StageResult.Conflict)
            return decision;

        if (prior is null)
        {
            // Dapper.AOT expands byte arrays into SQL lists. Bind the ZIP as one SQLite BLOB.
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO plugin_revisions (plugin_id, digest, manifest_name, version, report, policy, archive)
                VALUES (@pluginId, @digest, @name, @version, @report, @policy, @archive)
                """;
            insert.Parameters.AddWithValue("@pluginId", pluginId);
            insert.Parameters.AddWithValue("@digest", digest);
            insert.Parameters.AddWithValue("@name", inspection.Name);
            insert.Parameters.AddWithValue("@version", (object?)version ?? DBNull.Value);
            insert.Parameters.AddWithValue("@report", report);
            insert.Parameters.AddWithValue("@policy", PolicyVersion);
            insert.Parameters.Add("@archive", SqliteType.Blob).Value = archive;
            await insert.ExecuteNonQueryAsync(ct);
        }

        var now = DateTimeOffset.UtcNow.ToString("O");
        var intent = origin is PluginOrigin.ServerSync { SourceReview: null } check &&
            decision is StageResult.Pending { Created: true, RequiresReview: false } ? check.Intent : null;
        _ = origin switch
        {
            PluginOrigin.Upload upload => await connection.ExecuteAsync(
                """
                INSERT INTO plugin_checks (plugin_id, digest, submitter_key_id, reported_commit, checked_at)
                VALUES (@pluginId, @digest, @keyId, @commit, @now)
                """, new { pluginId, digest, keyId = upload.Submitter.KeyId, commit = upload.ReportedCommit, now, ct }, transaction),
            PluginOrigin.ServerSync source => await connection.ExecuteAsync(
                """
                INSERT INTO plugin_checks (plugin_id, digest, source_id, resolved_commit, checked_at,
                                           source_review, auto_epoch, auto_generation)
                VALUES (@pluginId, @digest, @sourceId, @commit, @now, @review, @epoch, @generation)
                """, new { pluginId, digest, sourceId = source.SourceId, commit = source.ResolvedCommit, now,
                    review = source.SourceReview, epoch = intent?.Epoch, generation = intent?.Generation, ct }, transaction)
        };
        await transaction.CommitAsync(ct);
        return decision;
    }
}
