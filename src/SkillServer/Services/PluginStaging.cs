// -----------------------------------------------------------------------
// <copyright file="PluginStaging.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
namespace SkillServer.Services;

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
    public sealed record Pending(bool Created, bool RequiresReview) : StageResult;
    public sealed record Rejected : StageResult;
    public sealed record Approved : StageResult;
    public sealed record Conflict(string Reason) : StageResult;

    internal static StageResult Decide(StoredDecision? prior, string? contender, bool hasWarnings) =>
        prior?.Status switch
        {
            "rejected" => new Rejected(),
            "approved" when prior.SameReport => new Approved(),
            "approved" => new Conflict("Approval requires the original policy and inspection report."),
            null or "pending" when contender == "approved" => new Conflict("Version already claimed. Use a new version."),
            null or "pending" => new Pending(prior is null, hasWarnings || contender is not null),
            _ => throw new InvalidDataException("Unknown stored plugin decision.")
        };
}
