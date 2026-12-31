// -----------------------------------------------------------------------
// <copyright file="FeedReader.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Netclaw.SkillClient;

public sealed partial class SkillServerClient
{
    private async Task<T?> ReadFeedAsync<T>(string url, JsonTypeInfo<T> type, CancellationToken ct)
    {
        var bytes = await ReadBoundedAsync(url, 16 * 1024 * 1024, ct);
        return JsonSerializer.Deserialize(bytes, type);
    }

    private async Task<byte[]> ReadBoundedAsync(string url, int limit, CancellationToken ct)
    {
        var uri = FeedUri(url);
        using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.RequestMessage?.RequestUri is { } final && final != uri)
            throw new InvalidDataException("Unexpected redirect while reading the registry.");
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Expected a complete registry response.", null, response.StatusCode);

        // Bound chunked and decompressed bodies too, even without a Content-Length.
        await response.Content.LoadIntoBufferAsync(Math.Min(limit, _httpClient.MaxResponseContentBufferSize), ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    private Uri FeedUri(string url)
    {
        var origin = _httpClient.BaseAddress ?? throw new InvalidOperationException("Configure a registry BaseAddress.");
        if (string.IsNullOrWhiteSpace(url) || url.Any(char.IsControl) || url.Contains('\\')
            || url.StartsWith("//", StringComparison.Ordinal) || url != url.Trim()
            || Uri.UnescapeDataString(url.Split('?', 2)[0]).Split('/').Any(part => part is "." or "..")
            || !Uri.TryCreate(origin, url, out var uri) || uri.Scheme is not ("https" or "http")
            || uri.Scheme != origin.Scheme || uri.Port != origin.Port
            || !uri.IdnHost.Equals(origin.IdnHost, StringComparison.OrdinalIgnoreCase)
            || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("Expected a registry link on the configured HTTP(S) origin.");
        return uri;
    }
}
