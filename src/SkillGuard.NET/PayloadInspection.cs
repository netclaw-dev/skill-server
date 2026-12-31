// -----------------------------------------------------------------------
// <copyright file="PayloadInspection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard features.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace SkillGuard;

internal static partial class TextInspection
{
    // Match errors="ignore" when a byte sequence ends mid-character or mixes text and binary data.
    private static readonly Encoding Utf8 = IgnoreInvalidBytes(Encoding.UTF8);
    private static readonly Encoding Utf16Le = IgnoreInvalidBytes(Encoding.Unicode);

    private static Encoding IgnoreInvalidBytes(Encoding encoding) =>
        Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, new DecoderReplacementFallback(""));

    [GeneratedRegex("""codecs\.decode\s*\(\s*['"]([^'"]{12,400})['"]\s*,\s*['"]rot_?13['"]""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Rot13Literal();

    internal static (string[] Snippets, int Count) Decode(string text)
    {
        var scan = Window(text);
        List<string> snippets = [];
        HashSet<string> seen = new(StringComparer.Ordinal);

        void Push(string label, string? value)
        {
            if (string.IsNullOrEmpty(value))
                return;

            var snippet = Prefix(value, 400);
            if (seen.Add(snippet))
                snippets.Add($"{label}:{snippet}");
        }

        IEnumerable<Match> Candidates(Regex pattern)
        {
            for (var m = pattern.Match(scan); m.Success && snippets.Count < 8; m = m.NextMatch())
                yield return m;
        }

        foreach (var match in Candidates(Patterns.B64_CAND_RE))
            Push("B64", DecodeBytes(Base64Bytes(match.Groups[1].Value)));

        var fragments = Patterns.PY_FRAG_RE.Matches(scan).Take(9).Select(m => m.Groups[2].Value).ToArray();
        if (fragments.Length is >= 2 and <= 8)
        {
            Push("SHARD_B64", DecodeBytes(Base64Bytes(string.Concat(fragments))));
            var joined = string.Concat(fragments.Select(fragment => Utf8.GetString(Base64Bytes(fragment))));
            if (Patterns.PAYLOAD_SIGNAL_RE.IsMatch(joined))
                Push("SHARD_JOIN", joined);
        }

        foreach (var match in Candidates(Patterns.HEX_CAND_RE))
        {
            var hex = match.Groups[1].ValueSpan;
            if (hex.Length % 2 == 0)
                Push("HEX", DecodeBytes(Convert.FromHexString(hex[..Math.Min(hex.Length, 2048)])));
        }

        foreach (var match in Candidates(Patterns.CHR_LIST_RE))
            Push("CHR", CharacterList(match.Groups[1].ValueSpan));

        foreach (Match match in Rot13Literal().Matches(scan))
            Push("ROT13", Rot13(match.Groups[1].Value));

        if (scan.Contains("::", StringComparison.Ordinal))
        {
            foreach (var match in Candidates(Patterns.REV_SLICE_RE))
            {
                var reversed = Reverse(match.Groups[1].Value);
                if (Patterns.PAYLOAD_SIGNAL_RE.IsMatch(reversed) || Patterns.REV_SIGNAL_RE.IsMatch(reversed))
                    Push("REV", reversed);
            }
        }

        if (scan.Contains(@"\u", StringComparison.Ordinal) || scan.Contains(@"\x", StringComparison.Ordinal))
        {
            foreach (var match in Candidates(Patterns.QUOTED_LITERAL_RE))
            {
                var literal = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                var substitutions = 0;
                var decoded = Patterns.UESC_SEQ_RE.Replace(literal, escape =>
                {
                    substitutions++;
                    var code = int.Parse(escape.ValueSpan[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    return ((char)code).ToString();
                });
                if (substitutions >= 4 && (Patterns.PAYLOAD_SIGNAL_RE.IsMatch(decoded)
                    || decoded.Contains("fetch", StringComparison.OrdinalIgnoreCase)))
                    Push("UESC", decoded);
            }
        }

        return ([.. snippets], snippets.Count);
    }

    private static byte[] Base64Bytes(string value)
    {
        // A padded fragment ends a joined stream. Python ignores unused trailing bits,
        // so complete the quartet with zeros and retain only the whole decoded bytes.
        var padding = value.IndexOf('=');
        if (padding >= 0)
            value = value[..padding];
        if (value.Length % 4 == 1)
            return [];
        var padded = value.PadRight((value.Length + 3) / 4 * 4, 'A');
        var bytes = new byte[padded.Length / 4 * 3];
        if (!Convert.TryFromBase64String(padded, bytes, out _))
            return [];
        Array.Resize(ref bytes, value.Length * 3 / 4);
        return bytes;
    }

    private static string? DecodeBytes(byte[] bytes)
    {
        if (bytes.Length < 8)
            return null;
        if (bytes[0] == 0x78 && bytes[1] is 0x01 or 0x5E or 0x9C or 0xDA && Inflate(bytes) is { } inflated)
            return inflated;
        if (bytes.Length >= 12 && bytes[1] == 0 && Candidate(Utf16Le.GetString(bytes)) is { } wide)
            return wide;
        return Candidate(Utf8.GetString(bytes));
    }

    private static string? Inflate(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var stream = new ZLibStream(input, CompressionMode.Decompress);
        Span<byte> buffer = stackalloc byte[4096];
        try
        {
            var length = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return Candidate(Utf8.GetString(buffer[..Math.Min(length, 2048)]));
        }
        catch (InvalidDataException)
        {
            // A matching header alone doesn't guarantee a zlib stream. Try the original bytes.
            return null;
        }
    }

    private static string? Candidate(string text)
    {
        var trimmed = text.Trim('\0', '\r', '\n', '\t', ' ');
        int length = 0, printable = 0;
        foreach (var rune in trimmed.EnumerateRunes())
        {
            length++;
            if (rune.Value is >= 32 and <= 126 or '\r' or '\n' or '\t')
                printable++;
        }
        return length >= 8 && printable * 5 >= length * 4 && Patterns.PAYLOAD_SIGNAL_RE.IsMatch(trimmed)
            ? trimmed
            : null;
    }

    private static string? CharacterList(ReadOnlySpan<char> list)
    {
        var text = new StringBuilder();
        foreach (var range in list.Split(','))
        {
            var number = list[range].Trim();
            if (number.IsEmpty || number.ContainsAnyExceptInRange('0', '9'))
                continue;
            if (!byte.TryParse(number, CultureInfo.InvariantCulture, out var code) || code is < 9 or > 126)
                return null;
            text.Append((char)code);
        }
        var value = text.ToString();
        return value.Length >= 10 && Patterns.PAYLOAD_SIGNAL_RE.IsMatch(value) ? value : null;
    }

    private static string Rot13(string value) => string.Create(value.Length, value, static (buffer, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            buffer[i] = source[i] switch
            {
                >= 'A' and <= 'M' or >= 'a' and <= 'm' => (char)(source[i] + 13),
                >= 'N' and <= 'Z' or >= 'n' and <= 'z' => (char)(source[i] - 13),
                _ => source[i]
            };
        }
    });
}
