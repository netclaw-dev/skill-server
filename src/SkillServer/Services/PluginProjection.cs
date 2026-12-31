// -----------------------------------------------------------------------
// <copyright file="PluginProjection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Netclaw.AgentPlugins;
using SkillServer.Models;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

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

        using var input = new MemoryStream(archive, writable: false);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: false, Encoding.UTF8);
        var files = inspection.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var results = new List<ProjectedMember>(members.Count);
        foreach (var (name, skill) in members)
        {
            ct.ThrowIfCancellationRequested();
            var bytes = ReadFile(zip, files[skill.Path], out _);
            var markdown = Encoding.UTF8.GetString(bytes);
            if (name.Value != skill.Name)
            {
                markdown = Rename(markdown, skill.Name, name);
                bytes = Encoding.UTF8.GetBytes(markdown);
            }

            var folder = skill.Path[..^"SKILL.md".Length];
            var resources = new List<SkillArchiveResource>();
            foreach (var file in inspection.Files)
            {
                if (file.Kind != PluginFileKind.Reference || !file.Path.StartsWith(folder, StringComparison.Ordinal))
                    continue;
                var path = ResourcePath.PluginReference(file.Path[folder.Length..]);
                var content = ReadFile(zip, file, out var mode);
                resources.Add(new SkillArchiveResource(path, content, mode));
            }

            var artifact = SkillArchiveBuilder.BuildZip(bytes, resources);
            var digest = Sha256Digest.FromHex(Convert.ToHexStringLower(SHA256.HashData(artifact)));
            (string? verdict, string? reason) = await scanner.ScanAsync(markdown, resources, ct) switch
            {
                ScanPassed passed => (passed.Verdict?.ToString().ToLowerInvariant(), null),
                UploadBlocked blocked => (blocked.Verdict.ToString().ToLowerInvariant(),
                    $"SkillGuard blocked '{name}' as {blocked.Verdict.ToString().ToLowerInvariant()}."),
                UploadTooLarge => ("too_large", $"'{name}' exceeds SkillGuard's size or resource count limit."),
                ScanUnavailable or null => ("unavailable", $"SkillGuard could not scan '{name}'. Try again later.")
            };
            results.Add(new ProjectedMember(skill.Name, name.Value, skill.Description, digest.Value, artifact, verdict, reason));
        }
        return results.AsReadOnly();
    }

    private static byte[] ReadFile(ZipArchive zip, PluginFile file, out int? mode)
    {
        var entry = zip.GetEntry(file.Path);
        if (entry is null || entry.Length != file.Size)
            throw new InvalidDataException($"Missing or inconsistent ZIP entry '{file.Path}'.");
        var unixMode = entry.ExternalAttributes >>> 16;
        mode = unixMode == 0 ? null : SkillArchiveBuilder.NormalizeUnixMode(unixMode);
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

    private static string Rename(string markdown, string original, SkillName name)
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
            var replacement = name.Value;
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

            if (header.Length + replacement.Length - (to - from) > 16 * 1024)
                throw new InvalidDataException($"Aliasing '{original}' would exceed the 16,384 character front matter limit.");
            return string.Concat(markdown.AsSpan(0, from), replacement, markdown.AsSpan(to));
        }
        throw new InvalidDataException($"Missing front matter name for '{original}'.");
    }
}
