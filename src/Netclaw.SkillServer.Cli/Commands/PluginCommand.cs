// -----------------------------------------------------------------------
// <copyright file="PluginCommand.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Netclaw.AgentPlugins;
using Netclaw.SkillClient;
using Netclaw.SkillServer.Cli.Config;
using Netclaw.SkillServer.Cli.Json;
using Netclaw.SkillServer.Cli.Output;
using Netclaw.SkillServer.Cli.Publishing;

namespace Netclaw.SkillServer.Cli.Commands;

internal sealed class PluginReport
{
    public string? Manifest { get; init; }
    public string? Name { get; init; }
    public string? Version { get; init; }
    public IReadOnlyList<PluginSkill> Skills { get; init; } = [];
    public string[] References { get; init; } = [];
    public string[] Excluded { get; init; } = [];
    public string[] Warnings { get; init; } = [];
    public List<string> Errors { get; } = [];
    public string? PluginId { get; set; }
    public string? Digest { get; set; }
    public string? Revision { get; set; }
    public string? Status { get; set; }
    public bool? RequiresReview { get; set; }
    public bool DryRun { get; init; }

    public static PluginReport From(PluginInspection inspection, bool archive, bool dryRun)
    {
        var excluded = inspection.Files.Where(f => f.Kind == PluginFileKind.Excluded).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var report = new PluginReport
        {
            Manifest = inspection.Files.Single(f => f.Kind == PluginFileKind.Manifest).Path,
            Name = inspection.Name,
            Version = inspection.Version,
            Skills = inspection.Skills,
            References = inspection.Files.Where(f => f.Kind == PluginFileKind.Reference).Select(f => f.Path).ToArray(),
            Excluded = excluded.Order(StringComparer.Ordinal).ToArray(),
            Warnings = inspection.Diagnostics.Where(d => d.Kind == PluginDiagnosticKind.Review && !excluded.Contains(d.Path))
                .Select(d => $"{d.Path}: {d.Message}").ToArray(),
            DryRun = dryRun
        };
        foreach (var issue in inspection.Diagnostics.Where(d => d.Kind == PluginDiagnosticKind.InvalidSkill))
            report.Errors.Add($"{issue.Path}: {issue.Message}");
        if (inspection.Skills.Count == 0)
            report.Errors.Add("The plugin must contain at least one valid skill.");
        if (archive && report.Excluded.Length > 0)
            report.Errors.Add("ZIP contains excluded files. Package the plugin directory first.");
        // A Codex manifest can select an additional root outside skills/.
        if (inspection.Skills.Any(s => s.Path.Split('/').Any(IsPrivateDirectory)))
            report.Errors.Add("Skills cannot be packaged from Git, workflow or environment directories.");
        return report;
    }

    private static bool IsPrivateDirectory(string name) =>
        name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(".github", StringComparison.OrdinalIgnoreCase) ||
        name.Equals(".env", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase);
}

internal static class PluginCommand
{
    private const string Usage = """
        skillserver plugin inspect <directory|zip> [--output text|json]
        skillserver plugin package <directory> <new.zip> [--output text|json]
        skillserver plugin submit <plugin-id> <directory|zip> [--commit <hex>] [--dry-run] [--output text|json]
        Submit stages one revision for review using the configured URL and API key. No publication.
        """;

    public static async Task<int> ExecuteAsync(ParsedArgs args)
    {
        if (args.Help)
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var report = new PluginReport();
        try
        {
            var submit = args.SubCommand == "submit";
            var package = args.SubCommand == "package";
            if ((!submit && !package && args.SubCommand != "inspect")
                || args.Positional.Count != (package || submit ? 2 : 1)
                || args.UnknownOption || args.OutputFormat is not (null or "json" or "text")
                || args.Force || args.Yes || args.VersionOverride != null || args.Search != null
                || args.Label != null || args.ExpiresAt != null || args.Skip != null || args.Take != null
                || (!submit && args.Commit != null))
                throw new InvalidDataException(Usage);
            if (args.ServerUrl != null || args.ApiKey != null)
                throw new InvalidDataException("Use trusted configuration for the plugin destination and credentials. Command-line overrides are disabled.");

            var source = args.Positional[submit ? 1 : 0];
            var directory = Directory.Exists(source);
            if (package && !directory)
                throw new InvalidDataException("Package expects a plugin directory.");
            if (!directory && !File.Exists(source))
                throw new InvalidDataException("Plugin source does not exist or cannot be read.");
            var archive = directory ? null : PluginPackage.ReadArchive(source);
            var inspection = archive == null ? PluginReader.InspectDirectory(source) : PluginReader.InspectZip(archive);
            report = PluginReport.From(inspection, archive != null, args.DryRun);
            if (report.Errors.Count == 0 && (submit || package || archive != null))
            {
                archive ??= PluginPackage.Create(source, inspection);
                report.Digest = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(archive))}";
                if (package && !args.DryRun)
                {
                    if (File.Exists(args.Positional[1]))
                        throw new InvalidDataException("Package output already exists. Choose a new path.");
                    using var output = new FileStream(args.Positional[1], FileMode.CreateNew, FileAccess.Write);
                    output.Write(archive);
                }
                if (submit)
                {
                    var submission = new PluginSubmission(args.Positional[0], args.Commit);
                    report.PluginId = submission.PluginId;
                    if (!args.DryRun)
                    {
                        var receipt = await SubmitAsync(submission, archive);
                        report.Revision = receipt.Revision;
                        report.Status = receipt.Status;
                        report.RequiresReview = receipt.RequiresReview;
                    }
                }
            }
        }
        catch (InvalidDataException ex) { report.Errors.Add(ex.Message); }
        catch (ArgumentException ex) when (ex.ParamName is "pluginId" or "commit") { report.Errors.Add(ex.Message); }
        catch (HttpRequestException ex)
        {
            report.Errors.Add(ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized => "HTTP 401: Check operator authentication.",
                HttpStatusCode.Forbidden => "HTTP 403: Submission is disabled or access was denied.",
                HttpStatusCode.NotFound => "HTTP 404: Plugin ID unknown or server lacks plugin support.",
                { } code => $"Plugin submission failed (HTTP {(int)code}).",
                null => "Unable to contact the configured server."
            });
        }
        catch (OperationCanceledException) { report.Errors.Add("Plugin submission timed out or was canceled."); }
        catch (JsonException) { report.Errors.Add("Invalid CLI configuration or plugin receipt JSON."); }
        catch (FormatException) { report.Errors.Add("Invalid plugin submission configuration."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            report.Errors.Add("Cannot read plugin source or configuration, or write the output file.");
        }

        Print(report, args.OutputFormat == "json");
        return report.Errors.Count == 0 ? 0 : 1;
    }

    private static async Task<PluginRevisionResponse> SubmitAsync(PluginSubmission submission, byte[] archive)
    {
        var config = new ConfigResolver().Resolve();
        if (!config.HasApiKey)
            throw new InvalidDataException("Plugin submission requires authentication. Configure SKILLSERVER_API_KEY.");
        if (!Uri.TryCreate(config.ServerUrl?.TrimEnd('/') + "/", UriKind.Absolute, out var url)
            || (url.Scheme != "https" && !(url.Scheme == "http" && url.IsLoopback))
            || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
            throw new InvalidDataException("Configure SKILLSERVER_URL with a trusted HTTPS base URL or HTTP loopback address.");

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = url };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
        using var client = new SkillServerClient(http);
        return await client.SubmitPluginRevisionAsync(submission, archive);
    }

    private static void Print(PluginReport report, bool json)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, CliJsonContext.Default.PluginReport));
            return;
        }

        if (report.Manifest != null)
        {
            var version = report.Version == null ? "undeclared" : JsonSerializer.Serialize(report.Version, CliJsonContext.Default.String);
            Console.WriteLine($"{report.Manifest}: {report.Name} (version {version})");
        }
        foreach (var skill in report.Skills)
            Console.WriteLine($"Skill: {skill.Name} ({skill.Path})");
        foreach (var path in report.References)
            Console.WriteLine($"Reference: {path}");
        foreach (var path in report.Excluded)
            Console.WriteLine($"Excluded: {path}");
        foreach (var warning in report.Warnings)
            ConsoleOutput.WriteWarning($"Warning: {warning}");
        if (report.Digest != null)
            Console.WriteLine($"Digest: {report.Digest}");
        if (report.DryRun)
            Console.WriteLine("Dry run. No file written or revision submitted.");
        if (report.Revision != null)
            Console.WriteLine($"{report.PluginId} revision {report.Revision}: {report.Status}, requires review: {report.RequiresReview}. No publication requested.");
        foreach (var error in report.Errors)
            ConsoleOutput.WriteError($"Error: {error}");
    }
}
