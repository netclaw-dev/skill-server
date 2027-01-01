// -----------------------------------------------------------------------
// <copyright file="IndexGenerator.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Dapper;
using Microsoft.Data.Sqlite;
using Netclaw.SkillDistribution;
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

    internal async Task<byte[]> GenerateRfcIndexBytesAsync(CancellationToken ct = default)
        => CloudflareIndex.Write(await ReadRfcIndexAsync(ct));

    public async Task<RfcSkillIndex> GenerateRfcIndexAsync(CancellationToken ct = default)
    {
        var index = await ReadRfcIndexAsync(ct);
        return new RfcSkillIndex
        {
            Skills = index.Skills.Select(e => new RfcSkillEntry
            {
                Name = e.Name,
                Type = e.Type,
                Description = e.Description,
                Url = e.Url,
                Digest = e.Digest,
                Version = e.Version,
                Resources = e.Resources?.Select(r => new RfcResourceEntry
                {
                    Path = r.Path,
                    Digest = r.Digest,
                    Url = r.Url,
                    UnixMode = r.UnixMode
                }).ToList(),
                PluginId = e.PluginId,
                Generation = e.Generation,
                PluginRevision = e.PluginRevision
            }).ToList(),
            PluginGroups = index.PluginGroups?
                .Select(g => new RfcPluginGroup(g.PluginId, g.Generation, g.Revision, g.Names)).ToList()
        };
    }

    private async Task<CloudflareSkillIndex> ReadRfcIndexAsync(CancellationToken ct)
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
        var skills = new List<IndexedSkill>();
        foreach (var v in versions)
        {
            var root = $"{baseUrl}/api/v1/skills/{v.Name}/{v.Version}";
            skills.Add(new IndexedSkill(
                v.Name, v.Type, v.Description, v.Version,
                ServedFile.Create(v.Type == SkillTypes.SkillMd ? $"{root}/SKILL.md" : $"{root}/archive.zip", v.Digest),
                resources[v.Id]
                    .Select(f => new IndexedResource(f.Path, ServedFile.Create($"{root}/{f.Path}", f.Digest), f.UnixMode))
                    .ToList()));
        }

        var plugins = index.Plugins.Select(plugin => new IndexedPlugin(
            plugin.PluginId, plugin.Generation, plugin.Revision,
            plugin.Skills.Select(skill => new IndexedPluginSkill(
                skill.Name, skill.Type, skill.Description, ServedFile.Create(skill.Url, skill.Digest))).ToList()));

        var result = CloudflareIndex.Build(skills, plugins);
        logger.LogDebug("Generated RFC index with {Count} skills", result.Skills.Count);
        return result;
    }

    private string GetBaseUrl() => (configuration["SkillServer:BaseUrl"] ?? "http://localhost:8080").TrimEnd('/');
}
