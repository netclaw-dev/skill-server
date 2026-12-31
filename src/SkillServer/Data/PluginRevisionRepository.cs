// -----------------------------------------------------------------------
// <copyright file="PluginRevisionRepository.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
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
    private const int PolicyVersion = 1;

    public async Task<StageResult> StageAsync(PluginBinding binding, PluginInspection inspection,
        Sha256Digest revision, byte[] archive, AuthenticatedOperator submitter, string? commit, CancellationToken ct)
    {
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

        var decision = StageResult.Decide(prior, contender, inspection.RequiresReview);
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

        await connection.ExecuteAsync(
            """
            INSERT INTO plugin_checks (plugin_id, digest, submitter_key_id, reported_commit, checked_at)
            VALUES (@pluginId, @digest, @keyId, @commit, @now)
            """, new { pluginId, digest, keyId = submitter.KeyId, commit, now = DateTimeOffset.UtcNow.ToString("O"), ct }, transaction);
        await transaction.CommitAsync(ct);
        return decision;
    }
}
