// -----------------------------------------------------------------------
// <copyright file="FeedCatalog.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.AgentPlugins;
using Netclaw.SkillClient;

namespace Netclaw.SkillServer.Cli.Installation;

internal sealed class FeedCatalog(Uri indexUrl) : IDisposable
{
    private const string IndexPath = ".well-known/agent-skills/index.json";
    private const int MaxSkills = 256;
    private readonly SkillServerClient _client = new(indexUrl.GetLeftPart(UriPartial.Authority));

    public static Uri ParseIndexUrl(string value)
    {
        if (value != value.Trim() || value.Contains('\\') || value.Any(char.IsControl) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var source) ||
            (source.Scheme != "https" && !(source.Scheme == "http" && source.IsLoopback)) ||
            source.Host.Length == 0 || !IsCleanUrl(source))
            throw new InvalidDataException("Use an HTTPS feed URL without credentials, a query or a fragment. HTTP is allowed on loopback.");

        return source.AbsolutePath.EndsWith('/') ? new Uri(source, IndexPath) : source;
    }

    public async Task<Dictionary<string, RfcSkillEntry>> ReadAsync(CancellationToken ct)
    {
        var index = await _client.GetRfcIndexAtAsync(indexUrl, ct);
        if (index.Skills.Count > MaxSkills)
            throw new InvalidDataException("The feed exceeds the 256-skill limit.");

        var entries = new Dictionary<string, RfcSkillEntry>(StringComparer.Ordinal);
        foreach (var entry in index.Skills)
        {
            if (entry is null || !SkillArtifact.IsValidName(entry.Name) || !entries.TryAdd(entry.Name, entry))
                throw new InvalidDataException("The feed contains an invalid or duplicate skill name.");
            if (!DigestText.IsArtifactDigest(entry.Digest))
                throw new InvalidDataException($"Skill '{entry.Name}' lacks a valid SHA-256 digest.");
            if (entry.Type is not ("skill-md" or "archive") ||
                (entry.Type == "skill-md" && entry.Resources is { Count: > 0 }))
                throw new InvalidDataException($"Skill '{entry.Name}' uses an unsupported artifact layout. Package companion files in an archive.");
            ResolveArtifact(entry.Url);
        }

        return entries;
    }

    public async Task<IReadOnlyDictionary<string, byte[]>> DownloadAsync(RfcSkillEntry entry, CancellationToken ct)
    {
        var artifactUrl = ResolveArtifact(entry.Url);
        var bytes = await _client.DownloadVerifiedArtifactBytesAsync(artifactUrl.AbsoluteUri, entry.Digest, ct);
        return entry.Type == "skill-md"
            ? SkillArtifact.ReadMarkdown(entry.Name, bytes)
            : SkillArtifact.ReadArchive(entry.Name, bytes);
    }

    private Uri ResolveArtifact(string? link)
    {
        if (string.IsNullOrWhiteSpace(link) || link != link.Trim() || link.Contains('\\') ||
            link.StartsWith("//", StringComparison.Ordinal) || link.Any(char.IsControl) ||
            !Uri.TryCreate(indexUrl, link, out var resolved) || !IsCleanUrl(resolved) ||
            resolved.Scheme != indexUrl.Scheme || resolved.Port != indexUrl.Port ||
            !resolved.IdnHost.Equals(indexUrl.IdnHost, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("An artifact link must stay on the feed origin and omit credentials, queries and fragments.");

        return resolved;
    }

    private static bool IsCleanUrl(Uri url) =>
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0;

    public void Dispose() => _client.Dispose();
}

internal static class DigestText
{
    public static bool IsArtifactDigest(string? value) =>
        value is { Length: 71 } && value.StartsWith("sha256:", StringComparison.Ordinal) &&
        ContainsOnlyLowerHex(value.AsSpan(7));

    public static bool IsFileDigest(string? value) =>
        value is { Length: 64 } && ContainsOnlyLowerHex(value);

    private static bool ContainsOnlyLowerHex(ReadOnlySpan<char> value)
    {
        foreach (var character in value)
        {
            if (character is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
                return false;
        }

        return true;
    }
}
