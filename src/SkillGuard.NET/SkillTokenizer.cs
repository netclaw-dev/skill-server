// -----------------------------------------------------------------------
// <copyright file="SkillTokenizer.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard features.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
namespace SkillGuard;

internal sealed record TokenBatch(int Chunks, int Length, long[] Ids, long[] Mask, long[] Sections,
    float[] Positions, long[] Roles);

internal sealed class SkillTokenizer(byte[] tokenizerJson)
{
    private const int MaxChunks = 12;
    private const int BodyCapacity = 512 - 2; // Reserve CLS and SEP.
    private const int Stride = 448;
    private readonly BytePairEncoder _encoder = new(tokenizerJson);

    internal TokenBatch Encode(string text)
    {
        var ids = _encoder.Encode(Sample(text));
        if (ids.Length == 0)
            ids = [_encoder["[UNK]"]];

        var sections = Sections(ids);
        var starts = SelectStarts(ids);
        // The head is always selected and has the longest segment.
        var longest = Math.Min(ids.Length, BodyCapacity) + 2;
        var length = (longest + 63) / 64 * 64;
        var size = starts.Length * length;
        var batch = new TokenBatch(starts.Length, length, new long[size], new long[size], new long[size],
            new float[starts.Length], new long[starts.Length]);
        Array.Fill(batch.Ids, _encoder["[PAD]"]);

        for (var chunk = 0; chunk < starts.Length; chunk++)
        {
            var start = starts[chunk];
            var count = Math.Min(BodyCapacity, ids.Length - start);
            var row = chunk * length;
            var end = row + count + 1;
            batch.Ids[row] = _encoder["[CLS]"];
            batch.Ids[end] = _encoder["[SEP]"];
            batch.Mask.AsSpan(row, count + 2).Fill(1);
            batch.Sections[row] = sections[start];
            batch.Sections[end] = sections[start + count - 1];
            for (var i = 0; i < count; i++)
            {
                batch.Ids[row + i + 1] = ids[start + i];
                batch.Sections[row + i + 1] = sections[start + i];
            }

            batch.Positions[chunk] = (float)((double)start / Math.Max(1, ids.Length - 1));
            batch.Roles[chunk] = chunk == 0 ? 1 : chunk == starts.Length - 1 ? 4 :
                sections.AsSpan(start, count).Contains((byte)4) ? 3 : 2;
        }
        return batch;
    }

    private byte[] Sections(int[] ids)
    {
        var frontmatter = _encoder["[FRONTMATTER]"];
        var instructions = _encoder["[INSTRUCTIONS]"];
        var script = _encoder["[SCRIPT]"];
        var sections = new byte[ids.Length];
        byte current = 1;
        for (var i = 0; i < ids.Length; i++)
        {
            if (ids[i] == frontmatter)
                current = 2;
            else if (ids[i] == instructions)
                current = 3;
            else if (ids[i] == script)
                current = 4;
            sections[i] = current;
        }
        return sections;
    }

    private int[] SelectStarts(int[] ids)
    {
        // The stride is smaller than the body, so the last start covers the tail.
        var starts = Enumerable.Range(0, (ids.Length - 1) / Stride + 1).Select(i => i * Stride).ToArray();
        if (starts.Length <= MaxChunks)
            return starts;

        var scored = starts[1..^1].Select(start => (Start: start, Score: Score(
            ids.AsSpan(start, Math.Min(BodyCapacity, ids.Length - start))))).ToArray();
        var selected = scored.Where(x => x.Score > 0).OrderByDescending(x => x.Score)
            .Take(MaxChunks - 2).Select(x => x.Start).ToList();

        var remaining = MaxChunks - 2 - selected.Count;
        if (remaining > 0)
        {
            var other = scored.Where(x => x.Score == 0).Select(x => x.Start).ToArray();
            // Integer linspace includes both endpoints, or just the first for one slot.
            for (var i = 0; i < remaining; i++)
                selected.Add(other[i * (other.Length - 1) / Math.Max(1, remaining - 1)]);
        }
        selected.Sort();
        return [0, .. selected, starts[^1]];
    }

    private double Score(ReadOnlySpan<int> window)
    {
        var text = _encoder.Decode(window);
        var hits = Patterns.WINDOW_SCOUT_V3_RE.Count(text);
        return text.Contains("[SCRIPT") || text.Contains("[BINARY_META") || text.Contains("[CONFIG_AUDIT")
            ? hits + 2.5 : hits;
    }

    private static string Sample(string text)
    {
        if (text.Length <= 200_000)
            return text;

        // Python slices in Unicode scalars. Walk the ordered boundaries once
        // without materializing an array of runes for an unbounded input.
        var count = text.EnumerateRunes().Count();
        if (count <= 200_000)
            return text;

        var offset = 0;
        var index = 0;
        int Boundary(int target)
        {
            while (index < target)
            {
                offset += char.IsSurrogatePair(text, offset) ? 2 : 1;
                index++;
            }
            return offset;
        }

        var headEnd = Boundary(85_000);
        var midStart = Boundary(count / 2 - 15_000);
        var midEnd = Boundary(count / 2 + 15_000);
        var tailStart = Boundary(count - 85_000);
        return text[..headEnd] + "\n...[MID_SAMPLE]...\n" + text[midStart..midEnd]
               + "\n...[TAIL]...\n" + text[tailStart..];
    }
}
