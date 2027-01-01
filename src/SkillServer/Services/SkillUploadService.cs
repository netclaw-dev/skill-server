// -----------------------------------------------------------------------
// <copyright file="SkillUploadService.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using SkillServer.Data;
using SkillServer.Models;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SkillServer.Services;

/// <summary>
/// Handles skill upload, parsing, and storage.
/// </summary>
public sealed partial class SkillUploadService
{
    private readonly SkillRepository _repository;
    private readonly BlobStorage _blobStorage;
    private readonly UploadScanner _scanner;
    private readonly ILogger<SkillUploadService> _logger;
    private readonly IDeserializer _yamlDeserializer;

    public SkillUploadService(
        SkillRepository repository,
        BlobStorage blobStorage,
        UploadScanner scanner,
        ILogger<SkillUploadService> logger)
    {
        _repository = repository;
        _blobStorage = blobStorage;
        _scanner = scanner;
        _logger = logger;
        _yamlDeserializer = new StaticDeserializerBuilder(new SkillServerYamlContext())
            .WithNamingConvention(HyphenatedNamingConvention.Instance)
            .WithTypeConverter(new CoercingStringMapConverter())
            .IgnoreUnmatchedProperties()
            .Build();
    }

    /// <summary>
    /// Uploads a skill from a SKILL.md file.
    /// </summary>
    public Task<UploadResult> UploadSkillMdAsync(
        SkillName name,
        SkillVersionString version,
        Stream content,
        string? category = null,
        CancellationToken ct = default) =>
        UploadSkillMdAsync(name, version, content, [], category, ct);

    private async Task<UploadResult> UploadSkillMdAsync(
        SkillName name,
        SkillVersionString version,
        Stream content,
        IReadOnlyList<SkillArchiveResource> resources,
        string? category,
        CancellationToken ct)
    {
        // Read content
        using var reader = new StreamReader(content);
        var skillMdContent = await reader.ReadToEndAsync(ct);

        // Parse frontmatter
        var frontmatter = ParseFrontmatter(skillMdContent);
        if (frontmatter is null)
        {
            return new UploadRejected("Invalid SKILL.md: missing or invalid YAML frontmatter.");
        }

        // Validate frontmatter name matches
        if (!string.IsNullOrEmpty(frontmatter.Name) && !frontmatter.Name.Equals(name.Value, StringComparison.OrdinalIgnoreCase))
        {
            return new UploadRejected($"Frontmatter name '{frontmatter.Name}' does not match upload name '{name.Value}'.");
        }

        var description = frontmatter.Description;
        if (string.IsNullOrWhiteSpace(description))
        {
            return new UploadRejected("SKILL.md must have a description in frontmatter.");
        }

        string? routesToSubagent = null;
        if (frontmatter.Metadata?.TryGetValue("subagent", out var subagent) == true)
        {
            if (!SkillName.TryCreate(subagent, out var subagentName))
                return new UploadRejected("Invalid metadata.subagent value. Must be a valid lowercase kebab-case sub-agent name.");

            routesToSubagent = subagentName.Value.Value;
        }

        if (await _repository.IsPluginMemberAsync(name, ct))
            return new DuplicateVersion($"An active plugin owns the skill name '{name.Value}'.");

        var skill = await _repository.GetSkillByNameAsync(name.Value, ct);
        if (skill is not null && await _repository.GetVersionAsync(skill.Id, version.Value, ct) is not null)
            return new DuplicateVersion($"Version {version.Value} already exists for skill {name.Value}.");

        return await _scanner.ScanAsync(skillMdContent, resources, ct) switch
        {
            UploadScanFailure failure => failure,
            ScanPassed scan => await StoreAsync(scan)
        };

        async Task<UploadResult> StoreAsync(ScanPassed scan)
        {
            var skillId = skill?.Id ?? await _repository.CreateSkillAsync(name.Value, ct);
            var contentBytes = Encoding.UTF8.GetBytes(skillMdContent);
            var (digest, sizeBytes) = await _blobStorage.StoreAsync(contentBytes, ct);

            // Create version
            var parsedDigest = Sha256Digest.Create(digest);
            try
            {
                await _repository.CreateVersionAsync(
                    skillId,
                    version.Value,
                    description,
                    category ?? frontmatter.Metadata?.GetValueOrDefault("category"),
                    SkillTypes.SkillMd,
                    parsedDigest.Value,
                    sizeBytes,
                    ct,
                    routesToSubagent: routesToSubagent);
            }
            catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 1811 &&
                ex.Message.Contains("plugin_name_conflict", StringComparison.Ordinal))
            {
                return new DuplicateVersion($"An active plugin owns the skill name '{name.Value}'.");
            }

            await _repository.UpdateSkillTimestampAsync(skillId, ct);

            _logger.LogInformation("Uploaded skill {Name} version {Version} ({Digest})", name.Value, version.Value, parsedDigest.Value);

            return new Uploaded(name, version, parsedDigest, scan.Verdict);
        }
    }

    /// <summary>
    /// Uploads a skill with additional resource files.
    /// </summary>
    public async Task<UploadResult> UploadSkillWithResourcesAsync(
        SkillName name,
        SkillVersionString version,
        Stream skillMdContent,
        IReadOnlyList<SkillResourceUpload> resources,
        string? category = null,
        CancellationToken ct = default)
    {
        if (resources.Count == 0)
            return await UploadSkillMdAsync(name, version, skillMdContent, category, ct);

        using var skillMdBuffer = new MemoryStream();
        await skillMdContent.CopyToAsync(skillMdBuffer, ct);
        var skillMdBytes = skillMdBuffer.ToArray();

        var resourceContents = new List<SkillArchiveResource>(resources.Count);
        foreach (var resource in resources)
        {
            using var resourceBuffer = new MemoryStream();
            await resource.Content.CopyToAsync(resourceBuffer, ct);
            resourceContents.Add(new SkillArchiveResource(resource.Path, resourceBuffer.ToArray(), resource.UnixMode));
        }

        // First upload the SKILL.md
        using var skillMdUploadStream = new MemoryStream(skillMdBytes, writable: false);
        var result = await UploadSkillMdAsync(name, version, skillMdUploadStream, resourceContents, category, ct);
        if (result is not Uploaded)
            return result;

        // Get the version ID
        var skill = await _repository.GetSkillByNameAsync(name.Value, ct);
        if (skill is null) return new UploadRejected("Skill not found after upload.");

        var skillVersion = await _repository.GetVersionAsync(skill.Id, version.Value, ct);
        if (skillVersion is null) return new UploadRejected("Version not found after upload.");

        // Store resource files
        foreach (var resource in resourceContents)
        {
            var (digest, sizeBytes) = await _blobStorage.StoreAsync(resource.Content, ct);
            var parsedDigest = Sha256Digest.Create(digest);
            await _repository.AddFileAsync(skillVersion.Id, resource.Path.Value, parsedDigest.Value, sizeBytes, ct, resource.UnixMode);
            _logger.LogDebug("Added resource {Path} ({Digest})", resource.Path.Value, parsedDigest.Value);
        }

        var archiveBytes = SkillArchiveResource.BuildZip(skillMdBytes, resourceContents);
        var (archiveDigest, archiveSizeBytes) = await _blobStorage.StoreAsync(archiveBytes, ct);
        var parsedArchiveDigest = Sha256Digest.Create(archiveDigest);
        await _repository.UpdateVersionArtifactAsync(
            skillVersion.Id, SkillTypes.Archive, parsedArchiveDigest.Value, archiveSizeBytes, ct);

        _logger.LogDebug("Added archive artifact for {Name} {Version} ({Digest})", name.Value, version.Value, parsedArchiveDigest.Value);

        return result;
    }

    private SkillFrontmatter? ParseFrontmatter(string content)
    {
        var match = FrontmatterRegex().Match(content);
        if (!match.Success)
            return null;

        try
        {
            var yaml = match.Groups[1].Value;
            return _yamlDeserializer.Deserialize<SkillFrontmatter>(yaml);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse SKILL.md frontmatter");
            return null;
        }
    }

    [GeneratedRegex(@"^---\s*\n(.*?)\n---", RegexOptions.Singleline)]
    private static partial Regex FrontmatterRegex();

    /// <summary>
    /// Deserializes a YAML mapping into a <see cref="Dictionary{TKey,TValue}"/> of strings,
    /// coercing every value to a string regardless of whether the source node is a scalar,
    /// a sequence, or a nested mapping. Sequences are joined with ", " and nested mappings are
    /// flattened to "key: value" pairs.
    /// </summary>
    /// <remarks>
    /// Without this, a metadata value that is anything other than a plain scalar (for example a
    /// list of tags) causes the default deserializer to throw, which discards the entire skill.
    /// Coercing to a string instead keeps the skill valid and preserves the information.
    /// </remarks>
    private sealed class CoercingStringMapConverter : IYamlTypeConverter
    {
        public bool Accepts(Type type) => type == typeof(Dictionary<string, string>);

        public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // A `metadata:` key with no value deserializes as a null scalar; treat it as empty.
            if (parser.TryConsume<Scalar>(out _))
                return result;

            parser.Consume<MappingStart>();
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var key = parser.Consume<Scalar>().Value;
                result[key] = ReadValueAsString(parser);
            }

            return result;
        }

        private static string ReadValueAsString(IParser parser)
        {
            if (parser.TryConsume<Scalar>(out var scalar))
                return scalar.Value;

            if (parser.TryConsume<SequenceStart>(out _))
            {
                var items = new List<string>();
                while (!parser.TryConsume<SequenceEnd>(out _))
                    items.Add(ReadValueAsString(parser));
                return string.Join(", ", items);
            }

            if (parser.TryConsume<MappingStart>(out _))
            {
                var pairs = new List<string>();
                while (!parser.TryConsume<MappingEnd>(out _))
                {
                    var nestedKey = parser.Consume<Scalar>().Value;
                    pairs.Add($"{nestedKey}: {ReadValueAsString(parser)}");
                }
                return string.Join(", ", pairs);
            }

            // Anchors, aliases, or any node shape we don't model: skip without throwing.
            parser.SkipThisAndNestedEvents();
            return string.Empty;
        }

        public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer)
            => throw new NotSupportedException($"{nameof(CoercingStringMapConverter)} is read-only.");
    }
}

public readonly record struct SkillResourceUpload(ResourcePath Path, Stream Content, int? UnixMode);

/// <summary>
/// SKILL.md frontmatter structure.
/// </summary>
internal sealed class SkillFrontmatter
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? License { get; set; }
    public string? Compatibility { get; set; }
    public Dictionary<string, string>? Metadata { get; set; }
}
