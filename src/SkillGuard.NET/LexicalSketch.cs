// -----------------------------------------------------------------------
// <copyright file="LexicalSketch.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard features.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
using System.IO.Hashing;
using System.Text;

namespace SkillGuard;

internal static class LexicalSketch
{
    // The trained embedding has 2,048 buckets. CRC32, bit selection, order and
    // weights must match the upstream sketch, including collisions.
    internal static float[] Compute(string text)
    {
        if (text.Length > 250_000)
        {
            var mid = text.Length / 2;
            text = text[..90_000] + "\n" + text[(mid - 35_000)..(mid + 35_000)] + "\n" + text[^90_000..];
        }

        var words = Patterns.SKETCH_WORD_RE.Matches(text.ToLowerInvariant());
        var values = new float[2048];
        var step = Math.Max(1, words.Count / 2500);
        var previous = "";
        for (int i = 0; i < words.Count; ++i)
        {
            var word = words[i].Value;
            Add(Hash(word), 16, 1.0);
            if (i > 0)
                Add(Hash(string.Concat(previous, "_", word)), 16, 0.85);
            previous = word;
        }

        for (int i = 0; i < words.Count; i += step)
        {
            var word = words[i].ValueSpan;
            if (word.Length < 6 || word.IndexOfAny("/.:_-$012") < 0)
                continue;
            for (var j = 0; j < Math.Min(word.Length - 3, 24); j += 2)
                Add(Hash(word.Slice(j, 4)) ^ 0x9E3779B9, 17, 0.5);
        }

        double norm = 0;
        foreach (ref var value in values.AsSpan())
        {
            value = MathF.CopySign(MathF.Log(1 + MathF.Abs(value)), value);
            norm += value * value;
        }
        if (norm > 1e-12)
        {
            var length = (float)Math.Sqrt(norm);
            foreach (ref var value in values.AsSpan())
                value /= length;
        }
        return values;

        void Add(uint hash, int bit, double weight)
        {
            ref var value = ref values[hash & (values.Length - 1)];
            value = (float)(value + (((hash >> bit) & 1) == 1 ? weight : -weight));
        }
    }

    private static uint Hash(ReadOnlySpan<char> word)
    {
        // SKETCH_WORD_RE allows at most 32 characters per word plus one separator.
        Span<byte> utf8 = stackalloc byte[65 * 3];
        return Crc32.HashToUInt32(utf8[..Encoding.UTF8.GetBytes(word, utf8)]);
    }
}
