// -----------------------------------------------------------------------
// <copyright file="SkillArtifact.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Formats.Tar;
using System.IO.Compression;

namespace Netclaw.AgentPlugins;

/// <summary>Reads an inert standalone skill and its regular companion files.</summary>
public static class SkillArtifact
{
    public static bool IsValidName(string? name) => SkillHeader.IsValidName(name);

    public static IReadOnlyDictionary<string, byte[]> ReadMarkdown(string expectedName, byte[] markdown)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        if (markdown.Length > PluginFiles.MaxFileBytes)
            throw new InvalidDataException("Skill Markdown exceeds the file size limit.");
        ValidateHeader(expectedName, markdown);
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["SKILL.md"] = markdown };
    }

    public static IReadOnlyDictionary<string, byte[]> ReadArchive(string expectedName, byte[] archive)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (archive.Length is 0 or > PluginReader.MaxArchiveBytes)
            throw new InvalidDataException("Expected a nonempty skill archive up to 16 MiB.");

        var files = new PluginFiles();
        if (archive.AsSpan().StartsWith("PK\u0003\u0004"u8))
            PluginZip.Read(archive, files);
        else if (archive.AsSpan().StartsWith(new byte[] { 0x1f, 0x8b }))
            ReadTarGz(archive, files);
        else
            throw new InvalidDataException("Expected a ZIP or tar.gz skill archive.");

        if (!files.Contents.TryGetValue("SKILL.md", out var markdown))
            throw new InvalidDataException("A skill archive must contain SKILL.md at its root.");
        ValidateHeader(expectedName, markdown);
        foreach (var path in files.Contents.Keys)
        {
            var parts = path.Split('/');
            if (parts[0].Equals("hooks", StringComparison.OrdinalIgnoreCase) ||
                parts[0].Equals("commands", StringComparison.OrdinalIgnoreCase) ||
                parts.Any(part => part.Equals(".claude-plugin", StringComparison.OrdinalIgnoreCase) ||
                                  part.Equals(".codex-plugin", StringComparison.OrdinalIgnoreCase) ||
                                  part.Equals(".mcp.json", StringComparison.OrdinalIgnoreCase) ||
                                  part.Equals(".git", StringComparison.OrdinalIgnoreCase)) ||
                (parts.Length > 1 && parts[^1].Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Skill archive contains another skill or an agent extension.");
        }

        return files.Contents;
    }

    private static void ValidateHeader(string name, byte[] markdown)
    {
        if (SkillHeader.Read(markdown) is not { } header || header.Name != name)
            throw new InvalidDataException("SKILL.md must declare the indexed skill name and a valid description.");
        if (header.ReviewFields.Contains("hooks"))
            throw new InvalidDataException("Standalone skill installs do not support agent hooks.");
    }

    private static void ReadTarGz(byte[] archive, PluginFiles files)
    {
        using var compressed = new MemoryStream(archive, writable: false);
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var tar = new MemoryStream();
        // Bound the expanded container as well as the file inventory. TAR can carry
        // metadata and padding that do not count toward the regular file budget.
        const int maxTarBytes = PluginFiles.MaxTotalBytes + 8 * 1024 * 1024;
        var buffer = new byte[8192];
        int read;
        while ((read = gzip.Read(buffer)) > 0)
        {
            if (tar.Length + read > maxTarBytes)
                throw new InvalidDataException("Expanded TAR exceeds the size limit.");
            tar.Write(buffer, 0, read);
        }

        CheckTarRecords(tar.GetBuffer().AsSpan(0, (int)tar.Length));
        tar.Position = 0;
        using var reader = new TarReader(tar, leaveOpen: true);
        var count = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            if (++count > PluginFiles.MaxEntries)
                throw new InvalidDataException("Too many TAR entries.");

            var path = entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;
            switch (entry.EntryType)
            {
                case TarEntryType.Directory when path is "" or ".":
                    break;
                case TarEntryType.Directory:
                    files.AddDirectory(path.EndsWith('/') ? path[..^1] : path);
                    break;
                case TarEntryType.RegularFile or TarEntryType.V7RegularFile:
                    files.AddFile(path, entry.DataStream ?? Stream.Null, entry.Length);
                    break;
                default:
                    throw new InvalidDataException("TAR contains a link or special file.");
            }
        }
    }
    private static void CheckTarRecords(ReadOnlySpan<byte> tar)
    {
        const int blockSize = 512;
        var count = 0;
        while (tar.Length >= blockSize)
        {
            var header = tar[..blockSize];
            if (!header.ContainsAnyExcept((byte)0))
            {
                if (tar.Length >= 2 * blockSize && !tar.ContainsAnyExcept((byte)0))
                    return;
                break;
            }

            // TarReader can buffer PAX and GNU metadata before returning an entry.
            // Check the record lengths first and let it interpret the validated records.
            var type = header[156];
            if (++count > PluginFiles.MaxEntries ||
                type is not (0 or (byte)'0' or (byte)'5' or (byte)'x' or (byte)'g' or (byte)'L'))
                throw new InvalidDataException("TAR contains too many records or an unsupported entry type.");

            var length = 0;
            foreach (var digit in header.Slice(124, 12).Trim((byte)0).Trim((byte)' '))
            {
                if (digit is < (byte)'0' or > (byte)'7' || length > PluginFiles.MaxFileBytes / 8)
                    throw new InvalidDataException("Invalid TAR record length.");
                length = (length * 8) + digit - '0';
            }

            var padded = ((length + blockSize - 1) / blockSize) * blockSize;
            if (length > PluginFiles.MaxFileBytes || padded > tar.Length - blockSize ||
                (type == '5' && length != 0))
                throw new InvalidDataException("Invalid TAR record length.");

            if (type is (byte)'x' or (byte)'g' or (byte)'L' &&
                (length > 64 * 1024 || tar.Slice(blockSize, length).IndexOf(" size="u8) >= 0))
                throw new InvalidDataException("Unsupported TAR metadata length or size override.");

            tar = tar[(blockSize + padded)..];
        }

        throw new InvalidDataException("Invalid TAR end records.");
    }

}
