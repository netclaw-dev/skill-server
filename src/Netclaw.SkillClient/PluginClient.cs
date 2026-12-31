// -----------------------------------------------------------------------
// <copyright file="PluginClient.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace Netclaw.SkillClient;

public sealed record PluginSubmission
{
    public PluginSubmission(string pluginId, string? commit = null)
    {
        if (pluginId is not { Length: >= 1 and <= 64 } || pluginId[0] is '.' or '-' || pluginId[^1] is '.' or '-'
            || pluginId.Contains("..", StringComparison.Ordinal) || pluginId.Contains("--", StringComparison.Ordinal)
            || pluginId.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c is not ('.' or '-')))
            throw new ArgumentException("Expected a registry ID of up to 64 lowercase letters or digits with internal dots or hyphens.", nameof(pluginId));
        if (commit != null && (commit.Length is < 7 or > 64 || !commit.All(char.IsAsciiHexDigit)))
            throw new ArgumentException("Expected a hexadecimal Git commit (7 to 64 characters).", nameof(commit));

        PluginId = pluginId;
        Commit = commit;
    }

    public string PluginId { get; }
    public string? Commit { get; }
}

public sealed record PluginRevisionResponse
{
    public required string PluginId { get; init; }
    public required string Revision { get; init; }
    public required string Digest { get; init; }
    public required string Status { get; init; }
    public required bool RequiresReview { get; init; }
}

public sealed partial class SkillServerClient
{
    /// <summary>
    /// Stage an inspected ZIP for review. Configure a trusted base address, Bearer authentication
    /// and a handler with automatic redirects disabled when supplying an HttpClient.
    /// </summary>
    public async Task<PluginRevisionResponse> SubmitPluginRevisionAsync(
        PluginSubmission submission, byte[] archive, CancellationToken ct = default)
    {
        if (archive.Length is 0 or > 16 * 1024 * 1024)
            throw new ArgumentException("Expected a nonempty ZIP up to 16 MiB.", nameof(archive));
        if (_httpClient.DefaultRequestHeaders.Authorization is not { Scheme: "Bearer", Parameter.Length: > 0 })
            throw new InvalidOperationException("Plugin submission requires Bearer authentication.");

        var digest = FormatSha256Digest(SHA256.HashData(archive));
        using var request = new HttpRequestMessage(HttpMethod.Post, Api($"plugins/{submission.PluginId}/revisions"));
        request.Content = new ByteArrayContent(archive);
        request.Content.Headers.ContentType = new("application/zip");
        if (submission.Commit is { } commit)
            request.Headers.Add("X-Plugin-Commit", commit);

        using var response = await _httpClient.SendAsync(request, ct);
        if (response.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.OK))
            throw new HttpRequestException("Plugin submission failed.", null, response.StatusCode);

        var receipt = await response.Content.ReadFromJsonAsync(SkillServerClientJsonContext.Default.PluginRevisionResponse, ct);
        if (receipt is null || receipt.PluginId != submission.PluginId || receipt.Revision != digest
            || receipt.Digest != digest || receipt.Status is not ("pending" or "rejected" or "approved"))
            throw new InvalidDataException("The plugin receipt is invalid or does not match the submitted artifact.");
        return receipt;
    }
}
