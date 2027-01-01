// -----------------------------------------------------------------------
// <copyright file="InstallFeedCommand.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json;
using Netclaw.SkillServer.Cli.Installation;
using Netclaw.SkillServer.Cli.Output;

namespace Netclaw.SkillServer.Cli.Commands;

internal static class InstallFeedCommand
{
    public static async Task<int> ExecuteAsync(ParsedArgs args)
    {
        if (args.Help)
        {
            Console.WriteLine("Usage: skillserver install <feed-url> [--agent codex|claude-code]...");
            Console.WriteLine("Install a whole Cloudflare v0.2 feed into the current project. The default targets both agents.");
            return 0;
        }

        if (args.UnknownOption || args.ServerUrl is not null || args.ApiKey is not null ||
            args.OutputFormat is not null || args.Force || args.DryRun || args.Positional.Count != 1 ||
            args.ProjectAgents.Any(agent => !ProjectFeed.IsSupportedAgent(agent)) ||
            args.ProjectAgents.Distinct(StringComparer.Ordinal).Count() != args.ProjectAgents.Count)
        {
            ConsoleOutput.WriteError("Usage: skillserver install <feed-url> [--agent codex|claude-code]...");
            return 1;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var ct = timeout.Token;
        try
        {
            var source = FeedCatalog.ParseIndexUrl(args.Positional[0]);
            string[] agents = args.ProjectAgents.Count == 0 ? ["codex", "claude-code"] : args.ProjectAgents.ToArray();
            var project = new ProjectFeed(Directory.GetCurrentDirectory());
            using var writeLock = project.OpenLock();
            if (project.ReadReceipt() is not null)
                throw new InvalidDataException("This project already has a feed receipt.");

            using var feed = new FeedCatalog(source);
            var entries = await feed.ReadAsync(ct);
            if (entries.Count == 0)
                throw new InvalidDataException("The feed does not contain any skills.");

            foreach (var name in entries.Keys)
            {
                ValidateTargetName(name, agents);
                foreach (var agent in agents)
                    project.RequireEmpty(agent, name);
            }

            using var stage = project.CreateStage();
            var installed = new List<InstalledFeedSkill>();
            foreach (var entry in entries.Values.OrderBy(entry => entry.Name, StringComparer.Ordinal))
            {
                var files = await feed.DownloadAsync(entry, ct);
                installed.Add(stage.Add(entry.Name, entry.Version, entry.Digest, files, agents));
            }

            ct.ThrowIfCancellationRequested();
            stage.Commit(new FeedReceipt(ProjectFeed.ReceiptFormat, source.AbsoluteUri, agents, installed.ToArray()));
            ConsoleOutput.WriteSuccess($"Installed {installed.Count} skill(s) into '{project.Root}' for {string.Join(", ", agents)}.");
            return 0;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or HttpRequestException
                                      or JsonException or UnauthorizedAccessException or OperationCanceledException)
        {
            var message = error is OperationCanceledException ? "The feed request timed out." : error.Message;
            ConsoleOutput.WriteError(message);
            return 1;
        }
    }

    public static void ValidateTargetName(string name, string[] agents)
    {
        if (name == "synced" && agents.Contains("claude-code", StringComparer.Ordinal))
            throw new InvalidDataException("Claude Code reserves the skill directory name 'synced'.");
    }
}
