// -----------------------------------------------------------------------
// <copyright file="PluginSkillSource.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Netclaw.AgentPlugins;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Netclaw.SkillDistribution;

/// <summary>One skill projected out of a plugin ZIP: its distributed Markdown, companions and standalone archive.</summary>
public sealed record ProjectedSkill(
    string Markdown, IReadOnlyList<SkillArchiveFile> Files, byte[] Archive, string ArchiveDigest);

/// <summary>Projects the skills of an inspected plugin ZIP into standalone skill archives.</summary>
public sealed class PluginSkillSource : IDisposable
{
    private const int MaxFrontMatterChars = 16 * 1024;

    private readonly PluginInspection _inspection;
    private readonly Dictionary<string, PluginFile> _files;
    private readonly ZipArchive _zip;

    private PluginSkillSource(PluginInspection inspection, ZipArchive zip)
    {
        _inspection = inspection;
        _zip = zip;
        _files = inspection.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
    }

    /// <summary>Pair the original ZIP bytes with the inspection of those same bytes.</summary>
    public static PluginSkillSource Open(byte[] pluginZip, PluginInspection inspection)
    {
        ArgumentNullException.ThrowIfNull(pluginZip);
        ArgumentNullException.ThrowIfNull(inspection);
        var input = new MemoryStream(pluginZip, writable: false);
        return new PluginSkillSource(inspection, new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false, Encoding.UTF8));
    }

    /// <summary>
    /// Build the archive for a skill. A different <paramref name="publishedName"/> rewrites only the
    /// front matter name and keeps the rest of the original bytes.
    /// </summary>
    public ProjectedSkill Project(PluginSkill skill, string publishedName)
    {
        ArgumentNullException.ThrowIfNull(skill);
        if (!SkillArtifact.IsValidName(publishedName))
            throw new ArgumentException("Expected a lowercase kebab-case skill name.", nameof(publishedName));
        if (!_files.TryGetValue(skill.Path, out var skillFile) || !skill.Path.EndsWith(SkillArchive.MarkdownPath, StringComparison.Ordinal))
            throw new ArgumentException($"'{skill.Name}' is not part of this plugin.", nameof(skill));

        var bytes = ReadFile(skillFile, out _);
        var markdown = Encoding.UTF8.GetString(bytes);
        if (publishedName != skill.Name)
        {
            markdown = Rename(markdown, skill.Name, publishedName);
            bytes = Encoding.UTF8.GetBytes(markdown);
        }

        var folder = skill.Path[..^SkillArchive.MarkdownPath.Length];
        var files = new List<SkillArchiveFile>();
        foreach (var file in _inspection.Files)
        {
            if (file.Kind != PluginFileKind.Reference || !file.Path.StartsWith(folder, StringComparison.Ordinal))
                continue;
            var content = ReadFile(file, out var mode);
            files.Add(new SkillArchiveFile(file.Path[folder.Length..], content, mode));
        }

        EnsureReaderAccepts(bytes, files);
        var archive = SkillArchive.BuildZip(bytes, files);
        return new ProjectedSkill(markdown, files.AsReadOnly(), archive, Convert.ToHexStringLower(SHA256.HashData(archive)));
    }

    public void Dispose() => _zip.Dispose();

    // Readers apply PluginFiles rules to every path, so a new artifact must satisfy them, including
    // case-insensitive and file-versus-directory collisions, Windows device names and length limits.
    internal static void EnsureReaderAccepts(byte[] markdown, IReadOnlyList<SkillArchiveFile> files)
    {
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            [SkillArchive.MarkdownPath] = markdown
        };
        foreach (var file in files)
        {
            if (!contents.TryAdd(file.Path, file.Content))
                throw new InvalidDataException($"Duplicate skill file '{file.Path}'.");
        }
        PluginFiles.FromFiles(contents);
    }

    private byte[] ReadFile(PluginFile file, out int? mode)
    {
        var entry = _zip.GetEntry(file.Path);
        if (entry is null || entry.Length != file.Size)
            throw new InvalidDataException($"Missing or inconsistent ZIP entry '{file.Path}'.");
        var unixMode = entry.ExternalAttributes >>> 16;
        mode = unixMode == 0 ? null : SkillArchive.NormalizeUnixMode(unixMode);
        var bytes = new byte[file.Size];
        using var stream = entry.Open();
        stream.ReadExactly(bytes);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != file.Sha256)
            throw new InvalidDataException($"ZIP entry '{file.Path}' differs from the inspected file.");
        return bytes;
    }

    private static string Header(ReadOnlySpan<char> text)
    {
        foreach (var line in text.Split('\n'))
        {
            if (text[line].TrimEnd().SequenceEqual("---"))
                return text[..line.Start].ToString();
        }
        throw new InvalidDataException("Missing SKILL.md front matter delimiter.");
    }

    private static string Rename(string markdown, string original, string name)
    {
        // Parse just the inspected header so YAML marks refer to the original text, including CRLFs.
        var start = markdown.IndexOf('\n') + 1;
        var header = Header(markdown.AsSpan(start));
        var parser = new Parser(new StringReader(header));
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        parser.Consume<MappingStart>();
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            if (parser.Consume<Scalar>().Value != "name")
            {
                parser.SkipThisAndNestedEvents();
                continue;
            }

            var scalar = parser.Consume<Scalar>();
            var from = start + (int)scalar.Start.Index;
            var to = start + (int)scalar.End.Index;
            var replacement = name;
            if (scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted)
            {
                from++;
                to--;
            }
            else if (scalar.Style is ScalarStyle.Literal or ScalarStyle.Folded)
            {
                // A valid block name has one nonempty content line. Keep the indicator, comments and indentation.
                from = markdown.LastIndexOf(original, to - 1, to - from, StringComparison.Ordinal);
                if (from < start)
                    throw new InvalidDataException($"Cannot locate the block scalar for '{original}'.");
                to = from + original.Length;
            }
            else if (replacement == "null")
                replacement = "'null'";

            if (header.Length + replacement.Length - (to - from) > MaxFrontMatterChars)
                throw new InvalidDataException($"Aliasing '{original}' would exceed the 16,384 character front matter limit.");
            return string.Concat(markdown.AsSpan(0, from), replacement, markdown.AsSpan(to));
        }
        throw new InvalidDataException($"Missing front matter name for '{original}'.");
    }
}
