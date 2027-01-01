// -----------------------------------------------------------------------
// <copyright file="SkillArtifactTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Formats.Tar;
using System.IO.Compression;
using Xunit;

namespace Netclaw.AgentPlugins.Tests;

public sealed class SkillArtifactTests
{
    private static readonly byte[] Markdown = "---\nname: demo\ndescription: Example.\n---\n\nExample.\n"u8.ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preserves_root_skill_and_companion_bytes(bool tar)
    {
        var bytes = Archive(tar, "references/notes.md");

        var files = SkillArtifact.ReadArchive("demo", bytes);

        Assert.Equal(Markdown, files["SKILL.md"]);
        Assert.Equal("A fixture."u8.ToArray(), files["references/notes.md"]);
    }

    [Theory]
    [InlineData(false, "../outside.md")]
    [InlineData(true, "../outside.md")]
    [InlineData(false, "references/skill.md")]
    [InlineData(true, "hooks/config.json")]
    [InlineData(false, ".git/hooks/post-checkout")]
    public void Rejects_paths_outside_the_skill_contract(bool tar, string path) =>
        Assert.Throws<InvalidDataException>(() => SkillArtifact.ReadArchive("demo", Archive(tar, path)));

    [Fact]
    public void Rejects_symlinks_in_tar() =>
        Assert.Throws<InvalidDataException>(() =>
            SkillArtifact.ReadArchive("demo", Archive(tar: true, "references/link", link: true)));

    [Fact]
    public void Rejects_unexpected_skill_identity_or_hooks()
    {
        Assert.Throws<InvalidDataException>(() => SkillArtifact.ReadMarkdown("other", Markdown));
        Assert.Throws<InvalidDataException>(() => SkillArtifact.ReadMarkdown("demo",
            "---\nname: demo\ndescription: Example.\nhooks: {}\n---\n\nExample.\n"u8.ToArray()));
    }

    private static byte[] Archive(bool tar, string path, bool link = false)
    {
        using var output = new MemoryStream();
        if (tar)
        {
            using var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
            using var writer = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true);
            using var skill = new MemoryStream(Markdown);
            using var companion = new MemoryStream("A fixture."u8.ToArray());
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./SKILL.md") { DataStream = skill });
            writer.WriteEntry(link
                ? new PaxTarEntry(TarEntryType.SymbolicLink, path) { LinkName = "notes.md" }
                : new PaxTarEntry(TarEntryType.RegularFile, path) { DataStream = companion });
        }
        else
        {
            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            using (var root = zip.CreateEntry("SKILL.md").Open())
                root.Write(Markdown);
            using var companion = zip.CreateEntry(path).Open();
            companion.Write("A fixture."u8);
        }

        return output.ToArray();
    }
}
