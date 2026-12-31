// -----------------------------------------------------------------------
// <copyright file="PluginManifestTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Text;
using Xunit;

namespace Netclaw.AgentPlugins.Tests;

public sealed class PluginManifestTests
{
    private const string Codex = ".codex-plugin/plugin.json";
    private const string Schema10 = "https://agent-plugins.org/schemas/1.0.0/plugin.schema.json";
    private const string Schema11 = "https://agent-plugins.org/schemas/1.1.0/plugin.schema.json";

    [Fact]
    public void Skills_alone_do_not_make_a_plugin()
    {
        Assert.Throws<InvalidDataException>(() => Inspect());
    }

    [Fact]
    public void Portable_manifest_wins_without_merging_Codex_skill_directories()
    {
        var plugin = Inspect(
            Entry(Codex, """{"name":"other","skills":"./extra/"}"""),
            Entry("plugin.json", $$"""
                {"$schema":"{{Schema10}}","name":"acme.tools","version":"release-2026-09"}
                """),
            Skill("extra", "beta"));

        Assert.Equal(PluginFormat.Portable, plugin.Format);
        Assert.Equal("acme.tools", plugin.Name);
        Assert.Equal("release-2026-09", plugin.Version);
        Assert.Equal("alpha", Assert.Single(plugin.Skills).Name);
    }

    [Fact]
    public void Portable_1_1_recognizes_metadata_and_ignores_extension_contents()
    {
        var plugin = Inspect(Entry("plugin.json", $$"""
            {
              "$schema": "{{Schema11}}", "name": "a", "displayName": "A",
              "author": { "name": "Team", "email": "team", "url": "home" },
              "privacyPolicyUrl": "privacy", "termsOfServiceUrl": "terms",
              "keywords": ["tools"], "extensions": { "org.example": { "setting": 42 } }
            }
            """));

        Assert.Null(plugin.Version);
        Assert.Empty(plugin.Diagnostics);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("""{"name":"acme"}""")]
    [InlineData("""{"$schema":"https://agent-plugins.org/schemas/2.0.0/plugin.schema.json","name":"acme"}""")]
    public void Invalid_portable_manifest_never_falls_back_to_Codex(string manifest)
    {
        Assert.Throws<InvalidDataException>(() =>
            Inspect(Entry("plugin.json", manifest), Entry(Codex, """{"name":"valid"}""")));
    }

    [Theory]
    [InlineData(""" "name":"bad..name" """)]
    [InlineData(""" "name":"-bad" """)]
    [InlineData(""" "name":"Bad_Name" """)]
    [InlineData(""" "name":"acme","version":null """)]
    [InlineData(""" "name":"acme","displayName":42 """)]
    [InlineData(""" "name":"acme","description":"\ud800" """)]
    [InlineData(""" "name":"acme","author":{"team":"acme"} """)]
    [InlineData(""" "name":"acme","keywords":["ok",42] """)]
    [InlineData(""" "name":"acme","extensions":[] """)]
    [InlineData(""" "name":"acme","extensions":{"org.example":42} """)]
    public void Invalid_portable_metadata_rejects_the_package(string fields)
    {
        var manifest = $$"""{"$schema":"{{Schema11}}",{{fields}} }""";
        Assert.Throws<InvalidDataException>(() =>
            Inspect(Entry("plugin.json", manifest), Entry(Codex, """{"name":"valid"}""")));
    }

    [Fact]
    public void Portable_skills_cannot_be_redirected_by_a_Codex_field()
    {
        var plugin = Inspect(Entry("plugin.json", $$"""
            {"$schema":"{{Schema10}}","name":"acme","skills":"extra","extensions":[]}
            """), Skill("extra", "beta"));

        Assert.Equal("alpha", Assert.Single(plugin.Skills).Name);
        Assert.Contains(plugin.Diagnostics, d => d.Message.Contains("unknown", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plugin.Diagnostics, d => d.Message.Contains("extensions", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("./extra/")]
    [InlineData("extra")]
    public void Codex_adds_the_declared_directory_to_default_skills(string path)
    {
        var plugin = Inspect(Entry(Codex, $$"""
            {"name":"acme-tools","version":"release label","skills":"{{path}}","interface":{} }
            """), Skill("extra", "beta"));

        Assert.Equal(PluginFormat.Codex, plugin.Format);
        Assert.Equal("release label", plugin.Version);
        Assert.Equal(["alpha", "beta"], plugin.Skills.Select(s => s.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(plugin.Diagnostics);
    }

    [Theory]
    [InlineData("""{"name":"acme"}""")]
    [InlineData("""{"name":"acme","skills":"./skills/"}""")]
    public void Codex_discovers_default_skills_once(string manifest)
    {
        var plugin = Inspect(Entry(Codex, manifest));
        Assert.Null(plugin.Version);
        Assert.Equal("alpha", Assert.Single(plugin.Skills).Name);
    }

    [Theory]
    [InlineData("""{"name":"acme.tools"}""")]
    [InlineData("""{"name":"bad--name"}""")]
    [InlineData("""{"name":"acme","version":42}""")]
    [InlineData("""{"name":"acme","skills":["skills"]}""")]
    [InlineData("""{"name":"acme","skills":"./"}""")]
    [InlineData("""{"name":"acme","skills":"../extra"}""")]
    [InlineData("""{"name":"acme","skills":"/extra"}""")]
    [InlineData("""{"name":"acme","skills":"./extra//"}""")]
    [InlineData("""{"name":"acme","skills":"./[ab]"}""")]
    [InlineData("""{"name":"acme","skills":"./**/"}""")]
    [InlineData("""{"name":"acme","\u006eame":"other"}""")]
    [InlineData("""{"name":"acme","other":{"x":1,"x":2}}""")]
    public void Invalid_Codex_manifest_rejects_the_package(string manifest)
    {
        Assert.Throws<InvalidDataException>(() => Inspect(Entry(Codex, manifest)));
    }

    [Fact]
    public void Ignored_fields_still_require_valid_UTF8_and_bounded_JSON_depth()
    {
        byte[] invalid = [.. "{\"name\":\"acme\",\"x\":\""u8, 0xff, .. "\"}"u8];
        var deep = "{\"name\":\"acme\",\"x\":" + new string('[', 32) + new string(']', 32) + "}";

        Assert.Throws<InvalidDataException>(() => Inspect((Codex, invalid)));
        Assert.Throws<InvalidDataException>(() => Inspect(Entry(Codex, deep)));
    }

    [Fact]
    public void Codex_reports_unsupported_components_without_echoing_untrusted_keys_or_values()
    {
        var fields = string.Join(",", Enumerable.Range(0, 100).Select(i => $"\"secret{i}\":true"));
        var plugin = Inspect(Entry(Codex, $$"""{"name":"acme","hooks":"secret","mcpServers":{},{{fields}} }"""));

        Assert.True(plugin.RequiresReview);
        Assert.Contains(plugin.Diagnostics, d => d.Message.Contains("hooks", StringComparison.Ordinal));
        Assert.Contains(plugin.Diagnostics, d => d.Message.Contains("mcpServers", StringComparison.Ordinal));
        Assert.Contains(plugin.Diagnostics, d => d.Message.Contains("unknown", StringComparison.OrdinalIgnoreCase));
        var messages = string.Join('\n', plugin.Diagnostics.Select(d => d.Message));
        Assert.DoesNotContain("secret", messages);
        Assert.True(messages.Length < 512);
    }

    private static (string, byte[]) Entry(string path, string content) => (path, Encoding.UTF8.GetBytes(content));

    private static (string, byte[]) Skill(string root, string name) =>
        Entry($"{root}/{name}/SKILL.md", $"---\nname: {name}\ndescription: A fixture skill.\n---\n\n# Fixture\n");

    private static PluginInspection Inspect(params (string Path, byte[] Content)[] entries)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in entries.Append(Skill("skills", "alpha")))
            {
                using var stream = zip.CreateEntry(path).Open();
                stream.Write(content);
            }
        }
        return PluginReader.InspectZip(output.ToArray());
    }
}
