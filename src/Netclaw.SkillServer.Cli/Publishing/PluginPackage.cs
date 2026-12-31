// -----------------------------------------------------------------------
// <copyright file="PluginPackage.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Text;
using Netclaw.AgentPlugins;

namespace Netclaw.SkillServer.Cli.Publishing;

internal static class PluginPackage
{
    public static byte[] ReadArchive(string path)
    {
        using var input = File.OpenRead(path);
        var length = input.Length;
        if (length is 0 or > PluginReader.MaxArchiveBytes)
            throw new InvalidDataException("Expected a nonempty ZIP up to 16 MiB.");
        return ReadExactly(input, (int)length);
    }

    public static byte[] Create(string directory, PluginInspection inspection)
    {
        var included = inspection.Files.Where(f =>
            f.Kind is PluginFileKind.Manifest or PluginFileKind.Skill or PluginFileKind.Reference)
            .OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();

        // ZIP32 with stored files, UTF-8 names, no comments, extras or data descriptors.
        var size = 22 + included.Sum(f => 30 + 46 + 2 * Encoding.UTF8.GetByteCount(f.Path) + f.Size);
        if (size > PluginReader.MaxArchiveBytes)
            throw new InvalidDataException("Stored plugin ZIP would exceed 16 MiB.");

        using var output = new MemoryStream(size);
        int centralDirectory;
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8))
        {
            foreach (var file in included)
            {
                using var input = File.OpenRead(Path.Combine(directory, file.Path));
                var bytes = ReadExactly(input, file.Size);
                var entry = zip.CreateEntry(file.Path, CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                entry.ExternalAttributes = 0x81A4 << 16; // regular file, 0644
                using var stream = entry.Open();
                stream.Write(bytes);
            }
            centralDirectory = (int)output.Position;
        }

        var archive = output.ToArray();
        // ZipArchive stamps the host OS in each central header. Always declare Unix
        // so the same 0644 attributes mean the same thing on Windows and Unix.
        foreach (var file in included)
        {
            archive[centralDirectory + 5] = 3;
            centralDirectory += 46 + Encoding.UTF8.GetByteCount(file.Path);
        }

        // The reader exposes hashes, not file buffers. Verify the final bytes against
        // every inspected digest before writing or sending the package.
        if (!PluginReader.InspectZip(archive).Files.SequenceEqual(included))
            throw new InvalidDataException("Plugin files changed during packaging. Inspect a stable checkout.");
        return archive;
    }

    private static byte[] ReadExactly(Stream input, int length)
    {
        var bytes = new byte[length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1)
            throw new InvalidDataException("Plugin file size changed during packaging.");
        return bytes;
    }
}
