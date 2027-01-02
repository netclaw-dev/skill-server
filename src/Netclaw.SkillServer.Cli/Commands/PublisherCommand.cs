// -----------------------------------------------------------------------
// <copyright file="PublisherCommand.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json;
using Netclaw.SkillServer.Cli.Json;
using Netclaw.SkillServer.Cli.Output;
using Netclaw.SkillServer.Cli.Publishing;

namespace Netclaw.SkillServer.Cli.Commands;

internal sealed class PublisherReport
{
    public string? SubmissionId { get; set; }
    public bool? Created { get; set; }
    public string? Status { get; set; }
    public List<string> Errors { get; } = [];
}

internal static class PublisherCommand
{
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];

    private const string Usage = """
        skillserver publisher submit <publisher-id> <pack-number> <archive.zip> [--output text|json]
        skillserver publisher status <publisher-id> <pack-number> <submission-id> [--output text|json]
        Submit sends the reviewed plugin ZIP (up to 1 MiB) once. It never requests approval or reads.
        Retry explicitly with the same file. Status reads the server's state name for one submission.
        Set SKILLSERVER_PUBLISHER_URL (HTTPS origin, or HTTP on a literal loopback IP) and
        SKILLSERVER_PUBLISHER_TOKEN through trusted configuration only. They are separate from
        SKILLSERVER_URL, SKILLSERVER_API_KEY and the private feed settings.
        """;

    public static async Task<int> ExecuteAsync(ParsedArgs args)
    {
        if (args.Help)
        {
            Console.WriteLine(Usage);
            return 0;
        }

        PublisherReport report;
        try
        {
            var access = PublisherAccess.FromEnvironment();
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            report = await RunAsync(args, new SkillPackClient(access, access.CreateHandler()), deadline.Token);
        }
        catch (InvalidDataException ex)
        {
            report = new PublisherReport();
            report.Errors.Add(ex.Message);
        }

        Print(report, args.OutputFormat == "json");
        return report.Errors.Count == 0 ? 0 : 1;
    }

    /// <summary>Runs one validated command against a client, takes ownership of it and reports the outcome or a fixed error.</summary>
    internal static async Task<PublisherReport> RunAsync(ParsedArgs args, SkillPackClient client, CancellationToken ct)
    {
        var report = new PublisherReport();
        using (client)
        {
            try
            {
                ValidateArguments(args);
                var address = SkillPackAddress.Parse(args.Positional[0], args.Positional[1]);
                if (args.SubCommand == "submit")
                {
                    await using var archive = OpenArchive(args.Positional[2]);
                    var (id, created) = await client.SubmitAsync(address, archive, ct);
                    report.SubmissionId = id.ToString();
                    report.Created = created;
                }
                else
                {
                    var id = SubmissionId.Parse(args.Positional[2]);
                    report.SubmissionId = id.ToString();
                    report.Status = await client.GetStatusAsync(address, id, ct);
                }
            }
            catch (InvalidDataException ex) { report.Errors.Add(ex.Message); }
            catch (HttpRequestException) { report.Errors.Add("Unable to contact the configured publisher origin."); }
            catch (OperationCanceledException) { report.Errors.Add("The request timed out or was canceled."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                report.Errors.Add("Cannot read the archive.");
            }
        }

        return report;
    }

    private static void ValidateArguments(ParsedArgs args)
    {
        if (args.SubCommand is not ("submit" or "status") || args.Positional.Count != 3
            || args.UnknownOption || args.OutputFormat is not (null or "json" or "text")
            || args.Version || args.Verbose || args.Force || args.Yes || args.DryRun || args.VersionOverride != null || args.Commit != null
            || args.Search != null || args.Label != null || args.ExpiresAt != null || args.Skip != null || args.Take != null)
            throw new InvalidDataException(Usage);
        if (args.ServerUrl != null || args.ApiKey != null)
            throw new InvalidDataException("Use trusted environment configuration for the publisher origin and token. Command-line overrides are disabled.");
    }

    // The server still inspects the plugin. Local checks only stop obviously wrong input before it is sent.
    private static FileStream OpenArchive(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidDataException("The archive must be an existing regular file.");

        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget != null || info.Attributes.HasFlag(FileAttributes.Directory))
            throw new InvalidDataException("The archive must be an existing regular file.");

        // A FIFO reports length zero. Checking before open keeps it from blocking the open.
        if (info.Length is 0 or > SkillPackClient.MaxArchiveBytes)
            throw new InvalidDataException("Expected a nonempty ZIP up to 1 MiB.");

        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
        try
        {
            var header = new byte[ZipSignature.Length];
            if (stream.Length is 0 or > SkillPackClient.MaxArchiveBytes)
                throw new InvalidDataException("Expected a nonempty ZIP up to 1 MiB.");
            if (stream.Read(header) != header.Length || !header.AsSpan().SequenceEqual(ZipSignature))
                throw new InvalidDataException("The archive is not a ZIP file.");
            stream.Position = 0;
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void Print(PublisherReport report, bool json)
    {
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(report, CliJsonContext.Default.PublisherReport));
            return;
        }

        if (report.Errors.Count == 0)
        {
            Console.WriteLine(report.Status is null
                ? $"Submission {report.SubmissionId}: {(report.Created == true ? "created" : "already submitted with identical content")}. No approval requested."
                : $"Submission {report.SubmissionId}: {report.Status}");
        }

        foreach (var error in report.Errors)
            ConsoleOutput.WriteError($"Error: {error}");
    }
}
