// -----------------------------------------------------------------------
// <copyright file="SkillArchive.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;

namespace Netclaw.SkillDistribution;

/// <summary>A companion file at a slash-separated path relative to the skill root.</summary>
public readonly record struct SkillArchiveFile(string Path, byte[] Content, int? UnixMode);

/// <summary>Builds the deterministic per-skill ZIP served as a standalone artifact.</summary>
public static class SkillArchive
{
    public const string MarkdownPath = "SKILL.md";
    public const int PermissionBitsMask = 0x1FF;

    private const int RegularFileType = 0x8000;
    private const int DefaultFileMode = 0x1A4; // 0644
    private static readonly DateTimeOffset FixedTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Stores SKILL.md first, then companions in ordinal path order, with a fixed timestamp.</summary>
    public static byte[] BuildZip(byte[] skillMarkdown, IReadOnlyList<SkillArchiveFile> files)
    {
        ArgumentNullException.ThrowIfNull(skillMarkdown);
        ArgumentNullException.ThrowIfNull(files);
        ValidateFiles(files);

        using var archiveStream = new MemoryStream();
        using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddEntry(archive, MarkdownPath, skillMarkdown, unixMode: null);
            foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
                AddEntry(archive, file.Path, file.Content, file.UnixMode);
        }

        return archiveStream.ToArray();
    }

    public static int ToZipExternalAttributes(int? unixMode)
        => unchecked((int)((RegularFileType | NormalizeUnixMode(unixMode)) << 16));

    public static bool IsSafeUnixMode(int unixMode) => unixMode is >= 0 and <= PermissionBitsMask;

    public static int NormalizeUnixMode(int? unixMode)
        => (unixMode ?? DefaultFileMode) & PermissionBitsMask;

    private static void ValidateFiles(IReadOnlyList<SkillArchiveFile> files)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { MarkdownPath };
        foreach (var file in files)
        {
            if (!IsValidPath(file.Path) || file.Content is null)
                throw new ArgumentException($"Invalid skill file '{file.Path}'.", nameof(files));
            if (!seen.Add(file.Path))
                throw new ArgumentException($"Duplicate skill file '{file.Path}'.", nameof(files));
        }
    }

    private static bool IsValidPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 512 || path.Any(c => c is '\\' or ':' || char.IsControl(c)))
            return false;
        return path.Split('/').All(segment => segment.Length != 0 && segment is not ("." or ".."));
    }

    private static void AddEntry(ZipArchive archive, string path, byte[] content, int? unixMode)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.NoCompression);
        entry.LastWriteTime = FixedTimestamp;
        entry.ExternalAttributes = ToZipExternalAttributes(unixMode);

        using var entryStream = entry.Open();
        entryStream.Write(content);
    }
}
