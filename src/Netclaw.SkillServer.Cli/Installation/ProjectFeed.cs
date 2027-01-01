// -----------------------------------------------------------------------
// <copyright file="ProjectFeed.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;
using System.Text.Json;
using Netclaw.AgentPlugins;
using Netclaw.SkillServer.Cli.Json;
using Netclaw.SkillServer.Cli.Output;

namespace Netclaw.SkillServer.Cli.Installation;

internal sealed record FeedReceipt(int Format, string Source, string[] Agents, InstalledFeedSkill[] Skills);

internal sealed record InstalledFeedSkill(string Name, string? Version, string Digest, Dictionary<string, string> Files);

internal sealed class ProjectFeed
{
    public const int ReceiptFormat = 1;
    private const int MaxSkillFileBytes = 4 * 1024 * 1024;
    private const int MaxReceiptBytes = 16 * 1024 * 1024;
    private readonly string _root;
    private readonly string _state;
    private readonly string _receipt;

    public ProjectFeed(string currentDirectory)
    {
        var root = new DirectoryInfo(currentDirectory);
        for (var directory = root; directory is not null; directory = directory.Parent)
        {
            if (!HasGitMetadata(directory.FullName))
                continue;
            root = directory;
            break;
        }

        _root = root.FullName;
        _state = Path.Combine(_root, ".skillserver");
        _receipt = Path.Combine(_state, "feed.json");
        CheckDirectory(_root);
    }

    private static bool HasGitMetadata(string directory)
    {
        var marker = Path.Combine(directory, ".git");
        if (Attributes(marker) is not { } attributes || attributes.HasFlag(FileAttributes.ReparsePoint) ||
            attributes.HasFlag(FileAttributes.Device))
            return false;

        if (attributes.HasFlag(FileAttributes.Directory))
            return IsGitDirectory(marker);

        // Linked worktrees use a small gitdir pointer. Empty markers and other
        // files do not give an ancestor authority over the project path.
        if (new FileInfo(marker).Length is <= 0 or > 4096)
            return false;
        const string prefix = "gitdir: ";
        var contents = File.ReadAllText(marker).TrimEnd();
        if (!contents.StartsWith(prefix, StringComparison.Ordinal) ||
            contents.AsSpan(prefix.Length).ContainsAny('\r', '\n', '\0'))
            return false;

        try
        {
            return IsGitDirectory(Path.GetFullPath(contents[prefix.Length..], directory));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool IsGitDirectory(string path) =>
        File.Exists(Path.Combine(path, "HEAD")) &&
        (Directory.Exists(Path.Combine(path, "objects")) || File.Exists(Path.Combine(path, "commondir")));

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
        var receipt = JsonSerializer.Deserialize(input, CliJsonContext.Default.FeedReceipt);
        if (receipt is not { Format: ReceiptFormat, Source.Length: > 0, Agents.Length: > 0, Skills.Length: > 0 } ||
            receipt.Agents.Any(agent => !IsSupportedAgent(agent)) ||
            receipt.Agents.Distinct(StringComparer.Ordinal).Count() != receipt.Agents.Length ||
            FeedCatalog.ParseIndexUrl(receipt.Source).AbsoluteUri != receipt.Source)
            throw new InvalidDataException("Invalid project feed receipt.");

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var skill in receipt.Skills)
        {
            if (skill is null || !SkillArtifact.IsValidName(skill.Name) || !names.Add(skill.Name) ||
                !DigestText.IsArtifactDigest(skill.Digest) || skill.Files is null ||
                !skill.Files.ContainsKey("SKILL.md") || skill.Files.Values.Any(hash => !DigestText.IsFileDigest(hash)))
                throw new InvalidDataException("Invalid skill inventory in the project feed receipt.");
        }

        return receipt;
    }

    public string SkillPath(string agent, string name, bool createParent = false)
    {
        if (!SkillArtifact.IsValidName(name) || (agent == "claude-code" && name == "synced"))
            throw new InvalidDataException("The skill name cannot be used for this agent.");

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

    public void RequireMatch(string agent, InstalledFeedSkill skill)
    {
        var destination = SkillPath(agent, skill.Name);
        if (!CheckDirectory(destination) || !FilesMatch(destination, skill.Files))
            throw new InvalidDataException($"Conflict for '{skill.Name}' in {agent}. The installed files are missing or modified.");
    }

    private static bool FilesMatch(string root, Dictionary<string, string> hashes)
    {
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in hashes.Keys)
        {
            for (var split = file.LastIndexOf('/'); split >= 0; split = file.AsSpan(0, split).LastIndexOf('/'))
                directories.Add(file[..split]);
        }

        var pending = new Stack<string>();
        pending.Push(root);
        var matched = 0;
        while (pending.TryPop(out var directory))
        {
            foreach (var child in Directory.EnumerateFileSystemEntries(directory))
            {
                var relative = Path.GetRelativePath(root, child).Replace(Path.DirectorySeparatorChar, '/');
                if (Attributes(child) is not { } attributes ||
                    attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Device))
                    return false;

                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    if (!directories.Contains(relative))
                        return false;
                    pending.Push(child);
                    continue;
                }

                if (!hashes.TryGetValue(relative, out var expected))
                    return false;
                using var input = File.OpenRead(child);
                if (input.Length > MaxSkillFileBytes || Convert.ToHexStringLower(SHA256.HashData(input)) != expected)
                    return false;
                matched++;
            }
        }

        return matched == hashes.Count;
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

        public void Commit(FeedReceipt receipt, IReadOnlyDictionary<string, InstalledFeedSkill> previous)
        {
            var stagedReceipt = Path.Combine(_path, "feed.json");
            using (var stream = File.Create(stagedReceipt))
            {
                JsonSerializer.Serialize(stream, receipt, CliJsonContext.Default.FeedReceipt);
                if (stream.Length > MaxReceiptBytes)
                    throw new InvalidDataException("The project feed receipt exceeds the size limit.");
            }

            var movesToUndo = new Stack<(string From, string To)>();
            try
            {
                foreach (var (agent, name, source) in _staged)
                {
                    var destination = _project.SkillPath(agent, name, createParent: true);
                    if (previous.TryGetValue(name, out var original))
                    {
                        _project.RequireMatch(agent, original);
                        var backup = Path.Combine(_path, "previous", agent, name);
                        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                        Directory.Move(destination, backup);
                        movesToUndo.Push((backup, destination));
                    }
                    else
                    {
                        _project.RequireEmpty(agent, name);
                    }

                    Directory.Move(source, destination);
                    movesToUndo.Push((destination, source));
                }
                _project.ActivateReceipt(stagedReceipt);
            }
            catch
            {
                while (movesToUndo.TryPop(out var move))
                {
                    try
                    {
                        Directory.Move(move.From, move.To);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        _retainStage = true;
                        ConsoleOutput.WriteError($"Could not restore '{move.To}'. Review the files at '{_path}'.");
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
