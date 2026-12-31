// -----------------------------------------------------------------------
// <copyright file="PluginPackage.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Text;

namespace Netclaw.AgentPlugins;

/// <summary>Build a reproducible skills-only ZIP from a validated plugin source.</summary>
public static class PluginPackage
{
    /// <summary>Report inspection findings that block packaging. An existing ZIP must already omit excluded files.</summary>
    public static IEnumerable<string> GetErrors(PluginInspection inspection, bool archive = false)
    {
        foreach (var issue in inspection.Diagnostics.Where(d => d.Kind == PluginDiagnosticKind.InvalidSkill))
            yield return $"{issue.Path}: {issue.Message}";
        if (inspection.Skills.Count == 0)
            yield return "The plugin must contain at least one valid skill.";
        if (archive && inspection.Files.Any(f => f.Kind == PluginFileKind.Excluded))
            yield return "ZIP contains excluded files. Package the plugin directory first.";
        // A Codex manifest can select an additional root outside skills/.
        if (inspection.Skills.Any(s => s.Path.Split('/').Any(IsPrivateDirectory)))
            yield return "Skills cannot be packaged from Git, workflow or environment directories.";
    }

    private static bool IsPrivateDirectory(string name) =>
        name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(".github", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(".env", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase);

    /// <summary>Package a stable local tree, checking it against the prior inspection if supplied.</summary>
    public static byte[] Create(string directory, PluginInspection? inspection = null) =>
        Create(PluginFiles.FromDirectory(directory), inspection);

    /// <summary>Package plugin-relative regular files entirely in memory, optionally checking a prior inspection.</summary>
    public static byte[] Create(IReadOnlyDictionary<string, byte[]> files, PluginInspection? inspection = null) =>
        Create(PluginFiles.FromFiles(files), inspection);

    private static byte[] Create(PluginFiles source, PluginInspection? inspection)
    {
        var current = PluginReader.Inspect(source);
        if (inspection != null && !current.Files.SequenceEqual(inspection.Files))
            throw new InvalidDataException("Plugin files changed during packaging. Inspect a stable checkout.");
        if (GetErrors(current).FirstOrDefault() is { } error)
            throw new InvalidDataException(error);

        var included = current.Files
            .Where(f => f.Kind is PluginFileKind.Manifest or PluginFileKind.Skill or PluginFileKind.Reference)
            .OrderBy(f => f.Path, StringComparer.Ordinal)
            .ToArray();

        // ZIP32 with stored files, UTF-8 names, no comments, extras or data descriptors.
        var size = 22 + included.Sum(f => 30 + 46 + 2 * Encoding.UTF8.GetByteCount(f.Path) + f.Size);
        if (size > PluginReader.MaxArchiveBytes)
            throw new InvalidDataException("Stored plugin ZIP would exceed 16 MiB.");

        using var output = new MemoryStream(size);
        int centralDirectory;
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            foreach (var file in included)
            {
                var entry = zip.CreateEntry(file.Path, CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                entry.ExternalAttributes = 0x81A4 << 16; // regular file, 0644
                using var stream = entry.Open();
                stream.Write(source.Contents[file.Path]);
            }
            centralDirectory = (int)output.Position;
        }

        var archive = output.ToArray();
        // ZipArchive stamps the host OS in each central header. Always declare Unix
        // so the same 0644 attributes mean the same thing on Windows and Unix.
        foreach (var file in included)
        {
            archive[centralDirectory + 5] = 3;
            centralDirectory += 46 + Encoding.UTF8.GetByteCount(file.Path);
        }

        if (!PluginReader.InspectZip(archive).Files.SequenceEqual(included))
            throw new InvalidDataException("Packaged files do not match the inspected plugin.");
        return archive;
    }
}
