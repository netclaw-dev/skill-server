// -----------------------------------------------------------------------
// <copyright file="PluginReader.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;

namespace Netclaw.AgentPlugins;

/// <summary>Reads an inert snapshot. Does not execute, extract, publish or download files.</summary>
public static class PluginReader
{
    public const int MaxArchiveBytes = 16 * 1024 * 1024;

    /// <summary>Inspect an existing local checkout with a stable directory tree.</summary>
    /// <exception cref="InvalidDataException">The package is unsafe or the selected manifest is invalid.</exception>
    public static PluginInspection InspectDirectory(string directory) => Inspect(PluginFiles.FromDirectory(directory));

    /// <summary>Inspect regular files keyed by slash-separated paths relative to the plugin root.</summary>
    public static PluginInspection InspectFiles(IReadOnlyDictionary<string, byte[]> files) =>
        Inspect(PluginFiles.FromFiles(files));

    /// <summary>Inspect a ZIP rooted at the plugin directory. Limit request size before buffering.</summary>
    /// <exception cref="InvalidDataException">The archive is unsafe or the selected manifest is invalid.</exception>
    public static PluginInspection InspectZip(byte[] archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (archive.Length is 0 or > MaxArchiveBytes)
            throw new InvalidDataException("Expected a nonempty ZIP up to 16 MiB.");

        var files = new PluginFiles();
        PluginZip.Read(archive, files);
        return Inspect(files);
    }

    internal static PluginInspection Inspect(PluginFiles source)
    {
        var files = source.Contents;
        var manifest = PluginManifest.Read(files);
        var diagnostics = manifest.Warnings.Select(w =>
            new PluginDiagnostic(PluginDiagnosticKind.Review, manifest.Path, w)).ToList();
        var skills = new List<PluginSkill>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inventory = new List<PluginFile>(files.Count);
        var groups = new Dictionary<string, bool>(StringComparer.Ordinal);
        var paths = files.Keys.Order(StringComparer.Ordinal).ToArray();

        foreach (var path in paths)
        {
            if (!path.EndsWith("/SKILL.md", StringComparison.Ordinal))
                continue;

            var folder = path[..^"/SKILL.md".Length];
            var split = folder.LastIndexOf('/');
            if (split < 0 || !manifest.SkillRoots.Contains(folder[..split], StringComparer.Ordinal))
                continue;

            if (groups.Count >= 256 || groups.Keys.Any(other =>
                folder.StartsWith(other + "/", StringComparison.Ordinal) ||
                other.StartsWith(folder + "/", StringComparison.Ordinal)))
                throw new InvalidDataException("Too many skill directories or overlapping skill roots.");

            var header = SkillHeader.Read(files[path]);
            if (header is not null && !names.Add(header.Name))
                throw new InvalidDataException("Two skills declare the same identity.");
            var mismatch = header is not null && header.Name != folder[(split + 1)..];
            var valid = header is not null && !(mismatch && manifest.Format == PluginFormat.Portable);
            groups.Add(folder, valid);
            if (header is null || !valid)
            {
                diagnostics.Add(mismatch
                    ? new(PluginDiagnosticKind.InvalidSkill, path, "Portable skill name must match its directory.")
                        { Category = PluginDiagnosticCategory.Compatibility }
                    : new(PluginDiagnosticKind.InvalidSkill, path, "Invalid skill name, description, front matter or Markdown body."));
                continue;
            }

            if (mismatch)
                diagnostics.Add(new(PluginDiagnosticKind.Review, path, "Codex skill uses a different name from its directory.")
                    { Category = PluginDiagnosticCategory.Compatibility });
            foreach (var field in header.ReviewFields.Order(StringComparer.Ordinal))
                diagnostics.Add(ReviewSetting(path, field));

            skills.Add(new PluginSkill(header.Name, header.Description, path) { UserInvocable = header.UserInvocable });
        }

        foreach (var path in paths)
        {
            var bytes = files[path];
            var kind = path == manifest.Path ? PluginFileKind.Manifest : Classify(path, bytes, groups);
            inventory.Add(new PluginFile(path, kind, bytes.Length, Convert.ToHexStringLower(SHA256.HashData(bytes))));
            if (kind == PluginFileKind.Excluded)
                diagnostics.Add(new(PluginDiagnosticKind.Review, path, "Excluded from the skills-only inventory."));
        }
        if (skills.Count == 0)
            diagnostics.Add(new(PluginDiagnosticKind.Review, manifest.Path, "The plugin has no usable skills."));

        return new PluginInspection(manifest, skills, inventory, diagnostics);
    }

    private static PluginDiagnostic ReviewSetting(string path, string field)
    {
        var (category, message) = field switch
        {
            "allowed-tools" => (PluginDiagnosticCategory.Permission, "Review the tools pre-approved by 'allowed-tools'."),
            "invocable" => (PluginDiagnosticCategory.Compatibility, "Unrecognized 'invocable' field. Claude Code uses 'user-invocable'."),
            "user-invocable" => (PluginDiagnosticCategory.Compatibility, "Expected an unquoted true or false for 'user-invocable'."),
            _ => (PluginDiagnosticCategory.Behavior, $"Review the '{field}' setting before publication.")
        };
        return new PluginDiagnostic(PluginDiagnosticKind.Review, path, message) { Category = category };
    }

    private static PluginFileKind Classify(string path, byte[] bytes, Dictionary<string, bool> groups)
    {
        for (var i = path.LastIndexOf('/'); i >= 0; i = path.LastIndexOf('/', i - 1))
        {
            if (!groups.TryGetValue(path[..i], out var valid))
                continue;

            var relative = path[(i + 1)..];
            if (!valid)
                break;
            if (relative == "SKILL.md")
                return PluginFileKind.Skill;
            if (relative.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                && !relative.EndsWith("/SKILL.md", StringComparison.OrdinalIgnoreCase)
                && relative.Split('/').All(p => !p.StartsWith('.')
                    && !p.Equals("scripts", StringComparison.OrdinalIgnoreCase)
                    && !p.Equals("hooks", StringComparison.OrdinalIgnoreCase))
                && SkillHeader.IsMarkdown(bytes))
                return PluginFileKind.Reference;
            break;
        }
        return PluginFileKind.Excluded;
    }
}
