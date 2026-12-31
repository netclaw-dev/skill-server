// -----------------------------------------------------------------------
// <copyright file="IndexGenerator.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Dapper;
using Microsoft.Data.Sqlite;
using SkillServer.Data;
using SkillServer.Models;

namespace SkillServer.Services;

public sealed class IndexGenerator(DatabaseInitializer database, IConfiguration configuration, ILogger<IndexGenerator> logger)
{
    internal sealed record Standalone(long Id, string Name, string Version, string Description, string Type, string Digest);
    internal sealed record Resource(long VersionId, string Path, string Digest, int? UnixMode);

    internal async Task<NativePluginIndex> GeneratePluginIndexAsync(CancellationToken ct)
    {
        await using var connection = new SqliteConnection(database.ConnectionString);
        return await PluginFeed.ReadAsync(connection, null, GetBaseUrl(), ct);
    }

    public async Task<RfcSkillIndex> GenerateRfcIndexAsync(CancellationToken ct = default)
    {
        var baseUrl = GetBaseUrl();
        await using var connection = new SqliteConnection(database.ConnectionString);
        await connection.OpenAsync(ct);
        // All three reads must see the same owner of a name during a concurrent publication.
        using var snapshot = connection.BeginTransaction(deferred: true);
        var versions = await connection.QueryAsync<Standalone>(
            """
            SELECT v.id AS Id, s.name AS Name, v.version AS Version, v.description AS Description,
                   v.skill_type AS Type, COALESCE(v.artifact_sha256, v.sha256) AS Digest
            FROM skill_versions v JOIN skills s ON s.id = v.skill_id
            WHERE v.is_latest = 1
            """, new { ct }, snapshot);
        var files = await connection.QueryAsync<Resource>(
            """
            SELECT f.skill_version_id AS VersionId, f.relative_path AS Path, f.sha256 AS Digest, f.unix_mode AS UnixMode
            FROM skill_files f JOIN skill_versions v ON v.id = f.skill_version_id
            WHERE v.is_latest = 1
            ORDER BY f.skill_version_id, f.relative_path
            """, new { ct }, snapshot);
        var index = await PluginFeed.ReadAsync(connection, snapshot, baseUrl, ct);
        snapshot.Commit();

        var resources = files.ToLookup(f => f.VersionId);
        var entries = new List<RfcSkillEntry>();
        foreach (var v in versions)
        {
            var root = $"{baseUrl}/api/v1/skills/{v.Name}/{v.Version}";
            entries.Add(new RfcSkillEntry
            {
                Name = v.Name,
                Type = v.Type,
                Description = v.Description,
                Url = v.Type == SkillTypes.SkillMd ? $"{root}/SKILL.md" : $"{root}/archive.zip",
                Digest = Sha256Digest.Create(v.Digest).Value,
                Version = v.Version,
                Resources = resources.Contains(v.Id)
                    ? resources[v.Id].Select(f => new RfcResourceEntry
                    {
                        Path = f.Path,
                        Digest = Sha256Digest.Create(f.Digest).Value,
                        Url = $"{root}/{f.Path}",
                        UnixMode = f.UnixMode
                    }).ToList()
                    : null
            });
        }

        var groups = new List<RfcPluginGroup>();
        foreach (var plugin in index.Plugins)
        {
            groups.Add(new RfcPluginGroup(plugin.PluginId, plugin.Generation, plugin.Revision,
                plugin.Skills.Select(s => s.Name).ToArray()));
            entries.AddRange(plugin.Skills.Select(skill => new RfcSkillEntry
            {
                Name = skill.Name,
                Type = skill.Type,
                Description = skill.Description,
                Url = skill.Url,
                Digest = skill.Digest,
                PluginId = plugin.PluginId,
                Generation = plugin.Generation,
                PluginRevision = plugin.Revision
            }));
        }

        entries.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
        logger.LogDebug("Generated RFC index with {Count} skills", entries.Count);
        return new RfcSkillIndex { Skills = entries, PluginGroups = groups.Count == 0 ? null : groups };
    }

    private string GetBaseUrl() => (configuration["SkillServer:BaseUrl"] ?? "http://localhost:8080").TrimEnd('/');
}
