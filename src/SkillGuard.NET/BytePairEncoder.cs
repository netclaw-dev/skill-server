// -----------------------------------------------------------------------
// <copyright file="BytePairEncoder.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard features.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
using System.Buffers;
using System.Text;
using System.Text.Json;

namespace SkillGuard;

// The v3 model is ByteLevel BPE with no normalization, prefix space or post-processor.
internal sealed class BytePairEncoder
{
    private readonly Dictionary<string, int> _special = new(StringComparer.Ordinal);
    private readonly SearchValues<string> _markers;
    private readonly int[] _byteIds = new int[256];
    private readonly Dictionary<int, byte[]> _decoded = [];
    private readonly Dictionary<(int Left, int Right), (int Rank, int Id)> _merges = [];

    internal BytePairEncoder(byte[] tokenizerJson)
    {
        using var document = JsonDocument.Parse(tokenizerJson);
        var root = document.RootElement;
        foreach (var token in root.GetProperty("added_tokens").EnumerateArray())
            _special.Add(token.GetProperty("content").GetString()!, token.GetProperty("id").GetInt32());
        _markers = SearchValues.Create(_special.Keys.ToArray(), StringComparison.Ordinal);

        var model = root.GetProperty("model");
        var vocab = model.GetProperty("vocab").EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetInt32(), StringComparer.Ordinal);

        // ByteLevel maps bytes outside the printable Latin-1 ranges to consecutive
        // code points starting at U+0100, e.g. a space is stored as Ġ in the JSON.
        var extra = 256;
        for (var b = 0; b < 256; b++)
        {
            var symbol = (char)(b is >= 33 and <= 126 or >= 161 and <= 172 or >= 174 ? b : extra++);
            if (vocab.TryGetValue(symbol.ToString(), out var id))
            {
                _byteIds[b] = id;
                _decoded.Add(id, [(byte)b]);
            }
            else
                _byteIds[b] = this["[UNK]"];
        }

        foreach (var pair in model.GetProperty("merges").EnumerateArray())
        {
            var left = pair[0].GetString()!;
            var right = pair[1].GetString()!;
            var id = vocab[left + right];
            var a = vocab[left];
            var b = vocab[right];
            _merges.Add((a, b), (_merges.Count, id));
            _decoded.Add(id, [.. _decoded[a], .. _decoded[b]]);
        }
    }

    internal int this[string marker] => _special[marker];

    internal int[] Encode(ReadOnlySpan<char> text)
    {
        var ids = new List<int>();
        var word = new Word(this);
        while (!text.IsEmpty)
        {
            var marker = text.IndexOfAny(_markers);
            var plain = marker < 0 ? text : text[..marker];
            while (!plain.IsEmpty)
            {
                var length = PieceLength(plain);
                word.Append(plain[..length], ids);
                plain = plain[length..];
            }

            if (marker < 0)
                break;

            text = text[marker..];
            foreach (var (token, id) in _special)
            {
                if (!text.StartsWith(token, StringComparison.Ordinal))
                    continue;

                ids.Add(id);
                text = text[token.Length..];
                break;
            }
        }
        return ids.ToArray();
    }

    internal string Decode(ReadOnlySpan<int> ids)
    {
        // Special tokens are absent from the byte table. A UTF-8 sequence can
        // span several IDs, so only decode once the whole window is assembled.
        var buffer = new ArrayBufferWriter<byte>(ids.Length);
        foreach (var id in ids)
            if (_decoded.TryGetValue(id, out var bytes))
                buffer.Write(bytes);

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private enum Kind { Letter, Number, Space, Other }

    private static Kind Classify(Rune rune) =>
        Rune.IsLetter(rune) ? Kind.Letter :
        Rune.IsNumber(rune) ? Kind.Number :
        Rune.IsWhiteSpace(rune) ? Kind.Space : Kind.Other;

    // Match the GPT-2 ByteLevel split over Unicode scalars, including letters
    // outside the BMP, which .NET regex character classes split into surrogates.
    private static int PieceLength(ReadOnlySpan<char> text)
    {
        if (text[0] == '\'')
        {
            if (text is [_, 's' or 't' or 'm' or 'd', ..])
                return 2;
            if (text is [_, 'r', 'e', ..] or [_, 'v', 'e', ..] or [_, 'l', 'l', ..])
                return 3;
        }

        var end = text.Length > 1 && text[0] == ' ' && !char.IsWhiteSpace(text[1]) ? 1 : 0;
        Rune.DecodeFromUtf16(text[end..], out var first, out var width);
        var kind = Classify(first);
        end += width;
        while (end < text.Length)
        {
            Rune.DecodeFromUtf16(text[end..], out var next, out width);
            if (Classify(next) != kind)
                break;
            end += width;
        }

        // Before a non-space, leave the last whitespace for the next match.
        return kind == Kind.Space && end > 1 && end < text.Length ? end - 1 : end;
    }

    // Per-encode scratch space. A linked list of indices keeps merges local even
    // for a single very long word. Equal ranks merge left to right.
    private sealed class Word(BytePairEncoder model)
    {
        private readonly PriorityQueue<int, (int Rank, int Index)> _queue = new();
        private byte[] _bytes = new byte[128];
        private (int Id, int Prev, int Next)[] _symbols = new (int, int, int)[128];

        internal void Append(ReadOnlySpan<char> piece, List<int> ids)
        {
            var size = Encoding.UTF8.GetByteCount(piece);
            if (size > _bytes.Length)
            {
                _bytes = new byte[size];
                _symbols = new (int, int, int)[size];
            }

            Encoding.UTF8.GetBytes(piece, _bytes);
            for (var i = 0; i < size; i++)
            {
                _symbols[i] = (model._byteIds[_bytes[i]], i - 1, i + 1 < size ? i + 1 : -1);
                if (i > 0)
                    Enqueue(i - 1);
            }

            while (_queue.TryDequeue(out var index, out var priority))
            {
                ref var left = ref _symbols[index];
                var next = left.Next;
                // An earlier merge may have consumed either side of this pair.
                if (next < 0 || !model._merges.TryGetValue((left.Id, _symbols[next].Id), out var merge)
                             || merge.Rank != priority.Rank)
                    continue;

                left.Id = merge.Id;
                left.Next = _symbols[next].Next;
                _symbols[next].Next = -1;
                if (left.Next >= 0)
                {
                    _symbols[left.Next].Prev = index;
                    Enqueue(index);
                }
                if (left.Prev >= 0)
                    Enqueue(left.Prev);
            }

            for (var i = 0; i >= 0; i = _symbols[i].Next)
                ids.Add(_symbols[i].Id);
        }

        private void Enqueue(int index)
        {
            var left = _symbols[index];
            if (model._merges.TryGetValue((left.Id, _symbols[left.Next].Id), out var merge))
                _queue.Enqueue(index, (merge.Rank, index));
        }
    }
}
