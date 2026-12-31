// -----------------------------------------------------------------------
// <copyright file="TextInspectionTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Text;
using Xunit;

namespace SkillGuard.Tests;

public sealed class TextInspectionTests
{
    private const string Guide = "https://example.org/guide";

    [Theory]
    [InlineData("", 0f)]
    [InlineData("Reading list", 0f)]
    [InlineData("a🌻東é", 0.75f)]
    [InlineData("αει aα", 4f / 6)]
    public void Ordinary_text_keeps_its_code_points(string text, float ratio)
    {
        Assert.Equal(new UnicodeInfo(text, false, "", 0, 0, 0, 0, ratio), TextInspection.Inspect(text));
    }

    [Fact]
    public void Reveals_tags_then_reversed_text_then_mixed_words()
    {
        const string notes = "N\u200bot\u00ades \u2066\u202e🌻yaD\u202c\u2069 " +
                             "\U000E0001\U000E004F\U000E004B\U000E007F m\u0430p b\u03bfok";

        Assert.Equal(new UnicodeInfo("Notes 🌻yaD  map book", true, "TAG:OK | BIDI:Day🌻 | HOMO:map | HOMO:book",
            2, 4, 2, 2, 1f / 20), TextInspection.Inspect(notes));
    }

    [Fact]
    public void Long_documents_keep_both_ends_without_counting_a_split_across_the_gap()
    {
        var first = "🌻" + new string('a', 124_998) + "🌻";
        var last = new string('b', 124_999);
        var result = TextInspection.Inspect(first + " omitted " + "\u200b" + last);

        Assert.Equal(first + "\n" + last, result.CleanText);
        Assert.False(result.HasStego);
        Assert.Equal(1f / 32_000, result.BenignNonAsciiRatio);
    }

    [Fact]
    public void Byte_encodings_preserve_detection_order_and_deduplicate_by_text()
    {
        var utf8 = Base64(Guide).TrimEnd('=');
        var wide = Convert.ToBase64String(Encoding.Unicode.GetBytes(Guide + "/index"));
        var duplicate = Convert.ToHexString(Encoding.UTF8.GetBytes(Guide));
        var hex = Convert.ToHexString(Encoding.UTF8.GetBytes(Guide + "/books"));

        var (snippets, count) = TextInspection.Decode($"{hex} {utf8} {wide} 0x{duplicate}");

        Assert.Equal(3, count);
        Assert.Equal([$"B64:{Guide}", $"B64:{Guide}/index", $"HEX:{Guide}/books"], snippets);
    }

    [Fact]
    public void Fragments_can_be_joined_before_or_after_decoding()
    {
        var encoded = Base64(Guide);
        var split = $"A = '{encoded[..17]}'\nB = '{encoded[17..]}'";
        var separate = $"A = '{Base64("See the htt")}'\nB = '{Base64("ps://example.org")}'";

        Assert.Equal($"SHARD_B64:{Guide}", Assert.Single(TextInspection.Decode(split).Snippets));
        Assert.Equal("SHARD_JOIN:See the https://example.org", Assert.Single(TextInspection.Decode(separate).Snippets));
    }

    [Fact]
    public void Recognizes_literal_transforms_in_documentation()
    {
        var codes = string.Join(",", Encoding.ASCII.GetBytes(Guide));
        var examples = $$"""
            chr(n) for n in [{{codes}}]
            codecs.decode("Uryyb, jbeyq!", "rot_13")
            'serugif tropmi'[::-1]
            "\u0066\x65\u0074\x63h a book"
            """;

        Assert.Equal([$"CHR:{Guide}", "ROT13:Hello, world!", "REV:import figures", "UESC:fetch a book"],
            TextInspection.Decode(examples).Snippets);
    }

    [Fact]
    public void Compressed_text_uses_only_the_first_2048_bytes_and_returns_a_short_snippet()
    {
        var pages = new string('a', 8192);
        var early = TextInspection.Decode(Compressed(Guide + pages));
        var late = TextInspection.Decode(Compressed(pages[..2048] + Guide));

        Assert.Equal("B64:" + (Guide + pages)[..400], Assert.Single(early.Snippets));
        Assert.Empty(late.Snippets);
    }

    [Fact]
    public void Plain_notes_and_mostly_non_ascii_bytes_are_ignored()
    {
        var notes = Base64("The reading list is on the table.");
        var symbols = Base64(Guide + new string('★', 10));

        Assert.Empty(TextInspection.Decode($"{notes} {symbols}").Snippets);
    }

    private static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static string Compressed(string text)
    {
        using var buffer = new MemoryStream();
        using (var stream = new ZLibStream(buffer, CompressionMode.Compress, leaveOpen: true))
            stream.Write(Encoding.UTF8.GetBytes(text));
        return Convert.ToBase64String(buffer.ToArray());
    }
}
