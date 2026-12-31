// -----------------------------------------------------------------------
// <copyright file="PluginFeedClient.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
namespace Netclaw.SkillClient;

public sealed partial class SkillServerClient
{
    /// <summary>Returns null only when a legacy manifest has no plugin collection.</summary>
    public async Task<NativePluginIndex?> GetNativePluginIndexAsync(CancellationToken ct = default)
    {
        var links = await ResolveVersionAsync(ct);
        return links.Plugins is null ? null : await GetNativePluginIndexAsync(links.Plugins, ct);
    }

    public async Task<NativePluginIndex> GetNativePluginIndexAsync(NativeManifestLink link, CancellationToken ct = default)
    {
        var index = await ReadFeedAsync(link.Href, SkillServerClientJsonContext.Default.NativePluginIndex, ct);
        if (index is not { Kind: "plugin-index", Plugins: not null })
            throw new InvalidDataException("Expected a plugin index.");

        var ids = new HashSet<string>();
        var names = new HashSet<string>();
        foreach (var plugin in index.Plugins)
        {
            if (plugin?.Skills is null || !ids.Add(plugin.PluginId) || plugin is { Revision: null, Version: not null })
                throw new InvalidDataException("Invalid or duplicate plugin.");
            ValidateGroup(plugin.PluginId, plugin.Generation, plugin.Revision, plugin.Skills.Count);
            foreach (var skill in plugin.Skills)
            {
                if (skill is null || !names.Add(skill.Name) || !ValidSkillName(skill.OriginalName))
                    throw new InvalidDataException("Invalid or duplicate plugin skill.");
                ValidateMember(skill.Name, skill.Type, skill.Description, skill.Url, skill.Digest);
            }
        }
        return index;
    }

    public Task<VerifiedArtifactDownload> DownloadNativePluginSkillAsync(
        NativePluginSkill skill, Stream destination, CancellationToken ct = default)
    {
        ValidateMember(skill.Name, skill.Type, skill.Description, skill.Url, skill.Digest);
        return DownloadVerifiedArtifactAsync(skill.Url, skill.Digest, destination, ct);
    }

    private void ValidatePluginGroups(RfcSkillIndex index)
    {
        if (index.Skills is null)
            throw new InvalidDataException("Missing skill inventory.");
        if (index.PluginGroups is null && index.Skills.All(s => s is { PluginId: null, Generation: null, PluginRevision: null }))
            return;

        var ids = new HashSet<string>();
        var expected = new Dictionary<string, RfcPluginGroup>();
        foreach (var group in index.PluginGroups ?? [])
        {
            if (group?.Names is null || !ids.Add(group.PluginId))
                throw new InvalidDataException("Invalid or duplicate plugin group.");
            ValidateGroup(group.PluginId, group.Generation, group.Revision, group.Names.Count);
            foreach (var name in group.Names)
                if (!ValidSkillName(name) || !expected.TryAdd(name, group))
                    throw new InvalidDataException("Invalid or duplicate plugin member name.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var skill in index.Skills)
        {
            if (skill is null || !seen.Add(skill.Name))
                throw new InvalidDataException("Missing or duplicate skill.");
            if (skill is { PluginId: null, Generation: null, PluginRevision: null })
                continue;
            if (!ValidSkillName(skill.Name) || !expected.Remove(skill.Name, out var group)
                || skill.PluginId != group.PluginId || skill.Generation != group.Generation || skill.PluginRevision != group.Revision)
                throw new InvalidDataException("Plugin skill does not match the advertised group.");
            ValidateMember(skill.Name, skill.Type, skill.Description, skill.Url, skill.Digest);
        }
        if (expected.Count != 0)
            throw new InvalidDataException("Incomplete plugin group.");
    }

    private static void ValidateGroup(string id, long generation, string? revision, int count)
    {
        if (!PluginSubmission.IsValidId(id) || generation < 0 || (revision is null) != (count == 0)
            || (revision is not null && !ValidDigest(revision)))
            throw new InvalidDataException("Invalid plugin generation, revision or inventory.");
    }

    private void ValidateMember(string name, string type, string description, string url, string digest)
    {
        if (!ValidSkillName(name) || type != "archive" || string.IsNullOrWhiteSpace(description) || !ValidDigest(digest))
            throw new InvalidDataException("Invalid plugin skill archive.");
        FeedUri(url);
    }

    private static bool ValidSkillName(string? name) =>
        name is not null && PluginSubmission.IsValidId(name) && !name.Contains('.');

    private static bool ValidDigest(string? value) =>
        value is { Length: 71 } && value.StartsWith("sha256:", StringComparison.Ordinal)
        && value.AsSpan(7).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
}
