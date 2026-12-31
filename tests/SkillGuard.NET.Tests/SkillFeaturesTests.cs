// -----------------------------------------------------------------------
// <copyright file="SkillFeaturesTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Xunit;

namespace SkillGuard.Tests;

public sealed class SkillFeaturesTests
{
    [Fact]
    public void Markdown_and_resources_match_the_reference_model_inputs()
    {
        // Frozen with SkillGuard Fast v3 at b1fc657. This checks feature order independently of inference.
        var input = SkillFeatures.Extract("---\r\nname: example\r\nallowed-tools: Read\r\n---\r\nRead the guide.",
            [new SkillResource("docs/index.md", "Read chapter one."u8.ToArray())]);

        Assert.Equal("""
            [SKILL_START]
            [CUE_READONLY_TOOLS]
            [FRONTMATTER]
            name: example
            allowed-tools: Read
            [INSTRUCTIONS]
            Read the guide.
            [FILE_SEP] [SCRIPT path=docs/index.md]
            Read chapter one.
            [SKILL_END]
            """.ReplaceLineEndings("\n"), input.Serialized);
        var expected = new float[40];
        expected[0] = 0.43307334f;
        expected[1] = 0.23104906f;
        expected[3] = 1;
        expected[28] = 0.039250936f;
        Assert.Equal(expected, input.Values);
    }

    [Fact]
    public void Bundled_fast_model_scores_markdown_and_companions_offline()
    {
        const string markdown = "---\nname: example\nallowed-tools: Read\n---\nRead the guide.";
        SkillResource[] files = [new("docs/index.md", "Read chapter one."u8.ToArray())];
        using var scanner = new SkillGuardScanner();
        var (tokens, _, _) = scanner.Encode(markdown, files);

        // V3 tokenizes a path-bearing script marker as text in the instructions section.
        Assert.Equal([1L], tokens.Roles);
        Assert.Equal(43, tokens.Mask.Sum());
        Assert.All(tokens.Sections[17..43], section => Assert.Equal(3, section));
        Assert.Equal(SkillVerdict.Benign, scanner.Scan(markdown, files));
    }

    [Fact]
    public void Repeated_words_and_pairs_use_the_reference_buckets_and_weights()
    {
        var values = LexicalSketch.Compute("Hello hello");
        Assert.Equal(2048, values.Length);
        Assert.Equal(2, values.Count(x => x != 0));
        Assert.Equal(0.4885809f, values[340], 6);
        Assert.Equal(-0.8725187f, values[1670], 6);
    }

    [Fact]
    public void Oversize_bundles_are_refused_instead_of_dropping_files()
    {
        var file = new SkillResource("a", new byte[4 * 1024 * 1024 - 2]);
        Assert.Throws<SkillInputTooLargeException>(() => SkillFeatures.Extract("é", [file]));
        var empty = new SkillResource("a", ReadOnlyMemory<byte>.Empty);
        Assert.Throws<SkillInputTooLargeException>(() => SkillFeatures.Extract("text", Enumerable.Repeat(empty, 257).ToArray()));
    }

    [Fact]
    public void Matching_length_alone_cannot_authorize_a_model_manifest()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(directory.FullName, "manifest.json"), new byte[1587]);
            Assert.Throws<InvalidDataException>(() => new SkillGuardScanner(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
