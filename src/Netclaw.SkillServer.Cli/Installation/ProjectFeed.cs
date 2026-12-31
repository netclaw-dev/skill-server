// -----------------------------------------------------------------------
// <copyright file="ProjectFeed.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;
using System.Text.Json;
using Netclaw.SkillServer.Cli.Json;
using Netclaw.SkillServer.Cli.Output;

namespace Netclaw.SkillServer.Cli.Installation;

internal sealed record FeedReceipt(int Format, string Source, string[] Agents, InstalledFeedSkill[] Skills);

internal sealed record InstalledFeedSkill(string Name, string? Version, string Digest, Dictionary<string, string> Files);

internal sealed class ProjectFeed
{
    public const int ReceiptFormat = 1;
    private const int MaxReceiptBytes = 16 * 1024 * 1024;
    private readonly string _root;
    private readonly string _state;
    private readonly string _receipt;

    public ProjectFeed(string currentDirectory)
    {
        // A Git worktree uses a .git file rather than a directory.
        var root = new DirectoryInfo(currentDirectory);
        for (var directory = root; directory is not null; directory = directory.Parent)
        {
            if (Attributes(Path.Combine(directory.FullName, ".git")) is null)
                continue;
            root = directory;
            break;
        }

        _root = root.FullName;
        _state = Path.Combine(_root, ".skillserver");
        _receipt = Path.Combine(_state, "feed.json");
        CheckDirectory(_root);
    }

    public static bool IsSupportedAgent(string value) => value is "codex" or "claude-code";

    public string Root => _root;

    public FileStream OpenLock()
    {
        EnsureDirectory(_state);
        var path = Path.Combine(_state, "feed.lock");
        CheckFile(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    public FeedReceipt? ReadReceipt()
    {
        if (!CheckDirectory(_state) || !CheckFile(_receipt))
            return null;

        using var input = File.OpenRead(_receipt);
        if (input.Length > MaxReceiptBytes)
            throw new InvalidDataException("The project feed receipt exceeds the size limit.");
        return JsonSerializer.Deserialize(input, CliJsonContext.Default.FeedReceipt)
               ?? throw new InvalidDataException("The project feed receipt is empty.");
    }

    public string SkillPath(string agent, string name, bool createParent = false)
    {
        var directory = Path.Combine(_root, agent switch
        {
            "codex" => ".agents",
            "claude-code" => ".claude",
            _ => throw new InvalidDataException("Unknown project agent.")
        });
        var skills = Path.Combine(directory, "skills");
        if (createParent)
        {
            EnsureDirectory(directory);
            EnsureDirectory(skills);
        }
        else if (CheckDirectory(directory))
        {
            CheckDirectory(skills);
        }

        return Path.Combine(skills, name);
    }

    public void RequireEmpty(string agent, string name)
    {
        var destination = SkillPath(agent, name);
        if (Attributes(destination) is not null)
            throw new InvalidDataException($"Conflict for '{name}' in {agent}. The destination already exists.");
    }

    public FeedInstallStage CreateStage() => new(this, Path.Combine(_state, $"stage-{Guid.NewGuid():N}"));

    public void ActivateReceipt(string receiptPath) => File.Move(receiptPath, _receipt, overwrite: true);

    public static FileAttributes? Attributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static bool CheckDirectory(string path) => CheckKind(path, true);

    private static bool CheckFile(string path) => CheckKind(path, false);

    private static bool CheckKind(string path, bool directory)
    {
        if (Attributes(path) is not { } attributes)
            return false;
        if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Device) ||
            attributes.HasFlag(FileAttributes.Directory) != directory)
            throw new InvalidDataException($"Unexpected file type at '{path}'.");
        return true;
    }

    private static void EnsureDirectory(string path)
    {
        if (!CheckDirectory(path))
            Directory.CreateDirectory(path);
    }

    internal sealed class FeedInstallStage : IDisposable
    {
        private const long MaxPayloadBytes = 128 * 1024 * 1024;
        private readonly ProjectFeed _project;
        private readonly string _path;
        private readonly List<(string Agent, string Name, string Path)> _staged = [];
        private long _payloadBytes;
        private bool _retainStage;

        public FeedInstallStage(ProjectFeed project, string path)
        {
            _project = project;
            _path = path;
            Directory.CreateDirectory(path);
        }

        public InstalledFeedSkill Add(
            string name, string? version, string digest, IReadOnlyDictionary<string, byte[]> files, string[] agents)
        {
            _payloadBytes += files.Values.Sum(bytes => (long)bytes.Length);
            if (_payloadBytes > MaxPayloadBytes)
                throw new InvalidDataException("The operation exceeds the 128 MiB skill payload limit.");

            foreach (var agent in agents)
            {
                var destination = Path.Combine(_path, agent, name);
                foreach (var (relativePath, bytes) in files)
                {
                    var filePath = Path.Combine(destination, relativePath.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                    File.WriteAllBytes(filePath, bytes);
                }
                _staged.Add((agent, name, destination));
            }

            return new InstalledFeedSkill(name, version, digest,
                files.ToDictionary(file => file.Key, file => Hash(file.Value), StringComparer.Ordinal));
        }

        public void Commit(FeedReceipt receipt)
        {
            var stagedReceipt = Path.Combine(_path, "feed.json");
            using (var stream = File.Create(stagedReceipt))
            {
                JsonSerializer.Serialize(stream, receipt, CliJsonContext.Default.FeedReceipt);
                if (stream.Length > MaxReceiptBytes)
                    throw new InvalidDataException("The project feed receipt exceeds the size limit.");
            }

            var moved = new Stack<(string Destination, string Staged)>();
            try
            {
                foreach (var (agent, name, source) in _staged)
                {
                    _project.RequireEmpty(agent, name);
                    var destination = _project.SkillPath(agent, name, createParent: true);
                    Directory.Move(source, destination);
                    moved.Push((destination, source));
                }
                _project.ActivateReceipt(stagedReceipt);
            }
            catch
            {
                while (moved.TryPop(out var item))
                {
                    try
                    {
                        Directory.Move(item.Destination, item.Staged);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        _retainStage = true;
                        ConsoleOutput.WriteError($"Could not restore '{item.Destination}'. Review the files at '{_path}'.");
                    }
                }
                throw;
            }
        }

        public void Dispose()
        {
            if (_retainStage)
                return;
            try
            {
                Directory.Delete(_path, recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ConsoleOutput.WriteError($"Could not remove temporary files at '{_path}'.");
            }
        }

        private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
