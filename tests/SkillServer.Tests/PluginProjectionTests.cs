// -----------------------------------------------------------------------
// <copyright file="PluginProjectionTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Netclaw.AgentPlugins;
using SkillGuard;
using SkillServer.Services;
using Xunit;

namespace SkillServer.Tests;

public sealed class PluginProjectionTests
{
    private const string Reference = "references/deep/café.md";
    private const string Guide = "# Guide\r\nname: review\r\n";
    private const string Review = "---\nname: review\ndescription: Review\n---\nBody";
    private const string Other = "---\nname: other\ndescription: Other skill\n---\nBody";

    [Fact]
    public async Task Scans_only_the_exact_distributed_markdown_and_references_of_each_member()
    {
        var ct = TestContext.Current.CancellationToken;
        const string prefix = "\uFEFF---\r\ndescription: |-\r\n  name: review\r\nmetadata: {name: review, tags: [🦊]}\r\n'name': ";
        const string suffix = " # review\r\n---\r\nname: review\r\nSee [guide](references/deep/café.md).\r\n";
        const string source = prefix + "\"re\\x76iew\"" + suffix;
        const string expected = prefix + "\"internal-review\"" + suffix;
        var package = Package(source);
        var original = package.ToArray();
        var aliases = new Dictionary<string, string> { ["review"] = "internal-review" };
        var stub = new StubScanner();
        using var scanner = Scanner("Normal", stub);
        var projection = new PluginProjection(scanner);
        var members = await projection.BuildAsync(package, aliases, ct);

        Assert.Equal(original, package);
        Assert.Equal(["review", "other"], members.Select(m => m.OriginalName));
        Assert.Equal(["internal-review", "other"], members.Select(m => m.Name));
        Assert.Equal("name: review", members[0].Description);
        Assert.Equal([expected, Other], stub.Calls.Select(call => call.Markdown));
        var resource = Assert.Single(stub.Calls[0].Resources);
        Assert.Equal(Reference, resource.Path);
        Assert.Equal(Encoding.UTF8.GetBytes(Guide), resource.Content.ToArray());
        Assert.Empty(stub.Calls[1].Resources);
        AssertArchive(members[0], expected, Guide);
        AssertArchive(members[1], Other);

        var unchanged = await projection.BuildAsync(package, new Dictionary<string, string>(), ct);
        Assert.Equal("review", unchanged[0].Name);
        AssertArchive(unchanged[0], source, Guide);
        Assert.NotEqual(unchanged[0].Digest, members[0].Digest);
        var changed = await projection.BuildAsync(Package(source, "Updated guide"), aliases, ct);
        Assert.NotEqual(members[0].Digest, changed[0].Digest);
        AssertArchive(changed[0], expected, "Updated guide");
        Assert.Equal(members[1].Archive, changed[1].Archive);
    }

    [Theory]
    [InlineData("name: review", "null", "name: 'null'")]
    [InlineData("name: 'review'", "new-name", "name: 'new-name'")]
    [InlineData("name: >- # review\n  review", "new-name", "name: >- # review\n  new-name")]
    [InlineData("name: |-\n  review", "new-name", "name: |-\n  new-name")]
    public async Task Alias_preserves_yaml_structure(string field, string alias, string expected)
    {
        using var scanner = Scanner("Off", new StubScanner());
        var members = await new PluginProjection(scanner).BuildAsync(Package(Markdown(field)),
            new Dictionary<string, string> { ["review"] = alias }, TestContext.Current.CancellationToken);
        Assert.Equal(alias, members[0].Name);
        AssertArchive(members[0], Markdown(expected), Guide);

        static string Markdown(string name) => $"---\n{name}\ndescription: Review\n---\nBody";
    }

    [Theory]
    [InlineData("Off")]
    [InlineData("Normal")]
    [InlineData("Strict")]
    public async Task Retains_each_verdict_and_block_reason_even_after_a_failed_scan(string mode)
    {
        var files = new Dictionary<string, byte[]> { [".codex-plugin/plugin.json"] = """{"name":"demo"}"""u8.ToArray() };
        string[] names = ["malicious", "suspicious", "unavailable", "too-large", "benign"];
        foreach (var name in names)
            files[$"skills/{name}/SKILL.md"] = Encoding.UTF8.GetBytes($"---\nname: {name}\ndescription: Test\n---\n{name}");

        var stub = new StubScanner(text => text.Split('\n')[^1] switch
        {
            "malicious" => SkillVerdict.Malicious,
            "suspicious" => SkillVerdict.Suspicious,
            "unavailable" => throw new InvalidOperationException("offline"),
            "too-large" => throw new SkillInputTooLargeException(),
            "benign" => SkillVerdict.Benign,
            _ => throw new InvalidDataException()
        });
        using var scanner = Scanner(mode, stub);
        var members = await new PluginProjection(scanner).BuildAsync(PluginPackage.Create(files),
            new Dictionary<string, string>(), TestContext.Current.CancellationToken);

        Assert.Equal(mode == "Off" ? 0 : names.Length, stub.Calls.Count);
        Assert.Equal(names.Order(), members.Select(m => m.Name).Order());
        foreach (var member in members)
        {
            Assert.Equal(mode == "Off" ? null : member.Name.Replace('-', '_'), member.Verdict);
            if (mode == "Off" || member.Name == "benign" || mode == "Normal" && member.Name == "suspicious")
                Assert.Null(member.BlockReason);
            else
                Assert.Contains(member.Name, member.BlockReason);
        }
    }

    [Theory]
    [InlineData("other", "other")]
    [InlineData("shared", "shared")]
    [InlineData("../bad", "other")]
    [InlineData("bad--name", "other")]
    [InlineData("bad\n", "other")]
    [InlineData("Mixed-Case", "other")]
    public async Task Rejects_invalid_or_colliding_names_before_scanning(string alias, string other)
    {
        var stub = new StubScanner();
        using var scanner = Scanner("Normal", stub);
        var aliases = new Dictionary<string, string> { ["review"] = alias, ["other"] = other };
        await Assert.ThrowsAsync<InvalidDataException>(() => new PluginProjection(scanner).BuildAsync(
            Package(Review), aliases, TestContext.Current.CancellationToken));
        Assert.Empty(stub.Calls);
    }

    [Fact]
    public async Task Preserves_root_companions_and_rejects_an_alias_that_exceeds_the_reader_limit()
    {
        var ct = TestContext.Current.CancellationToken;
        using var scanner = Scanner("Off", new StubScanner());
        var projection = new PluginProjection(scanner);
        var aliases = new Dictionary<string, string> { ["review"] = "internal-review" };
        var projected = await projection.BuildAsync(Package(Review, path: "guide.md"), aliases, ct);
        var skill = Assert.Single(projected, s => s.Name == "internal-review");
        using var zip = new ZipArchive(new MemoryStream(skill.Archive), ZipArchiveMode.Read);
        using var file = new StreamReader(zip.GetEntry("guide.md")!.Open());
        Assert.Equal(Guide, await file.ReadToEndAsync(ct));
        var header = "name: review\ndescription: Review\n#".PadRight(16383, 'x') + "\n";
        var full = Package($"---\n{header}---\nBody");
        await Assert.ThrowsAsync<InvalidDataException>(() => projection.BuildAsync(full, aliases, ct));
    }

    private static byte[] Package(string markdown, string guide = Guide, string path = Reference) =>
        PluginPackage.Create(new Dictionary<string, byte[]>
        {
            [".codex-plugin/plugin.json"] = """{"name":"demo"}"""u8.ToArray(),
            ["skills/folder/SKILL.md"] = Encoding.UTF8.GetBytes(markdown),
            [$"skills/folder/{path}"] = Encoding.UTF8.GetBytes(guide),
            ["skills/folder2/SKILL.md"] = Encoding.UTF8.GetBytes(Other)
        });

    private static void AssertArchive(ProjectedMember member, string markdown, string? guide = null)
    {
        Assert.Equal($"sha256:{Convert.ToHexStringLower(SHA256.HashData(member.Archive))}", member.Digest);
        using var zip = new ZipArchive(new MemoryStream(member.Archive), ZipArchiveMode.Read);
        Assert.Equal(guide is null ? 1 : 2, zip.Entries.Count);
        Check("SKILL.md", markdown);
        if (guide is not null)
            Check(Reference, guide);

        void Check(string path, string expected)
        {
            using var stream = zip.GetEntry(path)!.Open();
            using var content = new MemoryStream();
            stream.CopyTo(content);
            Assert.Equal(Encoding.UTF8.GetBytes(expected), content.ToArray());
        }
    }

    private static UploadScanner Scanner(string mode, ISkillScanner stub)
    {
        using var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationManager { ["SkillServer:SkillGuard:Mode"] = mode })
            .AddSingleton<ILogger<UploadScanner>>(NullLogger<UploadScanner>.Instance)
            .AddSingleton(stub)
            .BuildServiceProvider();
        return UploadScanner.Create(services);
    }

    private sealed class StubScanner(Func<string, SkillVerdict>? verdict = null) : ISkillScanner
    {
        public List<(string Markdown, IReadOnlyList<SkillResource> Resources)> Calls { get; } = [];

        public SkillVerdict Scan(string markdown, IReadOnlyList<SkillResource>? resources = null)
        {
            Calls.Add((markdown, resources ?? []));
            return verdict?.Invoke(markdown) ?? SkillVerdict.Benign;
        }
    }
}
