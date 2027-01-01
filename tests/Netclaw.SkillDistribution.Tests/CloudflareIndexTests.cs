// -----------------------------------------------------------------------
// <copyright file="CloudflareIndexTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;
using System.Text.Json.Nodes;
using Netclaw.AgentPlugins;
using Xunit;

namespace Netclaw.SkillDistribution.Tests;

public sealed class CloudflareIndexTests
{
    private const string Alpha =
        "---\nname: alpha\ndescription: First\nmetadata:\n  nested:\n    key: value\n---\nSee guide.md\n";
    private const string Beta = "---\nname: beta\ndescription: Second\n---\nBody\n";

    [Fact]
    public void Two_releases_keep_unchanged_skills_identical_and_change_only_the_edited_digest()
    {
        var first = Write(Release("Guide v1"));
        var second = Write(Release("Guide v2"));

        Assert.Equal(first, Write(Release("Guide v1")));
        var before = Skills(first);
        var after = Skills(second);
        Assert.Equal(["alpha", "beta"], before.Keys);
        Assert.Equal(before["beta"].ToJsonString(), after["beta"].ToJsonString());
        Assert.NotEqual((string?)before["alpha"]["digest"], (string?)after["alpha"]["digest"]);
        Assert.Equal((string?)before["alpha"]["url"], (string?)after["alpha"]["url"]);
    }

    [Fact]
    public void Digest_is_of_the_served_bytes()
    {
        var bytes = "served"u8.ToArray();
        var file = ServedFile.FromBytes("https://h/a.zip", bytes);

        Assert.Equal(ArtifactDigest.Compute(bytes), file.Digest);
        Assert.Equal("sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)), file.Digest);
    }

    [Fact]
    public void Omits_optional_members_and_sorts_entries_by_ordinal_name()
    {
        var file = ServedFile.FromBytes("https://h/x", [1]);
        var json = JsonNode.Parse(CloudflareIndex.Write(
            [new IndexedSkill("b", "skill-md", "B", "1", file), new IndexedSkill("B", "skill-md", "Upper", null, file)]))!;

        Assert.Equal("https://schemas.agentskills.io/discovery/0.2.0/schema.json", (string?)json["$schema"]);
        Assert.Equal(["B", "b"], json["skills"]!.AsArray().Select(s => (string?)s!["name"]));
        Assert.Null(json["pluginGroups"]);
        Assert.Null(json["skills"]![0]!["version"]);
        Assert.Null(json["skills"]![1]!["resources"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sha256:abc")]
    [InlineData("md5:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("sha256:zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    public void Malformed_digests_are_rejected(string digest)
        => Assert.Throws<ArgumentException>(() => ServedFile.Create("https://h/x", digest));

    [Fact]
    public void An_empty_resource_path_is_rejected()
    {
        var file = ServedFile.FromBytes("https://h/x", [1]);
        Assert.Throws<ArgumentException>(() => CloudflareIndex.Build(
            [new IndexedSkill("a", "archive", "A", "1", file, [new IndexedResource("", file)])]));
    }

    [Fact]
    public void Previously_persisted_resource_paths_urls_and_modes_are_written_as_stored()
    {
        var longPath = "references/" + new string('a', 600) + ".md";
        var spaced = ServedFile.Create("https://h/skills/a/1/references/my file.md", ArtifactDigest.Compute([1]));
        var json = JsonNode.Parse(CloudflareIndex.Write(
        [
            new IndexedSkill("a", "archive", "A", "1", spaced,
            [
                new IndexedResource("references/my file.md", spaced, 0xFFF),
                new IndexedResource("references/Guide.md", spaced),
                new IndexedResource("references/guide.md", spaced),
                new IndexedResource("references/tab\tname.md", spaced),
                new IndexedResource(longPath, spaced)
            ])
        ]))!;

        var resources = json["skills"]![0]!["resources"]!.AsArray();
        Assert.Equal(
            ["references/my file.md", "references/Guide.md", "references/guide.md", "references/tab\tname.md", longPath],
            resources.Select(r => (string?)r!["path"]));
        Assert.Equal(0xFFF, (int?)resources[0]!["unixMode"]);
        Assert.Equal("https://h/skills/a/1/references/my file.md", (string?)resources[0]!["url"]);
    }

    [Fact]
    public void A_default_file_cannot_be_indexed()
        => Assert.Throws<ArgumentException>(() => CloudflareIndex.Build([new IndexedSkill("a", "archive", "A", "1", default)]));

    private static byte[] Write(byte[] release)
    {
        var inspection = PluginReader.InspectZip(release);
        using var source = PluginSkillSource.Open(release, inspection);
        return CloudflareIndex.Write(inspection.Skills.Select(skill =>
        {
            var projected = source.Project(skill, skill.Name);
            return new IndexedSkill(skill.Name, CloudflareSkillTypes.Archive, skill.Description, "1.0.0",
                ServedFile.FromBytes($"https://h/{skill.Name}/archive.zip", projected.Archive));
        }));
    }

    private static Dictionary<string, JsonNode> Skills(byte[] index) =>
        JsonNode.Parse(index)!["skills"]!.AsArray().ToDictionary(s => (string)s!["name"]!, s => s!);

    private static byte[] Release(string guide) =>
        PluginPackage.Create(new Dictionary<string, byte[]>
        {
            [".codex-plugin/plugin.json"] = """{"name":"demo"}"""u8.ToArray(),
            ["skills/alpha/SKILL.md"] = Encoding.UTF8.GetBytes(Alpha),
            ["skills/alpha/guide.md"] = Encoding.UTF8.GetBytes(guide),
            ["skills/alpha/references/deep/notes.md"] = "Nested"u8.ToArray(),
            ["skills/beta/SKILL.md"] = Encoding.UTF8.GetBytes(Beta)
        });
}
