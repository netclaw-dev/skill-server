// -----------------------------------------------------------------------
// <copyright file="PluginInspection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
namespace Netclaw.AgentPlugins;

public enum PluginFormat { Portable, Codex }

public enum PluginFileKind { Excluded, Manifest, Skill, Reference }

public enum PluginDiagnosticKind { Review, InvalidSkill }

/// <summary>The subject of a finding, independent of whether a skill was retained.</summary>
public enum PluginDiagnosticCategory { General, Compatibility, Permission, Behavior }

/// <summary>One input file. The digest covers its original bytes, including front matter.</summary>
public sealed record PluginFile(string Path, PluginFileKind Kind, int Size, string Sha256);

public sealed record PluginSkill(string Name, string Description, string Path)
{
    /// <summary>The explicit user-invocable setting, or null if missing or malformed.</summary>
    public bool? UserInvocable { get; init; }
}

public sealed record PluginDiagnostic(PluginDiagnosticKind Kind, string Path, string Message)
{
    public PluginDiagnosticCategory Category { get; init; }
}

/// <summary>
/// Inventory of one package. An incomplete inventory is useful for review.
/// Only the host can authorize publication or decide whether content is trustworthy.
/// </summary>
public sealed class PluginInspection
{
    internal PluginInspection(PluginManifest manifest, List<PluginSkill> skills,
        List<PluginFile> files, List<PluginDiagnostic> diagnostics)
    {
        Format = manifest.Format;
        Name = manifest.Name;
        Version = manifest.Version;
        Skills = skills.AsReadOnly();
        Files = files.AsReadOnly();
        Diagnostics = diagnostics.AsReadOnly();
    }

    public PluginFormat Format { get; }
    public string Name { get; }
    public string? Version { get; }
    public IReadOnlyList<PluginSkill> Skills { get; }
    public IReadOnlyList<PluginFile> Files { get; }
    public IReadOnlyList<PluginDiagnostic> Diagnostics { get; }

    /// <summary>True for incomplete or ambiguous input. Even a clean report cannot establish trust.</summary>
    public bool RequiresReview => Diagnostics.Count != 0;
}
