// -----------------------------------------------------------------------
// <copyright file="PluginZip.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Unicode;

namespace Netclaw.AgentPlugins;

internal static class PluginZip
{
    private const int Deflate = 8;
    private const int DataDescriptor = 0x0008;
    private const int Utf8Names = 0x0800;
    private static readonly uint[] CrcTable = BuildCrcTable();

    internal static void Read(byte[] archive, PluginFiles files)
    {
        var end = archive.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        if (end < 0 || archive.Length - end < 22)
            throw new InvalidDataException("Missing ZIP end record.");

        var footer = archive.AsSpan(end);
        var count = UInt16(footer, 10);
        var start = (int)UInt32(footer, 16);
        if (count is 0 or > PluginFiles.MaxEntries || UInt16(footer, 8) != count || UInt32(footer, 4) != 0
            || start < 0 || start + (long)UInt32(footer, 12) != end || footer.Length != 22 + UInt16(footer, 20))
            throw new InvalidDataException("Invalid or unsupported ZIP directory.");

        // The directory can list entries in any order. Sort by offset so each local
        // record has to account for every byte up to the next one, with no overlap.
        var entries = new (int Local, int Central)[count];
        ReadOnlySpan<byte> directory = archive.AsSpan(start, end - start);
        for (var i = 0; i < count; i++)
        {
            var central = end - directory.Length;
            var header = Take(ref directory, 46);
            if (UInt32(header, 0) != 0x02014b50 || UInt16(header, 34) != 0)
                throw new InvalidDataException("Invalid ZIP directory entry.");
            entries[i] = ((int)UInt32(header, 42), central);
            Take(ref directory, UInt16(header, 28));
            ValidateExtra(Take(ref directory, UInt16(header, 30)));
            Take(ref directory, UInt16(header, 32));
        }

        Array.Sort(entries);
        if (!directory.IsEmpty || entries[0].Local != 0 || entries[^1].Local >= start)
            throw new InvalidDataException("Unaccounted ZIP data or invalid entry offset.");

        for (var i = 0; i < count; i++)
        {
            var (local, central) = entries[i];
            var next = i + 1 < count ? entries[i + 1].Local : start;
            ReadEntry(archive, local, next, archive.AsSpan(central), files);
        }
    }

    private static void ReadEntry(byte[] archive, int offset, int next, ReadOnlySpan<byte> central, PluginFiles files)
    {
        ReadOnlySpan<byte> record = archive.AsSpan(offset, next - offset);
        var local = Take(ref record, 30);
        var name = Take(ref record, UInt16(local, 26));
        if (UInt32(local, 0) != 0x04034b50 || !local[4..14].SequenceEqual(central[6..16])
            || !name.SequenceEqual(central.Slice(46, UInt16(central, 28))))
            throw new InvalidDataException("ZIP local and central headers disagree.");
        ValidateExtra(Take(ref record, UInt16(local, 28)));

        var flags = UInt16(local, 6);
        var method = UInt16(local, 8);
        var size = UInt32(central, 24);
        // .NET may store an empty entry while retaining the DEFLATE level flags.
        var allowed = Utf8Names | DataDescriptor | (method == Deflate || size == 0 ? 0x0006 : 0);
        if (method is not (0 or Deflate) || (flags & ~allowed) != 0)
            throw new InvalidDataException("Unsupported ZIP compression or flags.");

        var compressed = (int)UInt32(central, 20);
        var dataOffset = next - record.Length;
        Take(ref record, compressed);
        var hasDescriptor = (flags & DataDescriptor) != 0;
        var sizesAndCrc = central[16..28];
        var omitted = hasDescriptor && !local[14..26].ContainsAnyExcept((byte)0);
        if (!omitted && !local[14..26].SequenceEqual(sizesAndCrc))
            throw new InvalidDataException("Inconsistent ZIP lengths or CRC.");
        if (hasDescriptor && record.Length == 16 && UInt32(record, 0) == 0x08074b50)
            record = record[4..];
        if (hasDescriptor ? !record.SequenceEqual(sizesAndCrc) : !record.IsEmpty)
            throw new InvalidDataException("Invalid ZIP data descriptor or trailing data.");

        if (!Utf8.IsValid(name))
            throw new InvalidDataException("Invalid UTF-8 ZIP path.");
        var path = Encoding.UTF8.GetString(name);
        var directory = path.EndsWith('/');
        ValidateAttributes(UInt32(central, 38), directory);
        if ((directory && size != 0) || (method == 0 && size != compressed))
            throw new InvalidDataException("Invalid ZIP entry length.");

        // ZipArchiveEntry.Open can stop at the advertised length. Give PluginFiles
        // the raw inflater so its EOF check observes any extra expanded bytes.
        using var input = method == Deflate
            ? new DeflateInput(archive, dataOffset, compressed)
            : new MemoryStream(archive, dataOffset, compressed, writable: false);
        using var inflater = method == Deflate ? new DeflateStream(input, CompressionMode.Decompress) : null;
        var contents = (Stream?)inflater ?? input;
        if (directory)
        {
            if (contents.ReadByte() != -1)
                throw new InvalidDataException("ZIP directory contains data.");
            files.AddDirectory(path[..^1]);
        }
        else
        {
            files.AddFile(path, contents, size);
        }

        var crc = directory ? 0u : Crc32(files.Contents[path]);
        if (input.Position != input.Length || crc != UInt32(central, 16))
            throw new InvalidDataException("Trailing compressed data or incorrect ZIP CRC.");
    }

    private static void ValidateAttributes(uint attributes, bool directory)
    {
        const FileAttributes allowed = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System
            | FileAttributes.Archive | FileAttributes.Normal;
        var dos = (FileAttributes)(attributes & 0xffff);
        var mode = attributes >> 16;
        var type = mode & 0xf000;
        if ((type != 0 && type != (directory ? 0x4000 : 0x8000)) || (mode & 0x0e00) != 0
            || (dos & ~(directory ? allowed | FileAttributes.Directory : allowed)) != 0)
            throw new InvalidDataException("ZIP contains a link, special file or unsafe mode.");
    }

    private static void ValidateExtra(ReadOnlySpan<byte> extra)
    {
        // Only accept timestamp and owner metadata. Other extensions can redefine
        // a path, supply link targets or override the 32-bit sizes.
        while (!extra.IsEmpty)
        {
            var header = Take(ref extra, 4);
            var value = Take(ref extra, UInt16(header, 2));
            var supported = UInt16(header, 0) switch
            {
                0x5455 => value.Length is 1 or 5 or 9 or 13,
                0x000a => value.Length == 32 && UInt16(value, 4) == 1 && UInt16(value, 6) == 24,
                0x7875 => value.Length == 11 && value[0] == 1 && value[1] == 4 && value[6] == 4,
                _ => false
            };
            if (!supported)
                throw new InvalidDataException("Unsupported ZIP extra field.");
        }
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> source, int count)
    {
        if ((uint)count > (uint)source.Length)
            throw new InvalidDataException("Truncated ZIP record.");
        var result = source[..count];
        source = source[count..];
        return result;
    }

    private static ushort UInt16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
    private static uint UInt32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);

    private sealed class DeflateInput(byte[] data, int offset, int length) : MemoryStream(data, offset, length, writable: false)
    {
        // Hold back the final byte so read-ahead cannot swallow a suffix. A request
        // past it means the inflater never encountered the end of the DEFLATE stream.
        public override int Read(byte[] buffer, int index, int count)
        {
            var remaining = (int)(Length - Position);
            if (remaining == 0 && count != 0)
                throw new InvalidDataException("Truncated DEFLATE stream.");
            return base.Read(buffer, index, Math.Min(count, Math.Max(1, remaining - 1)));
        }
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
            crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var crc = i;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
            table[i] = crc;
        }
        return table;
    }
}
