// -----------------------------------------------------------------------
// <copyright file="CloudflareIndex.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Netclaw.SkillDistribution;

/// <summary>A downloadable artifact: the URL the host serves it from and the digest of those exact bytes.</summary>
public readonly record struct ServedFile
{
    private ServedFile(string url, string digest)
    {
        Url = url;
        Digest = digest;
    }

    public string Url { get; }

    public string Digest { get; }

    /// <summary>Use when the host already holds a verified digest, such as a content-addressed blob.</summary>
    public static ServedFile Create(string url, string digest)
    {
        ValidateUrl(url);
        if (!ArtifactDigest.TryNormalize(digest, out var normalized))
            throw new ArgumentException("Expected a SHA-256 digest: sha256: followed by 64 hex characters.", nameof(digest));
        return new ServedFile(url, normalized);
    }

    /// <summary>Digest the bytes that will actually be served.</summary>
    public static ServedFile FromBytes(string url, ReadOnlySpan<byte> served)
    {
        ValidateUrl(url);
        return new ServedFile(url, ArtifactDigest.Compute(served));
    }

    internal bool IsDefault => Url is null;

    // Hosts build URLs from persisted resource paths, which may contain spaces. Writing them as stored keeps old indexes valid.
    private static void ValidateUrl(string url)
    {
        if (string.IsNullOrEmpty(url))
            throw new ArgumentException("Expected a nonempty URL.", nameof(url));
    }
}

public static class CloudflareSkillTypes
{
    public const string SkillMd = "skill-md";
    public const string Archive = "archive";
}

/// <summary>A companion file served beside a standalone skill.</summary>
public sealed record IndexedResource(string Path, ServedFile File, int? UnixMode = null);

/// <summary>A standalone skill version. The host decides its URLs.</summary>
public sealed record IndexedSkill(
    string Name, string Type, string Description, string? Version, ServedFile File,
    IReadOnlyList<IndexedResource>? Resources = null);

public sealed record IndexedPluginSkill(string Name, string Type, string Description, ServedFile File);

/// <summary>The skills of one plugin revision, in the order the host lists them.</summary>
public sealed record IndexedPlugin(
    string PluginId, long Generation, string? Revision, IReadOnlyList<IndexedPluginSkill> Skills);

/// <summary>Cloudflare Agent Skills Discovery RFC v0.2.0 index.</summary>
public sealed record CloudflareSkillIndex
{
    public const string SchemaUrl = "https://schemas.agentskills.io/discovery/0.2.0/schema.json";

    [JsonPropertyName("$schema")]
    public string Schema { get; init; } = SchemaUrl;

    [JsonPropertyName("skills")]
    public required IReadOnlyList<CloudflareSkillEntry> Skills { get; init; }

    [JsonPropertyName("pluginGroups")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CloudflarePluginGroup>? PluginGroups { get; init; }
}

public sealed record CloudflareSkillEntry
{
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    [JsonPropertyName("type")]
    public required string Type { get; init; }

    [JsonPropertyName("description")]
    public required string Description { get; init; }

    [JsonPropertyName("url")]
    public required string Url { get; init; }

    [JsonPropertyName("digest")]
    public required string Digest { get; init; }

    [JsonPropertyName("version")]
    public string? Version { get; init; }

    [JsonPropertyName("resources")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CloudflareResourceEntry>? Resources { get; init; }

    [JsonPropertyName("pluginId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PluginId { get; init; }

    [JsonPropertyName("generation")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? Generation { get; init; }

    [JsonPropertyName("pluginRevision")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PluginRevision { get; init; }
}

public sealed record CloudflareResourceEntry
{
    [JsonPropertyName("path")]
    public required string Path { get; init; }

    [JsonPropertyName("digest")]
    public required string Digest { get; init; }

    [JsonPropertyName("url")]
    public required string Url { get; init; }

    [JsonPropertyName("unixMode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? UnixMode { get; init; }
}

public sealed record CloudflarePluginGroup(
    string PluginId, long Generation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Revision,
    IReadOnlyList<string> Names);

[JsonSerializable(typeof(CloudflareSkillIndex))]
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal sealed partial class CloudflareIndexJsonContext : JsonSerializerContext;

/// <summary>Assembles and writes the discovery index from artifacts the host has already located.</summary>
public static class CloudflareIndex
{
    /// <summary>
    /// Entries sort by ordinal name. Resources and plugin names keep the order supplied. Plugin skills
    /// carry no version or resources, and <c>pluginGroups</c> is omitted when there are no plugins.
    /// </summary>
    public static CloudflareSkillIndex Build(
        IEnumerable<IndexedSkill> skills, IEnumerable<IndexedPlugin>? plugins = null)
    {
        ArgumentNullException.ThrowIfNull(skills);
        var entries = new List<CloudflareSkillEntry>();
        foreach (var skill in skills)
        {
            ValidateEntry(skill.Name, skill.Type, skill.File);
            entries.Add(new CloudflareSkillEntry
            {
                Name = skill.Name,
                Type = skill.Type,
                Description = skill.Description,
                Url = skill.File.Url,
                Digest = skill.File.Digest,
                Version = skill.Version,
                Resources = skill.Resources is { Count: > 0 } resources ? resources.Select(ToEntry).ToList() : null
            });
        }

        var groups = new List<CloudflarePluginGroup>();
        foreach (var plugin in plugins ?? [])
        {
            if (string.IsNullOrEmpty(plugin.PluginId))
                throw new ArgumentException("A plugin needs an ID.", nameof(plugins));
            groups.Add(new CloudflarePluginGroup(plugin.PluginId, plugin.Generation, plugin.Revision,
                plugin.Skills.Select(s => s.Name).ToArray()));
            foreach (var skill in plugin.Skills)
            {
                ValidateEntry(skill.Name, skill.Type, skill.File);
                entries.Add(new CloudflareSkillEntry
                {
                    Name = skill.Name,
                    Type = skill.Type,
                    Description = skill.Description,
                    Url = skill.File.Url,
                    Digest = skill.File.Digest,
                    PluginId = plugin.PluginId,
                    Generation = plugin.Generation,
                    PluginRevision = plugin.Revision
                });
            }
        }

        return new CloudflareSkillIndex
        {
            Skills = entries.OrderBy(e => e.Name, StringComparer.Ordinal).ToList(),
            PluginGroups = groups.Count == 0 ? null : groups
        };
    }

    /// <summary>The compact UTF-8 JSON a host serves, identical for identical input.</summary>
    public static byte[] Write(CloudflareSkillIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        return JsonSerializer.SerializeToUtf8Bytes(index, CloudflareIndexJsonContext.Default.CloudflareSkillIndex);
    }

    public static byte[] Write(IEnumerable<IndexedSkill> skills, IEnumerable<IndexedPlugin>? plugins = null)
        => Write(Build(skills, plugins));

    private static CloudflareResourceEntry ToEntry(IndexedResource resource)
    {
        if (string.IsNullOrEmpty(resource.Path) || resource.File.IsDefault)
            throw new ArgumentException($"Invalid indexed resource '{resource.Path}'.", nameof(resource));
        return new CloudflareResourceEntry
        {
            Path = resource.Path,
            Digest = resource.File.Digest,
            Url = resource.File.Url,
            UnixMode = resource.UnixMode
        };
    }

    private static void ValidateEntry(string name, string type, ServedFile file)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(type) || file.IsDefault)
            throw new ArgumentException($"Invalid indexed skill '{name}'.");
    }
}
