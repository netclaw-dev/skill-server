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
    public void Two_plugin_releases_change_only_the_edited_member_and_keep_old_urls_pinned()
    {
        var v1 = Release("1.0.0", "Guide v1");
        var v2 = Release("1.1.0", "Guide v2");
        var first = Index(v1, "1.0.0", generation: 1);
        var second = Index(v2, "1.1.0", generation: 2);

        Assert.Equal(first.Index, Index(v1, "1.0.0", generation: 1).Index);

        var oldGroup = Group(first.Index);
        var newGroup = Group(second.Index);
        Assert.Equal("demo", (string?)oldGroup["pluginId"]);
        Assert.Equal("demo", (string?)newGroup["pluginId"]);
        Assert.Equal(1, (long?)oldGroup["generation"]);
        Assert.Equal(2, (long?)newGroup["generation"]);
        Assert.Equal(ArtifactDigest.Compute(v1), (string?)oldGroup["revision"]);
        Assert.Equal(ArtifactDigest.Compute(v2), (string?)newGroup["revision"]);
        Assert.NotEqual((string?)oldGroup["revision"], (string?)newGroup["revision"]);

        var before = Skills(first.Index);
        var after = Skills(second.Index);
        Assert.Equal(["alpha", "beta"], before.Keys);
        Assert.Equal(before.Keys, after.Keys);
        Assert.NotEqual((string?)before["alpha"]["digest"], (string?)after["alpha"]["digest"]);
        Assert.Equal((string?)before["beta"]["digest"], (string?)after["beta"]["digest"]);
        Assert.True(first.Archives["beta"].SequenceEqual(second.Archives["beta"]));
        Assert.Equal(ArtifactDigest.Compute(first.Archives["alpha"]), (string?)before["alpha"]["digest"]);
        Assert.Equal(ArtifactDigest.Compute(second.Archives["alpha"]), (string?)after["alpha"]["digest"]);
        Assert.Equal("https://h/plugins/demo/1.0.0/alpha/archive.zip", (string?)before["alpha"]["url"]);
        Assert.Equal("https://h/plugins/demo/1.1.0/alpha/archive.zip", (string?)after["alpha"]["url"]);
        Assert.Equal(["guide.md"], ChangedEntries(first.Archives["alpha"], second.Archives["alpha"]));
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

    private static (byte[] Index, Dictionary<string, byte[]> Archives) Index(byte[] release, string version, long generation)
    {
        var inspection = PluginReader.InspectZip(release);
        using var source = PluginSkillSource.Open(release, inspection);
        var archives = inspection.Skills.ToDictionary(skill => skill.Name, skill => source.Project(skill, skill.Name).Archive);
        var members = inspection.Skills.Select(skill => new IndexedPluginSkill(skill.Name, CloudflareSkillTypes.Archive, skill.Description,
            ServedFile.FromBytes($"https://h/plugins/demo/{version}/{skill.Name}/archive.zip", archives[skill.Name]))).ToArray();
        var index = CloudflareIndex.Write([], [new IndexedPlugin("demo", generation, ArtifactDigest.Compute(release), members)]);
        return (index, archives);
    }

    private static JsonNode Group(byte[] index) => JsonNode.Parse(index)!["pluginGroups"]!.AsArray().Single()!;

    private static string[] ChangedEntries(byte[] older, byte[] newer)
    {
        using var left = new System.IO.Compression.ZipArchive(new MemoryStream(older));
        using var right = new System.IO.Compression.ZipArchive(new MemoryStream(newer));
        return left.Entries.Where(e =>
        {
            using var a = e.Open();
            using var b = right.GetEntry(e.FullName)!.Open();
            using var x = new MemoryStream();
            using var y = new MemoryStream();
            a.CopyTo(x);
            b.CopyTo(y);
            return !x.ToArray().SequenceEqual(y.ToArray());
        }).Select(e => e.FullName).Order(StringComparer.Ordinal).ToArray();
    }

    private static Dictionary<string, JsonNode> Skills(byte[] index) =>
        JsonNode.Parse(index)!["skills"]!.AsArray().ToDictionary(s => (string)s!["name"]!, s => s!);

    private static byte[] Release(string version, string guide) =>
        PluginPackage.Create(new Dictionary<string, byte[]>
        {
            [".codex-plugin/plugin.json"] = Encoding.UTF8.GetBytes($$"""{"name":"demo","version":"{{version}}"}"""),
            ["skills/alpha/SKILL.md"] = Encoding.UTF8.GetBytes(Alpha),
            ["skills/alpha/guide.md"] = Encoding.UTF8.GetBytes(guide),
            ["skills/alpha/references/deep/notes.md"] = "Nested"u8.ToArray(),
            ["skills/beta/SKILL.md"] = Encoding.UTF8.GetBytes(Beta)
        });
}
