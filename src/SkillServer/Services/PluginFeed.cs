// -----------------------------------------------------------------------
// <copyright file="PluginFeed.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Dapper;
using Microsoft.Data.Sqlite;
using SkillServer.Models;

namespace SkillServer.Services;

internal static class PluginFeed
{
    internal sealed record MemberRow(string PluginId, long Generation, long? ReleaseId,
        string? Revision, string? Version, string? Name, string? OriginalName, string? Description, string? Digest);

    internal static async Task<NativePluginIndex> ReadAsync(SqliteConnection connection,
        SqliteTransaction? transaction, string baseUrl, CancellationToken ct)
    {
        var rows = await connection.QueryAsync<MemberRow>(
            """
            SELECT a.plugin_id AS PluginId, a.generation AS Generation, a.release_id AS ReleaseId,
                   r.digest AS Revision, r.version AS Version, m.name AS Name,
                   m.original_name AS OriginalName, m.description AS Description, m.digest AS Digest
            FROM plugin_active a
            LEFT JOIN plugin_releases r ON r.id = a.release_id AND r.plugin_id = a.plugin_id
            LEFT JOIN plugin_members m ON m.release_id = r.id
            ORDER BY a.plugin_id, m.name
            """, new { ct }, transaction);

        var plugins = new List<NativePlugin>();
        foreach (var group in rows.GroupBy(row => row.PluginId))
        {
            var active = group.First();
            if (active.ReleaseId is not { } releaseId)
            {
                plugins.Add(new NativePlugin(group.Key, active.Generation, null, null, []));
                continue;
            }

            // A missing join must fail the snapshot. Only a NULL active pointer means withdrawal.
            if (active.Revision is null)
                throw new InvalidDataException("Active plugin release is missing.");

            var skills = new List<NativePluginSkill>();
            foreach (var member in group)
            {
                if (member.Name is null || member.OriginalName is null || member.Description is null || member.Digest is null)
                    throw new InvalidDataException("Active plugin member is missing.");

                var name = SkillName.Create(member.Name);
                var url = $"{baseUrl}/plugins/v1/releases/{releaseId}/{name.Value}/archive.zip";
                skills.Add(new NativePluginSkill(name.Value, member.OriginalName, member.Description,
                    url, Sha256Digest.Create(member.Digest).Value));
            }
            plugins.Add(new NativePlugin(group.Key, active.Generation, Sha256Digest.Create(active.Revision).Value,
                active.Version, skills));
        }
        return new NativePluginIndex(plugins);
    }

    internal static async Task<byte[]?> ReadArchiveAsync(SqliteConnection connection, long releaseId,
        SkillName name, CancellationToken ct)
    {
        // Published releases outlive the active pointer, including after withdrawal.
        return await connection.QuerySingleOrDefaultAsync<byte[]>(
            "SELECT archive FROM plugin_members WHERE release_id = @releaseId AND name = @name",
            new { releaseId, name = name.Value, ct });
    }
}
