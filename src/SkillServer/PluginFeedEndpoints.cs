// -----------------------------------------------------------------------
// <copyright file="PluginFeedEndpoints.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Microsoft.Data.Sqlite;
using SkillServer.Data;
using SkillServer.Models;
using SkillServer.Services;

namespace SkillServer;

internal static class PluginFeedEndpoints
{
    internal static void MapPluginFeed(this WebApplication app)
    {
        app.MapGet("/plugins/v1/index.json", async (IndexGenerator generator, CancellationToken ct) =>
            Results.Json(await generator.GeneratePluginIndexAsync(ct), SkillServerJsonContext.Default.NativePluginIndex));

        app.MapGet("/plugins/v1/releases/{releaseId:long}/{name}/archive.zip", async (
            long releaseId, string name, DatabaseInitializer database, CancellationToken ct) =>
        {
            if (!SkillName.TryCreate(name, out var skill) || skill.Value.Value != name)
                return Results.NotFound();

            await using var connection = new SqliteConnection(database.ConnectionString);
            var bytes = await PluginFeed.ReadArchiveAsync(connection, releaseId, skill.Value, ct);
            return bytes is null ? Results.NotFound() : Results.File(bytes, "application/zip", "archive.zip");
        });
    }
}
