// -----------------------------------------------------------------------
// <copyright file="SkillArchiveParityTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Netclaw.SkillDistribution.Tests;

public sealed class SkillArchiveParityTests
{
    // Captured from the standalone SkillArchiveBuilder before extraction, using the same fixture.
    private const int StandaloneLength = 576;
    private const string StandaloneSha256 = "4f118c11c02031ee161e6322e48397f216e258d407743bd6dbd768c057cea121";

    [Fact]
    public void Fixture_with_nested_metadata_and_companions_keeps_the_standalone_bytes()
    {
        var markdown = Encoding.UTF8.GetBytes(
            "---\nname: guide-skill\ndescription: Fixture\nmetadata:\n  nested:\n    key: value\n---\n# Body\n");
        var zip = SkillArchive.BuildZip(markdown,
        [
            new("scripts/run.sh", Encoding.UTF8.GetBytes("#!/bin/sh\necho ok\n"), 0x1ED),
            new("references/deep/café.md", Encoding.UTF8.GetBytes("Deep\n"), 0x1A4),
            new("references/notes.md", Encoding.UTF8.GetBytes("# Notes\n"), null)
        ]);

        Assert.Equal(StandaloneLength, zip.Length);
        Assert.Equal(StandaloneSha256, Convert.ToHexStringLower(SHA256.HashData(zip)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("/etc/passwd")]
    [InlineData("../escape.md")]
    [InlineData("references/../../escape.md")]
    [InlineData("references//guide.md")]
    [InlineData("references\\guide.md")]
    [InlineData("C:guide.md")]
    [InlineData("references/guide.md/")]
    [InlineData("skill.md")]
    public void Unsafe_or_colliding_paths_are_rejected(string path)
    {
        var files = new SkillArchiveFile[] { new(path, [1], null) };
        Assert.Throws<ArgumentException>(() => SkillArchive.BuildZip([1], files));
    }

    [Fact]
    public void Duplicate_paths_are_rejected()
    {
        var files = new SkillArchiveFile[] { new("guide.md", [1], null), new("guide.md", [2], null) };
        Assert.Throws<ArgumentException>(() => SkillArchive.BuildZip([1], files));
    }
}
