// -----------------------------------------------------------------------
// <copyright file="TextInspection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard features.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
using System.Text;
using System.Text.RegularExpressions;

namespace SkillGuard;

internal sealed record UnicodeInfo(string CleanText, bool HasStego, string RevealedSnippet, int ZwSplits,
    int BidiCount, int TagLength, int HomoglyphTokens, float BenignNonAsciiRatio);

internal static partial class TextInspection
{
    internal static UnicodeInfo Inspect(string text)
    {
        if (Ascii.IsValid(text))
            return new UnicodeInfo(text, false, "", 0, 0, 0, 0, 0);

        var cleaned = text;
        var revealed = new StringBuilder();
        int splits = 0, bidi = 0, tags = 0, homoglyphs = 0;

        if (Patterns.STEGO_FAST_RE.IsMatch(text))
        {
            var scan = Window(text);
            var plain = new StringBuilder(scan.Length);
            var offset = 0;
            foreach (var match in Patterns.STEGO_FAST_RE.EnumerateMatches(scan))
            {
                plain.Append(scan, offset, match.Index - offset);
                offset = match.Index + match.Length;
                var code = char.ConvertToUtf32(scan, match.Index);
                switch (code)
                {
                    case >= 0xE0020 and <= 0xE007E:
                        if (tags++ == 0)
                            revealed.Append("TAG:");
                        if (tags <= 500)
                            revealed.Append((char)(code - 0xE0000));
                        break;
                    case >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069:
                        bidi++;
                        break;
                    case < 0xE0001:
                        if (match.Index > 0 && offset < scan.Length &&
                            char.IsAsciiLetterOrDigit(scan[match.Index - 1]) && char.IsAsciiLetterOrDigit(scan[offset]))
                            splits++;
                        break;
                }
            }
            cleaned = plain.Append(scan, offset, scan.Length - offset).ToString();

            foreach (var match in BidiRuns().EnumerateMatches(scan))
            {
                var value = Reverse(scan.Substring(match.Index + 1, match.Length - 1)).Trim();
                if (value.Length > 0)
                    Reveal(revealed, "BIDI", value);
            }
        }

        if (Patterns.CONFUSABLE_CHARS_RE.IsMatch(text))
            cleaned = FoldWords(Window(cleaned), revealed, out homoglyphs);

        int total = 0, nonAscii = 0;
        foreach (var rune in Window(cleaned, 16_000, "").EnumerateRunes())
        {
            total++;
            if (!rune.IsAscii)
                nonAscii++;
        }

        var hasStego = splits > 0 || bidi > 0 || tags > 0 || homoglyphs > 0;
        return new UnicodeInfo(cleaned, hasStego, Prefix(revealed.ToString(), 800), splits, bidi, tags,
            homoglyphs, (float)nonAscii / Math.Max(1, total));
    }

    // Python counts Unicode code points, including supplementary characters, as one.
    [GeneratedRegex(@"\u202e(?:[\ud800-\udbff][\udc00-\udfff]|[^\ud800-\udfff\u202c\n]){4,300}", RegexOptions.None, 1000)]
    private static partial Regex BidiRuns();

    private static void Reveal(StringBuilder revealed, string label, ReadOnlySpan<char> value)
    {
        // At most 1,600 UTF-16 code units can contribute to the first 800 code points.
        if (revealed.Length >= 1600)
            return;
        if (revealed.Length > 0)
            revealed.Append(" | ");
        revealed.Append(label).Append(':').Append(value[..Math.Min(value.Length, 1600)]);
    }

    private static string FoldWords(string text, StringBuilder revealed, out int count)
    {
        count = 0;
        char[]? folded = null;
        int start = 0, length = 0;
        var hasAscii = false;
        // Python's \w includes numbers and letters but excludes combining marks.
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && (text[i] == '_' || char.IsLetter(text, i) || char.IsNumber(text, i)))
            {
                length++;
                hasAscii |= char.IsAsciiLetter(text[i]);
                if (char.IsSurrogatePair(text, i))
                    i++;
                continue;
            }

            if (length >= 3 && hasAscii && Patterns.CONFUSABLE_CHARS_RE.IsMatch(text.AsSpan(start, i - start)))
            {
                count++;
                folded ??= text.ToCharArray();
                for (var j = start; j < i; j++)
                    folded[j] = Fold(text[j]);
                Reveal(revealed, "HOMO", folded.AsSpan(start, i - start));
            }
            start = i + 1;
            length = 0;
            hasAscii = false;
        }
        return folded is null ? text : new string(folded);
    }

    private static char Fold(char c) => c switch
    {
        'а' or 'α' => 'a', 'е' or 'ε' => 'e', 'і' or 'ι' => 'i', 'о' or 'ο' => 'o', 'р' or 'ρ' => 'p',
        'с' => 'c', 'у' => 'y', 'х' => 'x', 'к' => 'k', 'ν' => 'v',
        'А' => 'A', 'В' => 'B', 'Е' => 'E', 'К' => 'K', 'М' => 'M', 'Н' => 'H', 'О' => 'O',
        'Р' => 'P', 'С' => 'C', 'Т' => 'T', 'Х' => 'X', 'І' => 'I',
        _ => c
    };

    internal static string Window(string text, int half = 125_000, string separator = "\n")
    {
        if (text.Length <= 2 * half)
            return text;

        var head = PrefixLength(text, half);
        var tail = text.Length;
        for (var i = 0; i < half && tail > head; i++)
        {
            tail--;
            if (tail > head && char.IsSurrogatePair(text, tail - 1))
                tail--;
        }
        return tail == head ? text : string.Concat(text.AsSpan(0, head), separator, text.AsSpan(tail));
    }

    internal static string Prefix(string text, int limit) => text[..PrefixLength(text, limit)];

    private static int PrefixLength(string text, int limit)
    {
        if (text.Length <= limit)
            return text.Length;

        var end = 0;
        for (var i = 0; i < limit && end < text.Length; i++)
            end += char.IsSurrogatePair(text, end) ? 2 : 1;
        return end;
    }

    private static string Reverse(string text) => string.Create(text.Length, text, static (buffer, source) =>
    {
        var end = buffer.Length;
        foreach (var rune in source.EnumerateRunes())
        {
            end -= rune.Utf16SequenceLength;
            rune.EncodeToUtf16(buffer[end..]);
        }
    });
}
