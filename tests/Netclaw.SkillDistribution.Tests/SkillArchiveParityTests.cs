// -----------------------------------------------------------------------
// <copyright file="SkillArchiveParityTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Netclaw.SkillDistribution.Tests;

public sealed class SkillArchiveParityTests
{
    // Captured on Linux from the standalone SkillArchiveBuilder before extraction. .NET records the host
    // platform in each ZIP header, so the literal only holds where that platform matches.
    private const int UnixLength = 576;
    private const string UnixSha256 = "4f118c11c02031ee161e6322e48397f216e258d407743bd6dbd768c057cea121";

    private static readonly byte[] Markdown = Encoding.UTF8.GetBytes(
        "---\nname: guide-skill\ndescription: Fixture\nmetadata:\n  nested:\n    key: value\n---\n# Body\n");

    [Fact]
    public void Fixture_with_nested_metadata_and_companions_matches_the_previous_writer_on_this_platform()
    {
        SkillArchiveFile[] files =
        [
            new("scripts/run.sh", Encoding.UTF8.GetBytes("#!/bin/sh\necho ok\n"), 0x1ED),
            new("references/deep/café.md", Encoding.UTF8.GetBytes("Deep\n"), 0x1A4),
            new("references/notes.md", Encoding.UTF8.GetBytes("# Notes\n"), null)
        ];

        var zip = SkillArchive.BuildZip(Markdown, files);

        Assert.Equal(PreviousWriter(Markdown, files), zip);
        if (OperatingSystem.IsWindows())
            return;
        Assert.Equal(UnixLength, zip.Length);
        Assert.Equal(UnixSha256, Convert.ToHexStringLower(SHA256.HashData(zip)));
    }

    [Fact]
    public void Paths_that_differ_only_by_case_coexist_as_before()
    {
        SkillArchiveFile[] files =
        [
            new("references/guide.md", [1], null),
            new("references/Guide.md", [2], 0x1ED)
        ];

        var zip = SkillArchive.BuildZip(Markdown, files);

        Assert.Equal(PreviousWriter(Markdown, files), zip);
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        Assert.Equal(["SKILL.md", "references/Guide.md", "references/guide.md"], archive.Entries.Select(e => e.FullName));
    }

    [Theory]
    [InlineData("references/CON.md")]
    [InlineData("references/guide.md ")]
    [InlineData("references/notes v2.md")]
    [InlineData("scripts/deep/run.sh")]
    public void Persisted_paths_the_host_already_accepted_still_build(string path)
    {
        SkillArchiveFile[] files = [new(path, [1], null)];

        Assert.Equal(PreviousWriter(Markdown, files), SkillArchive.BuildZip(Markdown, files));
    }

    // The writer Skill Server used before the shared library, kept to prove byte parity on whichever platform runs the tests.
    private static byte[] PreviousWriter(byte[] markdown, IReadOnlyList<SkillArchiveFile> files)
    {
        var fixedTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add("SKILL.md", markdown, null);
            foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
                Add(file.Path, file.Content, file.UnixMode);

            void Add(string path, byte[] content, int? mode)
            {
                var entry = archive.CreateEntry(path, CompressionLevel.NoCompression);
                entry.LastWriteTime = fixedTime;
                entry.ExternalAttributes = unchecked((int)((0x8000 | ((mode ?? 0x1A4) & 0x1FF)) << 16));
                using var entryStream = entry.Open();
                entryStream.Write(content);
            }
        }
        return stream.ToArray();
    }
}
