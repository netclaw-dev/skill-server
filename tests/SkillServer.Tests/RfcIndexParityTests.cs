// -----------------------------------------------------------------------
// <copyright file="RfcIndexParityTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.SkillDistribution;
using SkillServer.Models;
using Xunit;

namespace SkillServer.Tests;

public sealed class RfcIndexParityTests
{
    private const string Archive = "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Markdown = "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Resource = "sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
    private const string Plugin = "sha256:dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
    private const string PluginRevision = "sha256:eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee";

    [Fact]
    public void Library_writes_the_same_bytes_the_host_serialized_before_extraction()
    {
        var host = new RfcSkillIndex
        {
            Skills =
            [
                new RfcSkillEntry { Name = "alpha", Type = "archive", Description = "Café <guide> & more",
                    Url = "http://h/api/v1/skills/alpha/1.0.0/archive.zip", Digest = Archive, Version = "1.0.0",
                    Resources =
                    [
                        new RfcResourceEntry { Path = "references/a.md", Digest = Resource, Url = "http://h/r/a.md", UnixMode = 0x1A4 },
                        new RfcResourceEntry { Path = "scripts/run.sh", Digest = Resource, Url = "http://h/r/run.sh" }
                    ] },
                new RfcSkillEntry { Name = "beta", Type = "skill-md", Description = "Plain",
                    Url = "http://h/api/v1/skills/beta/2.0.0/SKILL.md", Digest = Markdown, Version = "2.0.0" },
                new RfcSkillEntry { Name = "gamma", Type = "archive", Description = "From plugin",
                    Url = "http://h/plugins/gamma.zip", Digest = Plugin, PluginId = "demo", Generation = 3, PluginRevision = PluginRevision }
            ],
            PluginGroups = [new RfcPluginGroup("demo", 3, PluginRevision, ["gamma"])]
        };

        var library = CloudflareIndex.Write(
            [
                new IndexedSkill("beta", "skill-md", "Plain", "2.0.0",
                    ServedFile.Create("http://h/api/v1/skills/beta/2.0.0/SKILL.md", Markdown.ToUpperInvariant().Replace("SHA256", "sha256"))),
                new IndexedSkill("alpha", "archive", "Café <guide> & more", "1.0.0",
                    ServedFile.Create("http://h/api/v1/skills/alpha/1.0.0/archive.zip", Archive),
                    [
                        new IndexedResource("references/a.md", ServedFile.Create("http://h/r/a.md", Resource), 0x1A4),
                        new IndexedResource("scripts/run.sh", ServedFile.Create("http://h/r/run.sh", Resource))
                    ])
            ],
            [
                new IndexedPlugin("demo", 3, PluginRevision,
                    [new IndexedPluginSkill("gamma", "archive", "From plugin", ServedFile.Create("http://h/plugins/gamma.zip", Plugin))])
            ]);

        Assert.Equal(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(host, SkillServerJsonContext.Default.RfcSkillIndex),
            library);
    }
}
