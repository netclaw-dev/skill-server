// -----------------------------------------------------------------------
// <copyright file="CliArgsParser.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------

namespace Netclaw.SkillServer.Cli;

internal sealed class ParsedArgs
{
    public string Command { get; init; } = "";
    public string SubCommand { get; init; } = "";
    public IReadOnlyList<string> Positional { get; init; } = [];
    public string? ServerUrl { get; init; }
    public string? ApiKey { get; init; }
    public string? OutputFormat { get; init; }
    public bool Verbose { get; init; }
    public bool Help { get; init; }
    public bool Version { get; init; }
    public bool Force { get; init; }
    public bool DryRun { get; init; }
    public bool Yes { get; init; }
    public string? VersionOverride { get; init; }
    public string? Commit { get; init; }
    public IReadOnlyDictionary<string, string> PluginOptions { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public bool UnknownOption { get; init; }
    public IReadOnlyList<string> ProjectAgents { get; init; } = [];
    public bool CheckFeedUpdate { get; init; }
    public bool IncludeNewSkills { get; init; }
    public string? Search { get; init; }
    public int? Skip { get; init; }
    public int? Take { get; init; }
    public string? Label { get; init; }
    public string? ExpiresAt { get; init; }
    public string? Key { get; init; }
    public string? Value { get; init; }
}

internal static class CliArgsParser
{
    public static ParsedArgs Parse(string[] args)
    {
        var positional = new List<string>();
        string? serverUrl = null, apiKey = null, outputFormat = null;
        string? versionOverride = null, search = null, label = null, expiresAt = null;
        string? configKey = null, configValue = null;
        int? skip = null, take = null;
        bool verbose = false, help = false, version = false, force = false, yes = false;

        string? commit = null;
        var pluginOptions = new Dictionary<string, string>();
        var aliases = new List<string>();
        var projectAgents = new List<string>();
        var checkFeedUpdate = false;
        var includeNewSkills = false;
        var malformedOption = false;
        var unknownOption = false;
        var command = "";
        var subCommand = "";

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];

            if (command == "" && !arg.StartsWith('-'))
            {
                command = arg.ToLowerInvariant();
                if (command is "api-key" or "config" or "plugin" or "publisher" && i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                    subCommand = args[++i].ToLowerInvariant();
                continue;
            }

            if (arg.StartsWith('-') &&
                ((command == "install" && arg is not ("--agent" or "--help" or "-h")) ||
                 (command == "update" && arg is not ("--check" or "--include-new" or "--help" or "-h"))))
            {
                unknownOption = true;
                continue;
            }

            switch (arg)
            {
                case "--agent" when command == "install" && i + 1 < args.Length && !args[i + 1].StartsWith('-'):
                    projectAgents.Add(args[++i]);
                    break;
                case "--check" when command == "update":
                    checkFeedUpdate = true;
                    break;
                case "--include-new" when command == "update":
                    includeNewSkills = true;
                    break;
                case "--server-url" when i + 1 < args.Length:
                    serverUrl = args[++i];
                    break;
                case "--api-key" when i + 1 < args.Length:
                    apiKey = args[++i];
                    break;
                case "--output" when i + 1 < args.Length:
                    malformedOption |= outputFormat != null;
                    outputFormat = args[++i].ToLowerInvariant();
                    break;
                case "--version" when command == "":
                    version = true;
                    break;
                case "--version" when (command is "publish" or "verify") &&
                                      (i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)
                                       || args[i + 1] is "-f" or "-v" or "-V" or "-h" or "-y"):
                    // An empty explicit value fails validation instead of falling back to the file version.
                    versionOverride = string.Empty;
                    break;
                case "--version" when i + 1 < args.Length:
                    versionOverride = args[++i];
                    break;
                case "--commit" when command == "plugin" && i + 1 < args.Length && commit is null:
                    commit = args[++i];
                    break;
                case "--alias" when command == "plugin" && subCommand == "preview":
                    if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                        aliases.Add(args[++i]);
                    else
                        unknownOption = true;
                    break;
                case "--clear-aliases" when command == "plugin" && subCommand == "preview":
                case "--auto-publish" when command == "plugin" && subCommand == "subscribe":
                    unknownOption |= !pluginOptions.TryAdd(arg, "");
                    break;
                case "--generation" when command == "plugin" && subCommand is "decline" or "rollback" or "withdraw":
                case "--branch" or "--tag" or "--path" or "--interval-minutes" when command == "plugin" && subCommand == "subscribe":
                    if (i + 1 == args.Length || args[i + 1].StartsWith('-') || string.IsNullOrWhiteSpace(args[i + 1])
                        || !pluginOptions.TryAdd(arg, args[++i]))
                        unknownOption = true;
                    break;
                case "--dry-run":
                    break;
                case "--search" when i + 1 < args.Length:
                    search = args[++i];
                    break;
                case "--skip" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out var s)) skip = s;
                    else malformedOption = true;
                    break;
                case "--take" when i + 1 < args.Length:
                    if (int.TryParse(args[++i], out var t)) take = t;
                    else malformedOption = true;
                    break;
                case "--label" when i + 1 < args.Length:
                    label = args[++i];
                    break;
                case "--expires-at" when i + 1 < args.Length:
                    expiresAt = args[++i];
                    break;
                case "--verbose" or "-v":
                    verbose = true;
                    break;
                case "--help" or "-h":
                    help = true;
                    break;
                case "--force" or "-f":
                    force = true;
                    break;
                case "--yes" or "-y":
                    yes = true;
                    break;
                case "-V":
                    version = true;
                    break;
                default:
                    if (arg.StartsWith('-'))
                        unknownOption = true;
                    else
                    {
                        if (command == "config" && subCommand == "set")
                        {
                            if (configKey is null)
                                configKey = arg;
                            else
                                configValue ??= arg;
                        }
                        else
                        {
                            positional.Add(arg);
                        }
                    }
                    break;
            }
        }

        return new ParsedArgs
        {
            Command = command,
            SubCommand = subCommand,
            Positional = positional,
            ServerUrl = serverUrl,
            ApiKey = apiKey,
            OutputFormat = outputFormat,
            Verbose = verbose,
            Help = help,
            Version = version,
            Force = force,
            // A malformed option can consume the next token. Never let it turn a preview into a write.
            DryRun = args.Contains("--dry-run"),
            Yes = yes,
            VersionOverride = versionOverride,
            Commit = commit,
            PluginOptions = pluginOptions,
            Aliases = aliases,
            ProjectAgents = projectAgents,
            CheckFeedUpdate = checkFeedUpdate,
            IncludeNewSkills = includeNewSkills,
            UnknownOption = unknownOption || (malformedOption && (command == "publisher" || command == "plugin" && subCommand is not ("inspect" or "package" or "submit"))),
            Search = search,
            Skip = skip,
            Take = take,
            Label = label,
            ExpiresAt = expiresAt,
            Key = configKey,
            Value = configValue
        };
    }
}
