// -----------------------------------------------------------------------
// <copyright file="SubAgentUploadService.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;
using System.Text.RegularExpressions;
using SkillServer.Data;
using SkillServer.Models;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SkillServer.Services;

public sealed partial class SubAgentUploadService
{
    private readonly SubAgentRepository _repository;
    private readonly BlobStorage _blobStorage;
    private readonly UploadScanner _scanner;
    private readonly ILogger<SubAgentUploadService> _logger;
    private readonly IDeserializer _yamlDeserializer;

    public SubAgentUploadService(
        SubAgentRepository repository,
        BlobStorage blobStorage,
        UploadScanner scanner,
        ILogger<SubAgentUploadService> logger)
    {
        _repository = repository;
        _blobStorage = blobStorage;
        _scanner = scanner;
        _logger = logger;
        _yamlDeserializer = new StaticDeserializerBuilder(new SkillServerYamlContext())
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
    }

    public async Task<UploadResult> UploadSubAgentAsync(
        SkillName name,
        SkillVersionString version,
        Stream content,
        CancellationToken ct = default)
    {
        using var reader = new StreamReader(content);
        var agentMdContent = await reader.ReadToEndAsync(ct);

        var parsed = Parse(agentMdContent);
        if (parsed is null)
            return new UploadRejected("Invalid agent.md: missing or invalid YAML frontmatter.");

        var frontmatter = parsed.Value.Frontmatter;
        if (string.IsNullOrWhiteSpace(frontmatter.Name))
            return new UploadRejected("agent.md must have a name in frontmatter.");

        if (!SkillName.TryCreate(frontmatter.Name, out var frontmatterName))
            return new UploadRejected("Invalid sub-agent name. Must be 1-64 lowercase alphanumeric characters and hyphens.");

        if (!frontmatterName.Value.Value.Equals(name.Value, StringComparison.OrdinalIgnoreCase))
            return new UploadRejected($"Frontmatter name '{frontmatter.Name}' does not match upload name '{name.Value}'.");

        if (string.IsNullOrWhiteSpace(frontmatter.Description))
            return new UploadRejected("agent.md must have a description in frontmatter.");

        if (string.IsNullOrWhiteSpace(parsed.Value.Body))
            return new UploadRejected("agent.md must have a non-empty prompt body.");

        if (!TryNormalizeModelRole(frontmatter.ModelRole, out var modelRole))
            return new UploadRejected("Invalid modelRole. Must be 'Compaction' or 'Main'.");

        if (!TryNormalizeVisibility(frontmatter.Visibility, out var visibility))
            return new UploadRejected("Invalid visibility. Must be 'user-facing' or 'internal'.");

        var timeoutSeconds = frontmatter.TimeoutSeconds ?? 60;
        if (timeoutSeconds is < 5 or > 600)
            return new UploadRejected("Invalid timeoutSeconds. Must be between 5 and 600.");

        if (frontmatter.PrefillTimeoutSeconds is < 5 or > 3600)
            return new UploadRejected("Invalid prefillTimeoutSeconds. Must be between 5 and 3600.");

        var subAgent = await _repository.GetSubAgentByNameAsync(name.Value, ct);
        if (subAgent is not null && await _repository.GetVersionAsync(subAgent.Id, version.Value, ct) is not null)
            return new DuplicateVersion($"Version {version.Value} already exists for sub-agent {name.Value}.");

        return await _scanner.ScanAsync(agentMdContent, [], ct) switch
        {
            UploadScanFailure failure => failure,
            ScanPassed scan => await StoreAsync(scan)
        };

        async Task<UploadResult> StoreAsync(ScanPassed scan)
        {
            var subAgentId = subAgent?.Id ?? await _repository.CreateSubAgentAsync(name.Value, ct);
            var contentBytes = Encoding.UTF8.GetBytes(agentMdContent);
            var (digest, sizeBytes) = await _blobStorage.StoreAsync(contentBytes, ct);
            var parsedDigest = Sha256Digest.Create(digest);

            await _repository.CreateVersionAsync(
                subAgentId,
                version.Value,
                frontmatter.Description,
                modelRole,
                timeoutSeconds,
                frontmatter.PrefillTimeoutSeconds,
                visibility,
                frontmatter.EmitStructuredFindings ?? false,
                parsedDigest.Value,
                sizeBytes,
                ct);

            await _repository.UpdateSubAgentTimestampAsync(subAgentId, ct);

            _logger.LogInformation("Uploaded sub-agent {Name} version {Version} ({Digest})", name.Value, version.Value, parsedDigest.Value);

            return new Uploaded(name, version, parsedDigest, scan.Verdict);
        }
    }

    private ParsedSubAgent? Parse(string content)
    {
        var match = FrontmatterRegex().Match(content);
        if (!match.Success)
            return null;

        try
        {
            var frontmatter = _yamlDeserializer.Deserialize<SubAgentFrontmatter>(match.Groups[1].Value);
            if (frontmatter is null)
                return null;

            return new ParsedSubAgent(frontmatter, match.Groups[2].Value.Trim());
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to parse agent.md frontmatter");
            return null;
        }
    }

    private static bool TryNormalizeModelRole(string? value, out string modelRole)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            modelRole = SubAgentModelRoles.Compaction;
            return true;
        }

        if (value.Equals(SubAgentModelRoles.Compaction, StringComparison.OrdinalIgnoreCase))
        {
            modelRole = SubAgentModelRoles.Compaction;
            return true;
        }

        if (value.Equals(SubAgentModelRoles.Main, StringComparison.OrdinalIgnoreCase))
        {
            modelRole = SubAgentModelRoles.Main;
            return true;
        }

        modelRole = "";
        return false;
    }

    private static bool TryNormalizeVisibility(string? value, out string visibility)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            visibility = SubAgentVisibility.UserFacing;
            return true;
        }

        if (value.Equals(SubAgentVisibility.UserFacing, StringComparison.OrdinalIgnoreCase) ||
            value.Equals("UserFacing", StringComparison.OrdinalIgnoreCase))
        {
            visibility = SubAgentVisibility.UserFacing;
            return true;
        }

        if (value.Equals(SubAgentVisibility.Internal, StringComparison.OrdinalIgnoreCase))
        {
            visibility = SubAgentVisibility.Internal;
            return true;
        }

        visibility = "";
        return false;
    }

    [GeneratedRegex(@"^---\s*\r?\n(.*?)\r?\n---\s*(?:\r?\n)?(.*)$", RegexOptions.Singleline)]
    private static partial Regex FrontmatterRegex();
}

internal readonly record struct ParsedSubAgent(SubAgentFrontmatter Frontmatter, string Body);

internal sealed class SubAgentFrontmatter
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? ModelRole { get; set; }
    public int? TimeoutSeconds { get; set; }
    public int? PrefillTimeoutSeconds { get; set; }
    public string? Visibility { get; set; }
    public bool? EmitStructuredFindings { get; set; }
}
