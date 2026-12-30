// -----------------------------------------------------------------------
// <copyright file="PluginZipTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Buffers.Binary;
using System.IO.Compression;
using Xunit;

namespace Netclaw.AgentPlugins.Tests;

public sealed class PluginZipTests
{
    private const string Guide = "skills/demo/guide.md";

    [Theory]
    [InlineData(CompressionLevel.NoCompression, false)]
    [InlineData(CompressionLevel.Fastest, false)]
    [InlineData(CompressionLevel.Optimal, false)]
    [InlineData(CompressionLevel.Optimal, true)]
    public void Reads_files_and_explicit_directories(CompressionLevel level, bool streaming)
    {
        var plugin = PluginReader.InspectZip(Package(level, streaming));

        Assert.Equal("demo", Assert.Single(plugin.Skills).Name);
        Assert.Contains(plugin.Files, file => file.Path == Guide);
        Assert.DoesNotContain(plugin.Files, file => file.Path is "skills" or "skills/");
    }

    [Theory]
    [InlineData(6)]  // flags
    [InlineData(8)]  // method
    [InlineData(14)] // CRC
    [InlineData(18)] // compressed length
    [InlineData(22)] // expanded length
    [InlineData(30)] // first name byte
    public void Rejects_disagreement_between_local_and_central_headers(int offset)
    {
        var zip = Package();
        zip[offset] ^= 1;
        Assert.Throws<InvalidDataException>(() => PluginReader.InspectZip(zip));
    }

    [Theory]
    [InlineData(0xa1ff, 0)] // symbolic link
    [InlineData(0x11a4, 0)] // FIFO
    [InlineData(0x89ed, 0)] // setuid
    [InlineData(0x41ed, 0)] // directory posing as a file
    [InlineData(0, 0x400)]  // Windows reparse point
    public void Rejects_unsafe_external_attributes(int mode, int attributes)
    {
        var zip = Package();
        BinaryPrimitives.WriteInt32LittleEndian(Central(zip)[38..], (mode << 16) | attributes);
        Assert.Throws<InvalidDataException>(() => PluginReader.InspectZip(zip));
    }

    [Fact]
    public void Accepts_extended_timestamps_but_rejects_alternate_name_fields()
    {
        // Reserve nine bytes after the name in both headers, keeping all offsets intact.
        var zip = Package(guidePath: Guide + "timestamp");
        var central = Central(zip);
        ReadOnlySpan<byte> timestamp = [0x55, 0x54, 5, 0, 1, 0, 0, 0, 0];
        zip[26] = central[28] = (byte)Guide.Length;
        zip[28] = central[30] = (byte)timestamp.Length;
        timestamp.CopyTo(zip.AsSpan(30 + Guide.Length));
        timestamp.CopyTo(central[(46 + Guide.Length)..]);
        Assert.Contains(PluginReader.InspectZip(zip).Files, file => file.Path == Guide);

        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(30 + Guide.Length), 0x7075);
        Assert.Throws<InvalidDataException>(() => PluginReader.InspectZip(zip));
    }

    [Fact]
    public void Rejects_a_directory_with_a_payload() =>
        Assert.Throws<InvalidDataException>(() => PluginReader.InspectZip(Package(guidePath: "other/")));

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public void Verifies_the_payload_even_when_both_headers_agree_on_a_bad_CRC(CompressionLevel level)
    {
        var zip = Package(level);
        zip[14] ^= 1;
        Central(zip)[16] ^= 1;
        Assert.Throws<InvalidDataException>(() => PluginReader.InspectZip(zip));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rejects_extra_expanded_or_compressed_bytes_even_with_a_valid_empty_CRC(bool endEarly)
    {
        var zip = Package();
        var central = Central(zip);
        zip.AsSpan(14, 4).Clear();
        central.Slice(16, 4).Clear();
        zip.AsSpan(22, 4).Clear();
        central.Slice(24, 4).Clear();
        if (endEarly)
        {
            // An empty final DEFLATE block followed by the rest of the original payload.
            var data = 30 + Guide.Length;
            zip[data] = 3;
            zip[data + 1] = 0;
        }
        Assert.Throws<InvalidDataException>(() => PluginReader.InspectZip(zip));
    }

    [Fact]
    public void Rejects_a_corrupt_streaming_descriptor()
    {
        var zip = Package(streaming: true);
        var descriptor = zip.AsSpan().IndexOf("PK\u0007\u0008"u8);
        Assert.True(descriptor > 0);
        zip[descriptor + 4] ^= 1;
        Assert.Throws<InvalidDataException>(() => PluginReader.InspectZip(zip));
    }

    [Fact]
    public void Rejects_two_directory_records_pointing_to_one_local_entry()
    {
        var zip = Package();
        var second = Central(zip)[(46 + Guide.Length)..];
        second.Slice(42, 4).Clear();
        Assert.Throws<InvalidDataException>(() => PluginReader.InspectZip(zip));
    }

    private static Span<byte> Central(byte[] zip) =>
        zip.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(zip.Length - 6)));

    private static byte[] Package(CompressionLevel level = CompressionLevel.Optimal, bool streaming = false,
        string guidePath = Guide)
    {
        using var output = streaming ? new StreamingBuffer() : new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            var guide = zip.CreateEntry(guidePath, level);
            guide.ExternalAttributes = 0x0180 << 16; // Permissions without a Unix file type.
            using (var stream = guide.Open())
                stream.Write("A short guide."u8);
            zip.CreateEntry("skills/", level);
            using (var stream = zip.CreateEntry(".codex-plugin/plugin.json", level).Open())
                stream.Write("{\"name\":\"sample\"}"u8);
            using (var stream = zip.CreateEntry("skills/demo/SKILL.md", level).Open())
                stream.Write("---\nname: demo\ndescription: Demo skill\n---\n\n# Demo"u8);
        }
        return output.ToArray();
    }

    private sealed class StreamingBuffer : MemoryStream
    {
        public override bool CanSeek => false;
    }
}
