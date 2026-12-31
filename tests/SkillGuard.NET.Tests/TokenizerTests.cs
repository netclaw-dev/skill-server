// -----------------------------------------------------------------------
// <copyright file="TokenizerTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Xunit;

namespace SkillGuard.Tests;

public sealed class TokenizerTests
{
    private static readonly SkillTokenizer Tokenizer = new("""
        {
          "added_tokens": [
            {"content":"[CLS]", "id":1}, {"content":"[SEP]", "id":2}, {"content":"[UNK]", "id":3},
            {"content":"[FRONTMATTER]", "id":4}, {"content":"[INSTRUCTIONS]", "id":5},
            {"content":"[SCRIPT]", "id":6}, {"content":"[PAD]", "id":7}
          ],
          "model": {
            "vocab": {
              "a":10, "b":11, "c":12, "Ġ":13, "Ċ":14, "Ã":15, "©":16,
              "t":17, "o":18, "k":19, "e":20, "n":21,
              "bc":22, "ab":23, "aa":24, "Ġa":25, "Ã©":26, "ĠĠ":27,
              "to":28, "tok":29, "en":30, "token":31
            },
            "merges": [
              ["b","c"], ["a","b"], ["a","a"], ["Ġ","a"], ["Ã","©"], ["Ġ","Ġ"],
              ["t","o"], ["to","k"], ["e","n"], ["tok","en"]
            ]
          }
        }
        """u8.ToArray());

    [Fact]
    public void Ranked_merges_respect_word_boundaries_and_special_tokens()
    {
        var batch = Tokenizer.Encode("[PAD][FRONTMATTER]abc[INSTRUCTIONS]aaa  a\né[SCRIPT]b");

        // bc outranks ab, the first aa wins the tie, and the last space joins a.
        Assert.Equal<long>([1, 7, 4, 10, 22, 5, 24, 10, 13, 25, 14, 26, 6, 11, 2, 7], batch.Ids[..16]);
        Assert.Equal<long>([1, 1, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 4, 4, 4, 0], batch.Sections[..16]);
        Assert.All(batch.Mask[..15], value => Assert.Equal(1, value));
        Assert.All(batch.Mask[15..], value => Assert.Equal(0, value));
    }

    [Theory]
    [InlineData(0, 1, 64)]
    [InlineData(62, 1, 64)]
    [InlineData(63, 1, 128)]
    [InlineData(448, 1, 512)]
    [InlineData(449, 2, 512)]
    public void Adaptive_rows_include_both_delimiters_and_keep_the_stride_overlap(int count, int chunks, int length)
    {
        var batch = Tokenizer.Encode(new string('b', count));

        Assert.Equal((chunks, length), (batch.Chunks, batch.Length));
        Assert.Equal(chunks * length, batch.Ids.Length);
        Assert.Equal(count == 0 ? 3 : 11, batch.Ids[1]);
        Assert.Equal(2, batch.Ids[Math.Max(count, 1) + 1]);
        Assert.Equal(1, batch.Roles[0]);
        Assert.Equal(0, batch.Positions[0]);
        if (chunks == 2)
        {
            Assert.Equal<long>([1, 11, 2, 7], batch.Ids[length..(length + 4)]);
            Assert.Equal<long>([1, 1, 1, 0], batch.Mask[length..(length + 4)]);
            Assert.Equal(4, batch.Roles[1]);
            Assert.Equal(1, batch.Positions[1]);
        }
    }

    [Fact]
    public void Scouting_prioritizes_decoded_text_and_sections_carry_across_skipped_windows()
    {
        const int script = 4 * 448 + 100;
        const int keyword = 12 * 448 + 100;
        var body = new string('b', 14 * 448 + 1);
        var text = body[..script] + "[SCRIPT]" + body[(script + 1)..keyword] + "token" + body[(keyword + 1)..];

        var batch = Tokenizer.Encode(text);

        // The special marker changes the section but disappears during decoding.
        // The word "token" reserves window 12, leaving nine evenly spaced middles.
        int[] windows = [0, 1, 2, 3, 5, 6, 7, 9, 10, 12, 13, 14];
        Assert.Equal((12, 512), (batch.Chunks, batch.Length));
        Assert.Equal(windows.Select(i => i / 14f), batch.Positions);
        Assert.Equal<long>([1, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 4], batch.Roles);
        Assert.Equal(31, batch.Ids[9 * batch.Length + 101]);
        Assert.Equal<long>([4, 4, 4, 0], batch.Sections[(11 * batch.Length)..][..4]);
    }
}
