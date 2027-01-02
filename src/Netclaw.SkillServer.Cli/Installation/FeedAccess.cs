// -----------------------------------------------------------------------
// <copyright file="FeedAccess.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net.Http.Headers;

namespace Netclaw.SkillServer.Cli.Installation;

/// <summary>
/// Opt-in bearer access to one private feed, supplied as a pair of environment variables.
/// </summary>
internal sealed class FeedAccess
{
    public const string UrlVariable = "SKILLSERVER_FEED_URL";
    public const string TokenVariable = "SKILLSERVER_FEED_TOKEN";
    private const string IndexSuffix = ".well-known/agent-skills/index.json";
    private const int MaxTokenLength = 4096;
    private readonly string _token;

    private FeedAccess(Uri index, string basePath, string token)
    {
        Index = index;
        BasePath = basePath;
        _token = token;
    }

    public Uri Index { get; }

    /// <summary>Loopback HTTP must bypass any configured proxy so the token cannot be relayed.</summary>
    public bool RequiresDirectConnection => Index.Scheme != Uri.UriSchemeHttps;

    /// <summary>Path of the feed directory. It starts and ends with a slash.</summary>
    public string BasePath { get; }

    public static FeedAccess? FromEnvironment() =>
        Parse(Environment.GetEnvironmentVariable(UrlVariable), Environment.GetEnvironmentVariable(TokenVariable));

    public static FeedAccess? Parse(string? url, string? token)
    {
        var hasUrl = !string.IsNullOrEmpty(url);
        var hasToken = !string.IsNullOrEmpty(token);
        if (!hasUrl && !hasToken)
            return null;
        if (hasUrl != hasToken)
            throw new InvalidDataException($"Set {UrlVariable} and {TokenVariable} together, or set neither.");

        if (!IsBearerToken(token!))
            throw new InvalidDataException($"{TokenVariable} must be a single printable ASCII token.");

        Uri index;
        try
        {
            index = FeedCatalog.ParseIndexUrl(url!);
        }
        catch (InvalidDataException)
        {
            throw new InvalidDataException($"{UrlVariable} must be an HTTPS feed base URL ending in a slash, or its exact index URL.");
        }

        var path = index.AbsolutePath;
        if (index.Scheme != Uri.UriSchemeHttps && index.HostNameType is not (UriHostNameType.IPv4 or UriHostNameType.IPv6))
            throw new InvalidDataException($"{UrlVariable} must use HTTPS. HTTP is allowed only on a literal loopback IP address.");
        if (!path.EndsWith("/" + IndexSuffix, StringComparison.Ordinal) || !IsUnambiguous(WithoutScheme(url!)))
            throw new InvalidDataException($"{UrlVariable} must be an HTTPS feed base URL ending in a slash, or its exact index URL.");

        return new FeedAccess(index, path[..^IndexSuffix.Length], token!);
    }

    public static bool IsBearerToken(string token) =>
        token.Length <= MaxTokenLength && !token.Any(character => character is <= ' ' or > '~');

    public bool Matches(Uri source) => string.Equals(source.AbsoluteUri, Index.AbsoluteUri, StringComparison.Ordinal);

    public bool Contains(Uri url) =>
        url.Scheme == Index.Scheme && url.Port == Index.Port &&
        url.IdnHost.Equals(Index.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
        url.AbsolutePath.StartsWith(BasePath, StringComparison.Ordinal) && IsUnambiguous(url.AbsolutePath);

    // Uri resolves dot segments and unreserved escapes before the path is visible, so check the text as written.
    public bool AllowsLink(string link) => IsUnambiguous(WithoutScheme(link));

    private static string WithoutScheme(string text) => text.Split("://", 2)[^1];

    public AuthenticationHeaderValue? AuthorizationFor(HttpMethod method, Uri? url) =>
        method == HttpMethod.Get && url is { IsAbsoluteUri: true } && Contains(url)
            ? new AuthenticationHeaderValue("Bearer", _token)
            : null;

    // Percent escapes, empty segments and dot segments can hide a path that a server resolves differently.
    private static bool IsUnambiguous(string path) =>
        !path.Contains('%') && !path.Contains("//", StringComparison.Ordinal) &&
        !path.Split('/').Any(segment => segment is "." or "..");

    public override string ToString() => $"FeedAccess {{ Index = {Index.AbsoluteUri}, Token = <redacted> }}";
}

/// <summary>Attaches the feed token to GET requests inside one feed directory and refuses all others.</summary>
internal sealed class FeedBearerHandler(FeedAccess access, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = access.AuthorizationFor(request.Method, request.RequestUri)
            ?? throw new InvalidDataException("A request left the configured private feed directory.");
        return base.SendAsync(request, ct);
    }
}
