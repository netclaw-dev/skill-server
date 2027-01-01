// -----------------------------------------------------------------------
// <copyright file="ProjectFeedCommand.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Text.Json;
using Netclaw.SkillClient;
using Netclaw.SkillServer.Cli.Installation;
using Netclaw.SkillServer.Cli.Output;

namespace Netclaw.SkillServer.Cli.Commands;

internal static class ProjectFeedCommand
{
    private const string InstallUsage = "Usage: skillserver install <feed-url> [--agent codex|claude-code]...";
    private const string UpdateUsage = "Usage: skillserver update [--check] [--include-new]";

    public static async Task<int> ExecuteAsync(ParsedArgs args)
    {
        var install = args.Command == "install";
        var usage = install ? InstallUsage : UpdateUsage;
        if (args.Help)
        {
            Console.WriteLine(usage);
            Console.WriteLine(install
                ? "Install a whole Cloudflare v0.2 feed into the current project. The default targets both agents."
                : "Update managed skills. Use --check to preview and --include-new to add new feed members.");
            return 0;
        }

        if (args.UnknownOption || args.ServerUrl is not null || args.ApiKey is not null ||
            args.OutputFormat is not null || args.Force || args.DryRun ||
            args.Positional.Count != (install ? 1 : 0) ||
            args.ProjectAgents.Any(agent => !ProjectFeed.IsSupportedAgent(agent)) ||
            args.ProjectAgents.Distinct(StringComparer.Ordinal).Count() != args.ProjectAgents.Count)
        {
            ConsoleOutput.WriteError(usage);
            return 1;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        try
        {
            var access = FeedAccess.FromEnvironment();
            var project = new ProjectFeed(Directory.GetCurrentDirectory());
            if (install)
                await InstallAsync(project, args, access, ct);
            else
                await UpdateAsync(project, args, access, ct);
            return 0;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException
                                      or JsonException or UnauthorizedAccessException or OperationCanceledException)
        {
            var message = error switch
            {
                OperationCanceledException => "The feed request timed out.",
                HttpRequestException { StatusCode: { } status } => $"The feed request failed with HTTP {(int)status} ({status}).",
                _ => error.Message
            };
            ConsoleOutput.WriteError(message);
            return 1;
        }
    }

    private static async Task InstallAsync(ProjectFeed project, ParsedArgs args, FeedAccess? access, CancellationToken ct)
    {
        var source = FeedCatalog.ParseIndexUrl(args.Positional[0]);
        string[] agents = args.ProjectAgents.Count == 0 ? ["codex", "claude-code"] : args.ProjectAgents.ToArray();
        using var writeLock = project.OpenLock();
        if (project.ReadReceipt() is { } existing)
        {
            if (existing.Source != source.AbsoluteUri)
                throw new InvalidDataException("This project already tracks a different feed. The CLI supports one feed per project.");
            if (!existing.Agents.ToHashSet(StringComparer.Ordinal).SetEquals(agents))
                throw new InvalidDataException("This feed is already installed with different agent targets. The CLI supports one target selection per project.");
            throw new InvalidDataException("This feed is already installed for those agents. Use 'skillserver update' to refresh it.");
        }

        using var feed = new FeedCatalog(source, access);
        Dictionary<string, RfcSkillEntry> entries;
        try
        {
            entries = await feed.ReadAsync(ct);
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound &&
                                                 !source.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The feed URL returned HTTP 404. If it is a feed base URL, add a trailing slash or supply the full index URL.",
                error);
        }
        if (entries.Count == 0)
            throw new InvalidDataException("The feed does not contain any skills.");

        foreach (var name in entries.Keys)
            CheckNewTarget(project, agents, name);

        using var stage = project.CreateStage();
        var installed = await StageAsync(feed, stage, entries.Values, agents, ct);
        var receipt = new FeedReceipt(ProjectFeed.ReceiptFormat, source.AbsoluteUri, agents, installed);
        ct.ThrowIfCancellationRequested();
        stage.Commit(receipt, new Dictionary<string, InstalledFeedSkill>(StringComparer.Ordinal));
        ConsoleOutput.WriteSuccess($"Installed {installed.Length} skill(s) into '{project.Root}' for {string.Join(", ", agents)}.");
    }

    private static async Task UpdateAsync(ProjectFeed project, ParsedArgs args, FeedAccess? access, CancellationToken ct)
    {
        // An update on a project without a receipt must not create project state.
        var receipt = project.ReadReceipt() ?? throw new InvalidDataException("No project feed install was found.");
        using var writeLock = args.CheckFeedUpdate ? null : project.OpenLock();
        if (writeLock is not null)
            receipt = project.ReadReceipt() ?? throw new InvalidDataException("No project feed install was found.");

        using var feed = new FeedCatalog(FeedCatalog.ParseIndexUrl(receipt.Source), access);
        var entries = await feed.ReadAsync(ct);
        var previous = receipt.Skills.ToDictionary(skill => skill.Name, StringComparer.Ordinal);
        var plan = FeedUpdatePlan.From(entries, previous);
        foreach (var entry in plan.Replacements)
            Console.WriteLine($"Update: {entry.Name}");
        foreach (var entry in plan.Additions)
            Console.WriteLine(args.IncludeNewSkills ? $"Add: {entry.Name}" : $"New in feed: {entry.Name} (use --include-new)");
        foreach (var name in plan.Absent)
            Console.WriteLine($"Absent from feed: {name} (kept locally)");

        foreach (var skill in receipt.Skills)
        {
            foreach (var agent in receipt.Agents)
                project.RequireMatch(agent, skill);
        }

        if (args.IncludeNewSkills)
        {
            foreach (var entry in plan.Additions)
                CheckNewTarget(project, receipt.Agents, entry.Name);
        }

        var changes = args.IncludeNewSkills ? [.. plan.Replacements, .. plan.Additions] : plan.Replacements;
        if (args.CheckFeedUpdate || changes.Length == 0)
        {
            if (changes.Length == 0 && plan.Additions.Length == 0 && plan.Absent.Length == 0)
                Console.WriteLine("The installed skills match the feed receipt.");
            return;
        }

        using var stage = project.CreateStage();
        var installed = await StageAsync(feed, stage, changes, receipt.Agents, ct);
        var current = new Dictionary<string, InstalledFeedSkill>(previous, StringComparer.Ordinal);
        foreach (var skill in installed)
            current[skill.Name] = skill;

        ct.ThrowIfCancellationRequested();
        stage.Commit(receipt with { Skills = current.Values.OrderBy(skill => skill.Name, StringComparer.Ordinal).ToArray() },
            previous);
        ConsoleOutput.WriteSuccess($"Applied {installed.Length} skill change(s) for {string.Join(", ", receipt.Agents)}.");
    }

    private static async Task<InstalledFeedSkill[]> StageAsync(FeedCatalog feed, ProjectFeed.FeedInstallStage stage,
        IEnumerable<RfcSkillEntry> entries, string[] agents, CancellationToken ct)
    {
        var installed = new List<InstalledFeedSkill>();
        foreach (var entry in entries.OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            var files = await feed.DownloadAsync(entry, ct);
            installed.Add(stage.Add(entry.Name, entry.Version, entry.Digest, files, agents));
        }
        return installed.ToArray();
    }

    private static void CheckNewTarget(ProjectFeed project, string[] agents, string name)
    {
        foreach (var agent in agents)
            project.RequireEmpty(agent, name);
    }
}

internal sealed record FeedUpdatePlan(RfcSkillEntry[] Replacements, RfcSkillEntry[] Additions, string[] Absent)
{
    public static FeedUpdatePlan From(
        Dictionary<string, RfcSkillEntry> entries, Dictionary<string, InstalledFeedSkill> previous)
    {
        var replacements = new List<RfcSkillEntry>();
        var additions = new List<RfcSkillEntry>();
        foreach (var entry in entries.Values.OrderBy(entry => entry.Name, StringComparer.Ordinal))
        {
            if (!previous.TryGetValue(entry.Name, out var installed))
                additions.Add(entry);
            else if (installed.Digest != entry.Digest || installed.Version != entry.Version)
                replacements.Add(entry);
        }

        return new FeedUpdatePlan(replacements.ToArray(), additions.ToArray(),
            previous.Keys.Where(name => !entries.ContainsKey(name)).Order(StringComparer.Ordinal).ToArray());
    }
}
