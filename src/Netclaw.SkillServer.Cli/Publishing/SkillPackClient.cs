// -----------------------------------------------------------------------
// <copyright file="SkillPackClient.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Netclaw.SkillServer.Cli.Json;

namespace Netclaw.SkillServer.Cli.Publishing;

/// <summary>A validated publisher and pack number. Only positive values can build a request path.</summary>
internal readonly struct SkillPackAddress
{
    private SkillPackAddress(long publisherId, long packNumber)
    {
        PublisherId = publisherId;
        PackNumber = packNumber;
    }

    public long PublisherId { get; }
    public long PackNumber { get; }

    public static SkillPackAddress Parse(string publisherId, string packNumber) =>
        new(ParsePositive(publisherId, "publisher ID"), ParsePositive(packNumber, "pack number"));

    public string SubmissionsPath => PublisherId > 0 && PackNumber > 0
        ? $"/api/publishers/{PublisherId.ToString(CultureInfo.InvariantCulture)}/skill-packs/{PackNumber.ToString(CultureInfo.InvariantCulture)}/submissions"
        : throw new InvalidOperationException("The skill pack address was not validated.");

    private static long ParsePositive(string text, string name) =>
        text is [>= '1' and <= '9', ..] && text.Length <= 18 && text.All(char.IsAsciiDigit)
            ? long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture)
            : throw new InvalidDataException($"The {name} must be a positive whole number.");
}

/// <summary>An opaque, nonempty GUID that the server issued for one submission.</summary>
internal readonly record struct SubmissionId
{
    private SubmissionId(Guid value) => Value = value;

    public Guid Value { get; }

    public static SubmissionId Parse(string? text) =>
        Guid.TryParseExact(text, "D", out var value) && value != Guid.Empty
            ? new SubmissionId(value)
            : throw new InvalidDataException("The submission ID must be a nonzero GUID.");

    public override string ToString() => Value.ToString("D");
}

internal sealed record SkillPackReceipt(string? SubmissionId);

internal sealed record SkillPackStatus(string? SubmissionId, string? Status);

/// <summary>Sends one request per call to the configured publisher origin and never retries or follows redirects.</summary>
internal sealed class SkillPackClient(PublisherAccess access, HttpMessageHandler handler) : IDisposable
{
    public const long MaxArchiveBytes = 1024 * 1024;
    private const int MaxResponseBytes = 4096;
    private const int MaxStatusLength = 32;
    private readonly HttpClient _http = new(handler) { BaseAddress = access.Origin, Timeout = Timeout.InfiniteTimeSpan };

    public async Task<(SubmissionId Id, bool Created)> SubmitAsync(
        SkillPackAddress address, Stream archive, CancellationToken ct)
    {
        using var content = new StreamContent(archive);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        content.Headers.ContentLength = archive.Length;
        using var request = CreateRequest(HttpMethod.Post, address.SubmissionsPath);
        request.Content = content;

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var created = response.StatusCode switch
        {
            HttpStatusCode.Created => true,
            HttpStatusCode.OK => false,
            var other => throw new InvalidDataException(Describe(other, submitting: true))
        };
        var receipt = await ReadAsync(response, CliJsonContext.Default.SkillPackReceipt, ct);
        return (SubmissionId.Parse(receipt.SubmissionId), created);
    }

    public async Task<string> GetStatusAsync(SkillPackAddress address, SubmissionId id, CancellationToken ct)
    {
        if (id == default)
            throw new InvalidOperationException("The submission ID was not validated.");
        using var request = CreateRequest(HttpMethod.Get, $"{address.SubmissionsPath}/{id}");
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidDataException(Describe(response.StatusCode, submitting: false));

        var status = await ReadAsync(response, CliJsonContext.Default.SkillPackStatus, ct);
        if (SubmissionId.Parse(status.SubmissionId) != id)
            throw new InvalidDataException("The server answered for a different submission.");
        return status.Status is { Length: > 0 and <= MaxStatusLength } name && name.All(IsStateCharacter)
            ? name
            : throw new InvalidDataException("The server returned an invalid submission status.");
    }

    public void Dispose() => _http.Dispose();

    private HttpRequestMessage CreateRequest(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(access.Origin, path));
        request.Headers.Authorization = access.Authorization;
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static bool IsStateCharacter(char character) => char.IsAsciiLetterOrDigit(character) || character is '-' or '_';

    // Only fixed text reaches the operator: a response body or header is untrusted and may echo a secret.
    private static string Describe(HttpStatusCode status, bool submitting) => status switch
    {
        HttpStatusCode.Unauthorized => "HTTP 401: Check the publisher token.",
        HttpStatusCode.Forbidden => "HTTP 403: The publisher token is not allowed to do this.",
        HttpStatusCode.NotFound => "HTTP 404: Unknown publisher, pack or submission, or the server lacks skill pack support.",
        HttpStatusCode.Conflict when submitting => "HTTP 409: This version already has different content. Change the version and submit again.",
        HttpStatusCode.RequestEntityTooLarge => "HTTP 413: The ZIP is larger than the server accepts.",
        HttpStatusCode.UnsupportedMediaType => "HTTP 415: The server rejected the media type.",
        HttpStatusCode.UnprocessableEntity when submitting => "HTTP 422: The server found the skill pack invalid.",
        >= HttpStatusCode.Moved and < HttpStatusCode.BadRequest => "The server answered with a redirect, which is refused.",
        var other => $"Skill pack request failed (HTTP {(int)other})."
    };

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken ct)
    {
        if (response.Content.Headers.ContentType?.MediaType != "application/json")
            throw new InvalidDataException("The server returned an unexpected response.");

        int length;
        byte[] buffer;
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            buffer = new byte[MaxResponseBytes + 1];
            length = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException)
        {
            throw new InvalidDataException("The server response was interrupted.");
        }

        if (length > MaxResponseBytes)
            throw new InvalidDataException("The server returned an unexpected response.");
        try
        {
            return JsonSerializer.Deserialize(buffer.AsSpan(0, length), type)
                ?? throw new InvalidDataException("The server returned an unexpected response.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The server returned an unexpected response.");
        }
    }
}
