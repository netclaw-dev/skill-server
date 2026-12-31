// -----------------------------------------------------------------------
// <copyright file="PluginEndpoints.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
using Netclaw.AgentPlugins;
using SkillServer.Data;
using SkillServer.Models;
using SkillServer.Services;

namespace SkillServer;

internal static class PluginEndpoints
{
    internal static async Task MapPluginStagingAsync(this WebApplication app)
    {
        var bindings = PluginBinding.Load(app.Configuration);
        // Do not enable staging through the legacy open-mode key creation endpoint.
        var configured = bindings.Count == 0 || await app.Services.GetRequiredService<ApiKeyRepository>().AnyKeysExistAsync();

        app.MapPost("/api/v1/plugins/{pluginId}/revisions", async (
            string pluginId, HttpContext context, PluginRevisionRepository repository, CancellationToken ct) =>
        {
            if (!configured)
                return PluginError(403, "forbidden", "Configure authentication before enabling staging.");
            if (!PluginBinding.IsValidId(pluginId))
                return PluginError(400, "invalid_plugin_id", "Invalid plugin ID.");
            if (!bindings.TryGetValue(pluginId, out var binding))
                return PluginError(404, "not_found", "No plugin binding configured.");

            return await StagePluginAsync(binding, context, repository, ct);
        }).AddEndpointFilter(new ApiKeyEndpointFilter { RequireAuthentication = true });
    }

    private static async Task<IResult> StagePluginAsync(PluginBinding binding, HttpContext context,
        PluginRevisionRepository repository, CancellationToken ct)
    {
        var submitter = context.Features.GetRequiredFeature<AuthenticatedOperator>();
        var request = context.Request;
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type)
            || !string.Equals(type.MediaType, "application/zip", StringComparison.OrdinalIgnoreCase))
            return PluginError(415, "unsupported_media_type", "Expected application/zip.");

        string? commit = null;
        if (request.Headers.TryGetValue("X-Plugin-Commit", out var header))
        {
            commit = header.ToString();
            if (commit.Length is < 7 or > 64 || !commit.All(char.IsAsciiHexDigit))
                return PluginError(400, "invalid_commit", "Expected a hexadecimal Git commit.");
        }

        var archive = await ReadArchiveAsync(request, ct);
        if (archive is null)
            return PluginError(413, "too_large", "Plugin ZIP exceeds 16 MiB.");

        PluginInspection inspection;
        try
        {
            inspection = PluginReader.InspectZip(archive);
        }
        catch (InvalidDataException)
        {
            return PluginError(400, "invalid_plugin", "Invalid ZIP or plugin manifest.");
        }

        if (inspection.Name != binding.ManifestName)
            return PluginError(409, "plugin_conflict", "Manifest name does not match the configured binding.");
        if (inspection.Skills.Count == 0 || inspection.Files.Any(file => file.Kind == PluginFileKind.Excluded)
            || inspection.Diagnostics.Any(d => d.Kind == PluginDiagnosticKind.InvalidSkill))
            return PluginError(400, "invalid_plugin", "Expected at least one skill, no invalid skills and no excluded files.");

        var digest = Sha256Digest.FromHex(Convert.ToHexStringLower(SHA256.HashData(archive)));
        var result = await repository.StageAsync(binding, inspection, digest, archive, submitter, commit, ct);
        return result switch
        {
            StageResult.Pending pending => Receipt("pending", pending.Created ? 201 : 200, pending.RequiresReview),
            StageResult.Approved => Receipt("approved"),
            StageResult.Rejected => Receipt("rejected"),
            StageResult.Conflict conflict => PluginError(409, "plugin_conflict", conflict.Reason)
        };

        IResult Receipt(string status, int code = 200, bool requiresReview = false) =>
            Results.Json(new PluginRevisionResponse(binding.PluginId, digest.Value, digest.Value, status, requiresReview),
                SkillServerJsonContext.Default.PluginRevisionResponse, statusCode: code);
    }

    private static async Task<byte[]?> ReadArchiveAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > PluginReader.MaxArchiveBytes)
            return null;

        using var buffer = new MemoryStream();
        var chunk = new byte[65536];
        int count;
        while ((count = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + count > PluginReader.MaxArchiveBytes)
                return null;
            buffer.Write(chunk, 0, count);
        }
        return buffer.ToArray();
    }

    private static IResult PluginError(int status, string error, string message) =>
        Results.Json(new ErrorResponse { Error = error, Message = message },
            SkillServerJsonContext.Default.ErrorResponse, statusCode: status);
}
