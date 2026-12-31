// -----------------------------------------------------------------------
// <copyright file="PluginSource.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json.Serialization;

namespace SkillServer.Services;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PluginSourceRequest(string Repository, string? Branch = null, string? Tag = null,
    string? Commit = null, string? Path = null, int? IntervalMinutes = null, bool AutoPublish = false)
{
    internal string? Validate()
    {
        if (Repository?.Split('/') is not [var owner, var repo] || owner.Length is 0 or > 39 ||
            owner[0] == '-' || owner[^1] == '-' || owner.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ||
            repo.Length is 0 or > 100 || repo is "." or ".." || !repo.All(IsNameChar))
            return "Expected a public GitHub owner/repository.";
        if ((Branch, Tag, Commit) is not ((not null, null, null) or (null, not null, null) or (null, null, not null)))
            return "Specify exactly one branch, tag or full commit.";
        if (Commit is not null && !IsCommit(Commit))
            return "Expected a full 40-digit hexadecimal commit.";
        if ((Branch ?? Tag) is { } name && (name.Length is 0 or > 255 || name.Contains("..", StringComparison.Ordinal)
            || name.Split('/').Any(p => p.Length == 0 || p[0] == '.' || p[^1] == '.' ||
                p.EndsWith(".lock", StringComparison.Ordinal) || !p.All(IsNameChar))))
            return "Invalid GitHub branch or tag.";
        if (!string.IsNullOrEmpty(Path) && !IsSafePath(Path))
            return "Expected a relative directory without a trailing slash.";
        return IntervalMinutes is < 1 or > 525600 ? "Use a check interval of 1 to 525600 minutes." : null;
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.';
    internal static bool IsCommit(string? value) => value is { Length: 40 } && value.All(char.IsAsciiHexDigit);
    internal static bool IsSafePath(string path) =>
        path.Length is > 0 and <= 512 && !path.Any(char.IsControl) && path.AsSpan().IndexOfAny("\\:*?\"<>|") < 0
        && path.IsNormalized() && path.Split('/') is { Length: <= 32 } parts
        && parts.All(p => p.Length is > 0 and <= 255 && p[^1] is not ('.' or ' '));
}

internal closed record SourceChange
{
    internal sealed record Configure(PluginSourceRequest Settings) : SourceChange;
    internal sealed record Disable : SourceChange;
    internal sealed record Resume : SourceChange;
}

internal sealed record PluginSource(string PluginId, string SourceId, string ManifestName, string Repository,
    string Path, string? Branch, string? Tag, string? Commit, int? IntervalMinutes, bool AutoPublish,
    bool Enabled, long Epoch, DateTimeOffset? LastCheck, string? LastResult, string? LastError, string? LastSuccessfulCommit,
    string? LastDigest, string? PendingDigest, DateTimeOffset? NextCheck, DateTimeOffset? RetryAfter,
    long Generation, bool Paused, long? ActiveReleaseId, string? ActiveRevision);

internal sealed class SourceException(int status, string message, DateTimeOffset? retryAfter = null) : Exception(message)
{
    internal int Status { get; } = status;
    internal DateTimeOffset? RetryAfter { get; } = retryAfter;
}
