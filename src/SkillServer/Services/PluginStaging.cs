// -----------------------------------------------------------------------
// <copyright file="PluginStaging.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using SkillServer.Models;

namespace SkillServer.Services;

internal closed record PluginOrigin
{
    public sealed record Upload(AuthenticatedOperator Submitter, string? ReportedCommit) : PluginOrigin;

    internal sealed record Promotion(long Epoch, long Generation);

    public sealed record ServerSync : PluginOrigin
    {
        public string SourceId { get; }
        public string ResolvedCommit { get; }
        internal string? SourceReview { get; init; }
        internal Promotion? Intent { get; init; }

        public ServerSync(string sourceId, string resolvedCommit)
        {
            if (!PluginBinding.IsValidId(sourceId))
                throw new ArgumentException("Expected a registered source ID.", nameof(sourceId));
            if (resolvedCommit.Length is not (40 or 64) || !resolvedCommit.All(char.IsAsciiHexDigit))
                throw new ArgumentException("Expected a full Git commit ID.", nameof(resolvedCommit));
            SourceId = sourceId;
            ResolvedCommit = resolvedCommit.ToLowerInvariant();
        }
    }
}

internal sealed record PluginBinding(string PluginId, string ManifestName)
{
    internal static bool IsValidId(string id) =>
        id.Length is >= 1 and <= 64 && id[0] is not ('-' or '.') && id[^1] is not ('-' or '.')
        && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '.')
        && !id.Contains("..", StringComparison.Ordinal) && !id.Contains("--", StringComparison.Ordinal);

    internal static Dictionary<string, PluginBinding> Load(IConfiguration configuration)
    {
        var bindings = new Dictionary<string, PluginBinding>(StringComparer.Ordinal);
        foreach (var entry in configuration.GetSection("SkillServer:PluginBindings").GetChildren())
        {
            if (!IsValidId(entry.Key) || entry.Value is not { } name || !IsValidId(name))
                throw new InvalidOperationException($"Expected a valid plugin ID and manifest name at {entry.Path}.");
            bindings.Add(entry.Key, new PluginBinding(entry.Key, name));
        }
        return bindings;
    }
}

internal sealed record StoredDecision(string Status, bool SameReport);

internal closed record StageResult
{
    public sealed record Pending(Sha256Digest Digest, bool Created, bool RequiresReview) : StageResult;
    public sealed record Rejected(Sha256Digest Digest) : StageResult;
    public sealed record Approved(Sha256Digest Digest) : StageResult;
    public sealed record Invalid(string Reason) : StageResult;
    public sealed record Conflict(string Reason) : StageResult;

    internal static StageResult Decide(Sha256Digest digest, StoredDecision? prior, string? contender, bool hasWarnings) =>
        prior?.Status switch
        {
            "rejected" => new Rejected(digest),
            "approved" when prior.SameReport => new Approved(digest),
            "approved" => new Conflict("Approval requires the original policy and inspection report."),
            null or "pending" when contender == "approved" => new Conflict("Version already claimed. Use a new version."),
            null or "pending" => new Pending(digest, prior is null, hasWarnings || contender is not null),
            _ => throw new InvalidDataException("Unknown stored plugin decision.")
        };
}
