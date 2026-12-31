// -----------------------------------------------------------------------
// <copyright file="PluginReaderTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Netclaw.AgentPlugins.Tests;

public sealed class PluginReaderTests
{
    private const string Codex = ".codex-plugin/plugin.json";
    private const string Portable = """{"$schema":"https://agent-plugins.org/schemas/1.0.0/plugin.schema.json","name":"example"}""";
    private const string Alpha = "skills/alpha/SKILL.md";
    private const string Good = "---\nname: alpha\ndescription: A useful skill\n---\nInstructions";
    private const string Beta = "skills/beta/SKILL.md";

    [Fact]
    public void Folder_and_zip_preserve_content_and_report_the_same_inventory()
    {
        using var temp = new TempFolder();
        var input = new Dictionary<string, string>
        {
            [Codex] = """{"name":"example","version":"preview.one"}""",
            [Alpha] = "---\r\ndescription: \"Use this: first\"\r\nmetadata: {version: '1'}\r\ntags: [one, two]\r\nuser-invocable: false\r\nname: alpha\r\n---\r\nBody",
            ["skills/alpha/guide.md"] = "Keep these bytes.\r\n",
            ["skills/alpha/references/example.md"] = "# Example",
        };
        foreach (var (path, contents) in input)
        {
            var file = Path.Combine(temp.Root.FullName, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, contents);
        }

        var directory = PluginReader.InspectDirectory(temp.Root.FullName);
        var zip = Inspect(input.Reverse().Select(i => (i.Key, i.Value)).ToArray());
        Assert.Equal(directory.Files, zip.Files);
        Assert.Equal(directory.Skills, zip.Skills);
        Assert.Equal("Use this: first", Assert.Single(zip.Skills).Description);
        Assert.Equal(2, zip.Files.Count(f => f.Kind == PluginFileKind.Reference));
        Assert.False(zip.RequiresReview);
        Assert.Empty(zip.Diagnostics);
        Assert.False(Assert.Single(zip.Skills).UserInvocable);
        foreach (var file in zip.Files)
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input[file.Path]))), file.Sha256);
    }

    [Fact]
    public void Packaging_matches_across_sources_and_rejects_changes_since_inspection()
    {
        using var temp = new TempFolder();
        var directory = temp.Root.FullName;
        var files = new Dictionary<string, byte[]>
        {
            ["skills/alpha/references/café.md"] = "# Guide\r\n"u8.ToArray(),
            [Alpha] = Encoding.UTF8.GetBytes(Good),
            ["skills/alpha/scripts/run.md"] = "excluded"u8.ToArray(),
            ["plugin.json"] = Encoding.UTF8.GetBytes(Portable)
        };
        foreach (var (path, bytes) in files)
        {
            var file = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
        }

        var inspection = PluginReader.InspectFiles(files);
        var archive = PluginPackage.Create(files, inspection);
        Assert.Equal(archive, PluginPackage.Create(directory, inspection));
        Assert.Equal(["plugin.json", Alpha, "skills/alpha/references/café.md"],
            PluginReader.InspectZip(archive).Files.Select(f => f.Path));

        files[Alpha][^1] = (byte)'!';
        File.WriteAllBytes(Path.Combine(directory, Alpha), files[Alpha]);
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(files, inspection));
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(directory, inspection));
        files[Alpha] = Encoding.UTF8.GetBytes(Good);
        files["skills/alpha/scripts/run.md"][0] = (byte)'E';
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(files, inspection));
        files["skills/alpha/scripts/run.md"][0] = (byte)'e';
        files.Remove("skills/alpha/references/café.md");
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(files, inspection));
    }

    [Theory]
    [InlineData(".github/workflows")]
    [InlineData("nested/.GIT")]
    [InlineData(".env.local")]
    public void Codex_cannot_package_skills_from_private_roots(string root)
    {
        var files = new Dictionary<string, byte[]>
        {
            [Codex] = Encoding.UTF8.GetBytes($$"""{"name":"demo","skills":"{{root}}"}"""),
            [$"{root}/alpha/SKILL.md"] = Encoding.UTF8.GetBytes(Good)
        };
        Assert.Single(PluginReader.InspectFiles(files).Skills);
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(files));
    }

    [Fact]
    public void Excluded_snapshot_files_still_count_toward_source_limits()
    {
        var files = new Dictionary<string, byte[]>
        {
            ["plugin.json"] = Encoding.UTF8.GetBytes(Portable),
            [Alpha] = Encoding.UTF8.GetBytes(Good),
            ["ignored.bin"] = new byte[4 * 1024 * 1024 + 1]
        };
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(files));
    }

    [Fact]
    public void Packaging_requires_a_skill_and_rejects_invalid_siblings()
    {
        var files = new Dictionary<string, byte[]> { ["plugin.json"] = Encoding.UTF8.GetBytes(Portable) };
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(files));
        files[Alpha] = Encoding.UTF8.GetBytes(Good);
        files[Beta] = "invalid"u8.ToArray();
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(files));
    }

    [Fact]
    public void Extra_metadata_is_inert_and_non_Markdown_files_are_excluded()
    {
        var plugin = Inspect((Codex, """{"name":"demo"}"""),
            (Alpha, "---\nname: alias\ndescription: >-\n  Two\n  lines.\nallowed-tools: Bash\nuser-invocable: false\n---\nBody"),
            ("skills/alpha/scripts/tool.sh", "ignored"), ("skills/alpha/Hooks/rule.md", "ignored"), ("hooks.json", "{}"));
        var skill = Assert.Single(plugin.Skills);
        Assert.Equal("alias", skill.Name);
        Assert.Equal("Two lines.", skill.Description);
        Assert.Equal(3, plugin.Files.Count(f => f.Kind == PluginFileKind.Excluded));
        Assert.True(plugin.RequiresReview);
        Assert.False(skill.UserInvocable);
        var reviews = plugin.Diagnostics.Where(d => d.Path == Alpha).ToArray();
        Assert.Equal(2, reviews.Length);
        Assert.All(reviews, d => Assert.Equal(PluginDiagnosticKind.Review, d.Kind));
        Assert.Contains(reviews, d => d.Category == PluginDiagnosticCategory.Compatibility);
        Assert.Contains(reviews, d => d.Category == PluginDiagnosticCategory.Permission);
    }

    [Theory]
    [InlineData("user-invocable: true", true)]
    [InlineData("user-invocable: false", false)]
    [InlineData("metadata: {user-invocable: false}", null)]
    public void Visibility_is_reported_as_metadata_without_triggering_review(string fields, bool? expected)
    {
        var plugin = WithSettings(fields);
        Assert.Equal(expected, Assert.Single(plugin.Skills).UserInvocable);
        Assert.False(plugin.RequiresReview);
    }

    [Theory]
    [InlineData("invocable: false", PluginDiagnosticCategory.Compatibility)]
    [InlineData("user-invocable: secret", PluginDiagnosticCategory.Compatibility)]
    [InlineData("user-invocable: 'false'", PluginDiagnosticCategory.Compatibility)]
    [InlineData("user-invocable: null", PluginDiagnosticCategory.Compatibility)]
    [InlineData("allowed-tools: [secret]", PluginDiagnosticCategory.Permission)]
    [InlineData("hooks: {PreToolUse: secret}", PluginDiagnosticCategory.Behavior)]
    [InlineData("metadata: {subagent: secret}", PluginDiagnosticCategory.Behavior)]
    [InlineData("disable-model-invocation: true", PluginDiagnosticCategory.Behavior)]
    public void Review_identifies_the_setting_without_echoing_its_value(string fields, PluginDiagnosticCategory category)
    {
        var plugin = WithSettings(fields);
        Assert.Null(Assert.Single(plugin.Skills).UserInvocable);
        Assert.True(plugin.RequiresReview);
        var diagnostic = Assert.Single(plugin.Diagnostics);
        Assert.Equal(PluginDiagnosticKind.Review, diagnostic.Kind);
        Assert.Equal(category, diagnostic.Category);
        Assert.DoesNotContain("secret", diagnostic.Message);
    }

    [Fact]
    public void A_permission_cannot_be_hidden_by_another_setting()
    {
        var plugin = WithSettings("model: secret\nuser-invocable: false\nallowed-tools: secret");
        Assert.True(plugin.RequiresReview);
        Assert.Contains(plugin.Diagnostics, d => d.Category == PluginDiagnosticCategory.Permission);
        Assert.Contains(plugin.Diagnostics, d => d.Category == PluginDiagnosticCategory.Behavior);
    }

    private static PluginInspection WithSettings(string fields)
    {
        return Inspect((Codex, """{"name":"demo"}"""), (Alpha, Good.Replace("name: alpha", $"name: alpha\n{fields}")));
    }

    [Theory]
    [InlineData("name: another\ndescription: Wrong name")]
    [InlineData("name: beta\nname: alpha\ndescription: Duplicate")]
    [InlineData("name: beta\ndescription: [not, scalar]")]
    [InlineData("name: beta\ndescription: null")]
    [InlineData("name: beta\ndescription: Null")]
    [InlineData("name: beta\ndescription: NULL")]
    [InlineData("name: beta\ndescription: ~")]
    [InlineData("name: beta\ndescription: OK\nmetadata: &a [*a]")]
    [InlineData("name: beta\ndescription: OK\nmetadata: !custom foo")]
    [InlineData("name: beta\ndescription: OK\nmetadata: [[[[[[[[[[[[[[]]]]]]]]]]]]]]")]
    [InlineData("description: Missing name")]
    [InlineData("[")]
    public void Invalid_member_does_not_hide_valid_sibling_or_leak_companions(string yaml)
    {
        var plugin = Inspect(("plugin.json", Portable), (Alpha, Good),
            (Beta, $"---\n{yaml}\n---\nBody"), ("skills/beta/notes.md", "notes"));
        Assert.Equal("alpha", Assert.Single(plugin.Skills).Name);
        Assert.True(plugin.RequiresReview);
        Assert.Contains(plugin.Diagnostics, d => d.Kind == PluginDiagnosticKind.InvalidSkill && d.Path == Beta);
        Assert.All(plugin.Files.Where(f => f.Path.StartsWith("skills/beta/", StringComparison.Ordinal)),
            f => Assert.Equal(PluginFileKind.Excluded, f.Kind));
    }

    [Theory]
    [InlineData("'null'", "null")]
    [InlineData("\"~\"", "~")]
    public void Quoted_descriptions_keep_their_literal_text(string yaml, string expected)
    {
        var package = Inspect(("plugin.json", Portable), (Alpha, Good.Replace("A useful skill", yaml)));
        Assert.Equal(expected, Assert.Single(package.Skills).Description);
    }

    [Theory]
    [InlineData(16384, true)]
    [InlineData(16385, false)]
    public void Front_matter_limit_counts_only_text_between_delimiters(int length, bool valid)
    {
        var header = "name: alpha\ndescription: A useful skill\n#".PadRight(length - 1, 'x') + "\n";
        var package = Inspect(("plugin.json", Portable), (Alpha, $"---\n{header}---\nBody"));
        Assert.Equal(valid, package.Skills.Count == 1);
    }

    [Theory]
    [InlineData("plugin.json", Portable)]
    [InlineData(Codex, "{\"name\":\"demo\"}")]
    public void Duplicate_declared_names_are_ambiguous_even_when_folders_differ(string path, string manifest) =>
        Assert.Throws<InvalidDataException>(() => Inspect((path, manifest), (Alpha, Good), (Beta, Good)));

    [Theory]
    [InlineData("../outside")]
    [InlineData("/outside")]
    [InlineData("skills\\outside")]
    [InlineData("C:/absolute")]
    [InlineData("skills/alpha/nul.txt")]
    [InlineData("skills/alpha/file:stream")]
    [InlineData("skills/alpha./reference.md")]
    [InlineData("Skills/beta/SKILL.md")]
    [InlineData("skills/alpha/skill.md")]
    [InlineData("skills/alpha/SKILL.md/extra")]
    [InlineData("skills/alpha")]
    public void Unsafe_or_ambiguous_entries_reject_the_whole_package(string path)
    {
        Assert.Throws<InvalidDataException>(() => Inspect(("plugin.json", Portable), (Alpha, Good), (path, "text")));
        var files = new Dictionary<string, byte[]>
        {
            ["plugin.json"] = Encoding.UTF8.GetBytes(Portable),
            [Alpha] = Encoding.UTF8.GetBytes(Good),
            [path] = "text"u8.ToArray()
        };
        Assert.Throws<InvalidDataException>(() => PluginReader.InspectFiles(files));
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(files));
    }

    [Theory]
    [InlineData("Beta")]
    [InlineData("beta")]
    public void Nested_skills_are_ambiguous_regardless_of_sort_order(string child) =>
        Assert.Throws<InvalidDataException>(() => Inspect((Codex, """{"name":"demo","skills":"skills/alpha"}"""),
            (Alpha, Good), ($"skills/alpha/{child}/SKILL.md", Good.Replace("alpha", "beta"))));

    [Fact]
    public void Manifest_size_is_bounded_before_parsing() =>
        Assert.Throws<InvalidDataException>(() => Inspect(("plugin.json", Portable + new string(' ', 256 * 1024)), (Alpha, Good)));

    [Fact]
    public void A_large_resource_cannot_hide_behind_compression() =>
        Assert.Throws<InvalidDataException>(() => Inspect(("plugin.json", Portable), (Alpha, Good),
            ("skills/alpha/large.md", new string('x', 4 * 1024 * 1024 + 1))));

    private static PluginInspection Inspect(params (string Path, string Text)[] files)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, text) in files)
            {
                using var file = zip.CreateEntry(path).Open();
                file.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return PluginReader.InspectZip(output.ToArray());
    }

    private sealed class TempFolder : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory();
        public void Dispose() => Root.Delete(recursive: true);
    }
}
