// -----------------------------------------------------------------------
// <copyright file="PluginSkillSourceTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Text;
using Netclaw.AgentPlugins;
using Xunit;

namespace Netclaw.SkillDistribution.Tests;

public sealed class PluginSkillSourceTests
{
    private const string Alpha =
        "---\nname: alpha\ndescription: First\nmetadata:\n  nested:\n    key: value\n---\nSee guide.md\n";
    private const string Beta = "---\nname: beta\ndescription: Second\n---\nBody\n";

    [Fact]
    public void Two_releases_change_only_the_digest_of_the_skill_whose_files_changed()
    {
        var first = Project(Release("Guide v1"));
        var second = Project(Release("Guide v2"));

        Assert.Equal(first["beta"].Archive, second["beta"].Archive);
        Assert.Equal(first["beta"].ArchiveDigest, second["beta"].ArchiveDigest);
        Assert.NotEqual(first["alpha"].ArchiveDigest, second["alpha"].ArchiveDigest);
        Assert.Equal(first["alpha"].Markdown, second["alpha"].Markdown);
        Assert.Equal(first["alpha"].Archive, Project(Release("Guide v1"))["alpha"].Archive);
    }

    [Fact]
    public void Archive_contains_sibling_guide_nested_references_and_original_metadata()
    {
        var alpha = Project(Release("Guide v1"))["alpha"];

        using var zip = new ZipArchive(new MemoryStream(alpha.Archive), ZipArchiveMode.Read);
        Assert.Equal(["SKILL.md", "guide.md", "references/deep/notes.md"], zip.Entries.Select(e => e.FullName));
        Assert.Equal(Alpha, Read(zip, "SKILL.md"));
        Assert.Equal("Guide v1", Read(zip, "guide.md"));
        Assert.Equal(["guide.md", "references/deep/notes.md"], alpha.Files.Select(f => f.Path).Order());
    }

    [Fact]
    public void Published_name_rewrites_only_the_front_matter_name()
    {
        var package = Release("Guide v1");
        using var source = PluginSkillSource.Open(package, PluginReader.InspectZip(package));
        var skill = PluginReader.InspectZip(package).Skills.Single(s => s.Name == "alpha");

        var renamed = source.Project(skill, "team-alpha");

        Assert.Equal(Alpha.Replace("name: alpha", "name: team-alpha"), renamed.Markdown);
        Assert.Throws<ArgumentException>(() => source.Project(skill, "Not Valid"));
    }

    [Fact]
    public void Projected_archive_is_read_back_by_the_plugin_reader_with_the_same_skill_and_files()
    {
        var alpha = Project(Release("Guide v1"))["alpha"];
        using var zip = new ZipArchive(new MemoryStream(alpha.Archive), ZipArchiveMode.Read);
        var files = new Dictionary<string, byte[]> { [".codex-plugin/plugin.json"] = """{"name":"demo"}"""u8.ToArray() };
        foreach (var entry in zip.Entries)
        {
            using var content = new MemoryStream();
            using (var stream = entry.Open())
                stream.CopyTo(content);
            files["skills/alpha/" + entry.FullName] = content.ToArray();
        }

        var inspection = PluginReader.InspectFiles(files);

        Assert.Equal("alpha", Assert.Single(inspection.Skills).Name);
        Assert.Equal(
            ["guide.md", "references/deep/notes.md"],
            inspection.Files.Where(f => f.Kind == PluginFileKind.Reference).Select(f => f.Path["skills/alpha/".Length..]).Order());
    }

    [Theory]
    [InlineData("CON.md")]
    [InlineData("references/nul.md")]
    [InlineData("guide.md.")]
    [InlineData("references/notes:v2.md")]
    public void Paths_the_plugin_reader_rejects_are_not_projected(string path)
    {
        SkillArchiveFile[] files = [new(path, [1], null)];

        Assert.Throws<InvalidDataException>(() => PluginSkillSource.EnsureReaderAccepts([1], files));
    }

    [Theory]
    [InlineData("references/Guide.md", "references/guide.md")]
    [InlineData("skill.md", "guide.md")]
    [InlineData("references", "references/guide.md")]
    [InlineData("references/guide.md", "references")]
    [InlineData("References/a.md", "references/b.md")]
    public void Collisions_the_plugin_reader_rejects_are_not_projected(string first, string second)
    {
        SkillArchiveFile[] files = [new(first, [1], null), new(second, [2], null)];

        Assert.Throws<InvalidDataException>(() => PluginSkillSource.EnsureReaderAccepts([1], files));
    }

    private static byte[] Release(string guide) =>
        PluginPackage.Create(new Dictionary<string, byte[]>
        {
            [".codex-plugin/plugin.json"] = """{"name":"demo"}"""u8.ToArray(),
            ["skills/alpha/SKILL.md"] = Encoding.UTF8.GetBytes(Alpha),
            ["skills/alpha/guide.md"] = Encoding.UTF8.GetBytes(guide),
            ["skills/alpha/references/deep/notes.md"] = "Nested"u8.ToArray(),
            ["skills/beta/SKILL.md"] = Encoding.UTF8.GetBytes(Beta)
        });

    private static Dictionary<string, ProjectedSkill> Project(byte[] package)
    {
        var inspection = PluginReader.InspectZip(package);
        using var source = PluginSkillSource.Open(package, inspection);
        return inspection.Skills.ToDictionary(s => s.Name, s => source.Project(s, s.Name));
    }

    private static string Read(ZipArchive zip, string path)
    {
        using var reader = new StreamReader(zip.GetEntry(path)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
