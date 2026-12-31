// -----------------------------------------------------------------------
// <copyright file="PluginSourceEndpoints.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using SkillServer.Data;
using SkillServer.Models;
using SkillServer.Services;

namespace SkillServer;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(PluginSourceRequest))]
[JsonSerializable(typeof(PluginSource))]
[JsonSerializable(typeof(PluginSource[]))]
internal partial class PluginSourceJson : JsonSerializerContext;

internal static class PluginSourceEndpoints
{
    internal static void AddPluginSources(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(sp => GitHubSnapshot.Create(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<PluginSourceRepository>();
        services.AddSingleton<PluginSourceSync>();
        services.AddHostedService<PluginSourceWorker>();
    }

    internal static async Task MapPluginSourcesAsync(this WebApplication app)
    {
        var configured = await app.Services.GetRequiredService<ApiKeyRepository>().AnyKeysExistAsync();
        var sources = app.Services.GetRequiredService<PluginSourceRepository>();
        var sync = app.Services.GetRequiredService<PluginSourceSync>();
        var group = app.MapGroup("/api/v1/plugin-sources");
        group.AddEndpointFilter(new ApiKeyEndpointFilter { RequireAuthentication = true });
        group.AddEndpointFilter(async (context, next) =>
        {
            if (!configured)
                return Error(403, "Configure authentication before enabling subscriptions.");
            try
            {
                return await next(context);
            }
            catch (SourceException failure)
            {
                return Error(failure.Status, failure.Message);
            }
        });

        group.MapGet("", async (CancellationToken ct) =>
            Results.Json(await sources.ListAsync(ct), PluginSourceJson.Default.PluginSourceArray));

        group.MapPut("/{pluginId}", async (string pluginId, HttpContext context, CancellationToken ct) =>
        {
            if (!context.Request.HasJsonContentType())
                return Error(415, "Expected a JSON subscription.");
            PluginSourceRequest? config;
            try
            {
                config = await context.Request.ReadFromJsonAsync(PluginSourceJson.Default.PluginSourceRequest, ct);
            }
            catch (JsonException)
            {
                return Error(400, "Invalid source JSON. Check fields and types.");
            }
            if (config is null)
                return Error(400, "Expected a subscription.");
            return await Change(pluginId, context, new SourceChange.Configure(config), ct);
        });
        group.MapPost("/{pluginId}/sync", async (string pluginId, CancellationToken ct) =>
        {
            await sync.CheckAsync(pluginId, scheduled: false, ct);
            return Results.Json(await sources.GetAsync(pluginId, ct), PluginSourceJson.Default.PluginSource);
        });
        group.MapPost("/{pluginId}/disable", (string pluginId, HttpContext context, CancellationToken ct) =>
            Change(pluginId, context, new SourceChange.Disable(), ct));
        group.MapPost("/{pluginId}/resume", (string pluginId, HttpContext context, CancellationToken ct) =>
            Change(pluginId, context, new SourceChange.Resume(), ct));

        async Task<IResult> Change(string id, HttpContext context, SourceChange change, CancellationToken ct)
        {
            await sync.ChangeAsync(id, change, context.Features.GetRequiredFeature<AuthenticatedOperator>(), ct);
            return Results.Json(await sources.GetAsync(id, ct), PluginSourceJson.Default.PluginSource);
        }
    }

    private static IResult Error(int status, string message) =>
        Results.Json(new ErrorResponse { Error = "plugin_source", Message = message },
            SkillServerJsonContext.Default.ErrorResponse, statusCode: status);
}
