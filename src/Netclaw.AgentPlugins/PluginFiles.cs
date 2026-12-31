// -----------------------------------------------------------------------
// <copyright file="PluginFiles.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;

namespace Netclaw.AgentPlugins;

internal static class PluginPath
{
    public static void Validate(string path)
    {
        if (path.Length is 0 or > 512 || path.Any(char.IsControl) ||
            path.AsSpan().IndexOfAny("\\:*?\"<>|") >= 0 || !path.IsNormalized(NormalizationForm.FormC))
            throw new InvalidDataException("Unsafe or non-portable package path.");

        var parts = path.Split('/');
        if (parts.Length > 32)
            throw new InvalidDataException("Package path exceeds the depth limit.");

        foreach (var part in parts)
        {
            if (part.Length is 0 or > 255 || part[^1] is '.' or ' ' || IsDevice(part))
                throw new InvalidDataException("Unsafe package path segment.");
        }
    }

    private static bool IsDevice(string segment)
    {
        var stem = segment.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && "0123456789¹²³".Contains(stem[3]));
    }
}

// All sources must agree on the meaning of every path, including implicit parent directories.
internal sealed class PluginFiles
{
    internal const int MaxEntries = 4096;
    internal const int MaxFileBytes = 4 * 1024 * 1024;
    internal const int MaxTotalBytes = 32 * 1024 * 1024;

    private readonly HashSet<string> _explicit = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private int _remaining = MaxTotalBytes;

    public IReadOnlyDictionary<string, byte[]> Contents => _files;

    public void AddDirectory(string path) => Register(path, directory: true);

    public void AddFile(string path, Stream contents, long declaredLength)
    {
        Register(path, directory: false);
        if (declaredLength is < 0 or > MaxFileBytes || declaredLength > _remaining)
            throw new InvalidDataException("Plugin exceeds the per-file or total byte limit.");

        var buffer = new byte[(int)declaredLength];
        try
        {
            contents.ReadExactly(buffer);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("Incomplete plugin file.", ex);
        }

        if (contents.ReadByte() != -1)
            throw new InvalidDataException("Plugin file exceeds its declared size.");

        _remaining -= buffer.Length;
        _files.Add(path, buffer);
    }

    private void Register(string path, bool directory)
    {
        PluginPath.Validate(path);
        if (_explicit.Count >= MaxEntries || !_explicit.Add(path))
            throw new InvalidDataException("Too many entries or duplicate paths in the plugin.");

        if (directory)
            RegisterDirectory(path);
        else if (_directories.ContainsKey(path))
            throw new InvalidDataException("A plugin entry is both a file and a directory.");

        for (var i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
            RegisterDirectory(path[..i]);
    }

    private void RegisterDirectory(string path)
    {
        if (_directories.TryGetValue(path, out var existing))
        {
            if (!string.Equals(path, existing, StringComparison.Ordinal))
                throw new InvalidDataException("Ambiguous directory casing.");
            return;
        }
        if (_explicit.TryGetValue(path, out var registered) && _files.ContainsKey(registered))
            throw new InvalidDataException("Ambiguous package path.");
        _directories.Add(path, path);
    }

    public static PluginFiles FromFiles(IReadOnlyDictionary<string, byte[]> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var files = new PluginFiles();
        foreach (var (path, bytes) in source)
        {
            if (path is null || bytes is null)
                throw new InvalidDataException("Expected a plugin path and file contents.");
            using var input = new MemoryStream(bytes, writable: false);
            files.AddFile(path, input, bytes.Length);
        }
        return files;
    }

    public static PluginFiles FromDirectory(string directory)
    {
        var root = new DirectoryInfo(directory);
        if (!root.Exists)
            throw new DirectoryNotFoundException(root.FullName);
        if (root.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("The plugin root cannot be a link.");
        var files = new PluginFiles();
        files.Visit(root, "");
        return files;
    }

    private void Visit(DirectoryInfo directory, string prefix)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            // A local checkout may store the entire Git object database here.
            if (prefix.Length == 0 && entry.Name.Equals(".git", StringComparison.OrdinalIgnoreCase))
                continue;

            var path = prefix + entry.Name;
            if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                throw new InvalidDataException("Plugin directories cannot contain links or devices.");

            if (entry is DirectoryInfo child)
            {
                AddDirectory(path);
                Visit(child, path + "/");
            }
            else
            {
                var file = (FileInfo)entry;
                using Stream input = file.Length == 0 ? Stream.Null : file.OpenRead();
                AddFile(path, input, file.Length);
            }
        }
    }
}
