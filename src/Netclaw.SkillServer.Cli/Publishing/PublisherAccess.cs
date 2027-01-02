// -----------------------------------------------------------------------
// <copyright file="PublisherAccess.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net.Http.Headers;
using Netclaw.SkillServer.Cli.Installation;

namespace Netclaw.SkillServer.Cli.Publishing;

/// <summary>
/// One trusted publisher origin and its bearer token, supplied only through the environment.
/// It is separate from the operator API key and the private feed token.
/// </summary>
internal sealed class PublisherAccess
{
    public const string UrlVariable = "SKILLSERVER_PUBLISHER_URL";
    public const string TokenVariable = "SKILLSERVER_PUBLISHER_TOKEN";
    private readonly string _token;

    private PublisherAccess(Uri origin, string token)
    {
        Origin = origin;
        _token = token;
    }

    public Uri Origin { get; }

    /// <summary>Loopback HTTP must bypass any configured proxy so the token cannot be relayed.</summary>
    public bool RequiresDirectConnection => Origin.Scheme != Uri.UriSchemeHttps;

    public AuthenticationHeaderValue Authorization => new("Bearer", _token);

    public static PublisherAccess FromEnvironment() =>
        Parse(Environment.GetEnvironmentVariable(UrlVariable), Environment.GetEnvironmentVariable(TokenVariable));

    public static PublisherAccess Parse(string? origin, string? token)
    {
        if (string.IsNullOrEmpty(origin) || string.IsNullOrEmpty(token))
            throw new InvalidDataException($"Set {UrlVariable} and {TokenVariable} through trusted configuration.");
        if (!FeedAccess.IsBearerToken(token))
            throw new InvalidDataException($"{TokenVariable} must be a single printable ASCII token.");

        var invalid = new InvalidDataException(
            $"{UrlVariable} must be an HTTPS origin. HTTP is allowed only on a literal loopback IP address.");
        if (origin.IndexOfAny(['?', '#', '@', '\\', '%']) >= 0
            || !Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/")
            throw invalid;

        var loopbackIp = uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback
            && uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6;
        if (uri.Scheme != Uri.UriSchemeHttps && !loopbackIp)
            throw invalid;

        return new PublisherAccess(uri, token);
    }

    public HttpClientHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = !RequiresDirectConnection
    };

    public override string ToString() => $"PublisherAccess {{ Origin = {Origin.AbsoluteUri}, Token = <redacted> }}";
}
