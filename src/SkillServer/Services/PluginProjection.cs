// -----------------------------------------------------------------------
// <copyright file="PluginProjection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.AgentPlugins;
using Netclaw.SkillDistribution;
using SkillServer.Models;

namespace SkillServer.Services;

internal sealed record ProjectedMember(string OriginalName, string Name, string Description, string Digest,
    byte[] Archive, string? Verdict, string? BlockReason);

internal sealed class PluginProjection(UploadScanner scanner)
{
    internal async Task<IReadOnlyList<ProjectedMember>> BuildAsync(
        byte[] archive, IReadOnlyDictionary<string, string> aliases, CancellationToken ct,
        PluginInspection? inspection = null)
    {
        ct.ThrowIfCancellationRequested();
        if (archive is null || aliases is null)
            throw new InvalidDataException("Expected a staged ZIP and a skill alias mapping.");
        inspection ??= PluginReader.InspectZip(archive);
        if (PluginPackage.GetErrors(inspection, archive: true).FirstOrDefault() is { } error)
            throw new InvalidDataException(error);

        var members = new Dictionary<SkillName, PluginSkill>();
        foreach (var skill in inspection.Skills)
        {
            var requested = aliases.GetValueOrDefault(skill.Name, skill.Name);
            // SkillName normalizes case and its regex allows a final newline. Feed identities must be canonical.
            if (!SkillName.TryCreate(requested, out var name) || requested != name.Value.Value || requested.EndsWith('\n'))
                throw new InvalidDataException($"Expected a lowercase kebab-case skill name for '{skill.Name}'.");
            if (!members.TryAdd(name.Value, skill))
                throw new InvalidDataException($"'{members[name.Value].Name}' and '{skill.Name}' both publish as '{requested}'.");
        }

        using var source = PluginSkillSource.Open(archive, inspection);
        var results = new List<ProjectedMember>(members.Count);
        foreach (var (name, skill) in members)
        {
            ct.ThrowIfCancellationRequested();
            var projected = source.Project(skill, name.Value);
            var resources = projected.Files
                .Select(f => new SkillArchiveResource(ResourcePath.PluginReference(f.Path), f.Content, f.UnixMode))
                .ToList();
            var digest = Sha256Digest.FromHex(projected.ArchiveDigest);
            (string? verdict, string? reason) = await scanner.ScanAsync(projected.Markdown, resources, ct) switch
            {
                ScanPassed passed => (passed.Verdict?.ToString().ToLowerInvariant(), null),
                UploadBlocked blocked => (blocked.Verdict.ToString().ToLowerInvariant(),
                    $"SkillGuard blocked '{name}' as {blocked.Verdict.ToString().ToLowerInvariant()}."),
                UploadTooLarge => ("too_large", $"'{name}' exceeds SkillGuard's size or resource count limit."),
                ScanUnavailable or null => ("unavailable", $"SkillGuard could not scan '{name}'. Try again later.")
            };
            results.Add(new ProjectedMember(skill.Name, name.Value, skill.Description, digest.Value, projected.Archive, verdict, reason));
        }
        return results.AsReadOnly();
    }
}
