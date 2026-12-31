// -----------------------------------------------------------------------
// <copyright file="PluginAdministration.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Microsoft.AspNetCore.Http.Features;
using SkillServer.Models;
using SkillServer.Services;

namespace SkillServer;

internal static class PluginAdministration
{
    internal static void MapPluginManagement(this WebApplication app, bool configured,
        IReadOnlyDictionary<string, PluginBinding> bindings)
    {
        var group = app.MapGroup("/api/v1/plugins/{pluginId}");
        group.AddEndpointFilter(new ApiKeyEndpointFilter { RequireAuthentication = true });
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var pluginId = invocation.HttpContext.Request.RouteValues["pluginId"] as string;
            if (!configured) return Error(403, "forbidden", "Configure operator authentication and restart.");
            if (pluginId is null || !bindings.ContainsKey(pluginId))
                return Error(404, "not_found", "No plugin binding configured.");
            invocation.HttpContext.Response.Headers.CacheControl = "no-store";
            try
            {
                return await next(invocation);
            }
            catch (PublicationConflict ex)
            {
                return Error(409, "publication_conflict", ex.Message);
            }
            catch (InvalidDataException ex)
            {
                return Error(400, "invalid_revision", ex.Message);
            }
        });

        group.MapGet("/revisions", async (string pluginId, PluginPublication service, CancellationToken ct) =>
            Results.Json(await service.ListAsync(pluginId, ct), PluginAdminContext.Default.RevisionList));
        group.MapGet("/history", async (string pluginId, PluginPublication service, CancellationToken ct) =>
            Results.Json(await service.HistoryAsync(pluginId, ct), PluginAdminContext.Default.PublicationEventArray));
        group.MapPost("/preview", async (string pluginId, PreviewRequest request, PluginPublication service,
            CancellationToken ct) => Results.Json(await service.PreviewAsync(pluginId, request, ct),
                PluginAdminContext.Default.PluginPreview));
        group.MapPost("/publish", async (string pluginId, PublicationRequest request, HttpContext context,
            PluginPublication service, CancellationToken ct) =>
                State(await service.PublishAsync(pluginId, request, Actor(context), ct)));
        group.MapPost("/decline", async (string pluginId, DeclineRequest request, HttpContext context,
            PluginPublication service, CancellationToken ct) =>
                State(await service.DeclineAsync(pluginId, request, Actor(context), ct)));
        group.MapPost("/rollback", async (string pluginId, GenerationRequest request, HttpContext context,
            PluginPublication service, CancellationToken ct) =>
                State(await service.RollbackAsync(pluginId, request.Generation, Actor(context), ct)));
        group.MapPost("/withdraw", async (string pluginId, GenerationRequest request, HttpContext context,
            PluginPublication service, CancellationToken ct) =>
                State(await service.WithdrawAsync(pluginId, request.Generation, Actor(context), ct)));
    }

    private static AuthenticatedOperator Actor(HttpContext context) =>
        context.Features.GetRequiredFeature<AuthenticatedOperator>();

    private static IResult State(PublicationState state) =>
        Results.Json(state, PluginAdminContext.Default.PublicationState);

    private static IResult Error(int status, string code, string message) =>
        Results.Json(new ErrorResponse { Error = code, Message = message },
            SkillServerJsonContext.Default.ErrorResponse, statusCode: status);
}
