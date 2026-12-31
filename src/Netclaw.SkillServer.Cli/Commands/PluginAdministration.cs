// -----------------------------------------------------------------------
// <copyright file="PluginAdministration.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Netclaw.SkillClient;
using Netclaw.SkillServer.Cli.Json;
using Netclaw.SkillServer.Cli.Output;

namespace Netclaw.SkillServer.Cli.Commands;

internal sealed record PreviewRequest(string Revision, Dictionary<string, string>? Aliases);
internal sealed record ReviewedPreview(string PluginId, string Revision, long Generation, string ReviewToken,
    bool CanPublish, Dictionary<string, string>? RequestedAliases);
internal sealed record PublishRequest(string Revision, long Generation, string ReviewToken, Dictionary<string, string>? Aliases);
internal sealed record PublicationDecision(long Generation, string? Revision = null);
internal sealed record SourceSubscription(string Repository, string? Branch, string? Tag, string? Commit,
    string? Path, int? IntervalMinutes, bool AutoPublish);
internal sealed record OperatorFailure(int? Status, string[] Errors);

[JsonSerializable(typeof(PreviewRequest))]
[JsonSerializable(typeof(ReviewedPreview))]
[JsonSerializable(typeof(PublishRequest))]
[JsonSerializable(typeof(PublicationDecision))]
[JsonSerializable(typeof(SourceSubscription))]
[JsonSerializable(typeof(OperatorFailure))]
[JsonSerializable(typeof(JsonNode))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, AllowDuplicateProperties = false,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
internal sealed partial class OperatorJson : JsonSerializerContext;

internal static partial class PluginCommand
{
    private static async Task<int> AdministerAsync(ParsedArgs args)
    {
        try
        {
            ValidateOptions(args);
            if (args.DryRun)
                throw new InvalidDataException("Administrative commands do not support --dry-run. Use plugin preview to review a candidate.");
            using var request = OperatorRequest(args, out var preview);
            using var http = CreateOperatorClient();
            using var response = await http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
                return Fail(OperatorError((int)response.StatusCode), (int)response.StatusCode);
            await PrintResponseAsync(args, preview, response);
            return 0;
        }
        catch (InvalidDataException ex) { return Fail(ex.Message); }
        catch (ArgumentException ex) when (ex.ParamName == "pluginId") { return Fail(ex.Message); }
        catch (HttpRequestException) { return Fail("Unable to contact Skill Server. Check SKILLSERVER_URL and connectivity."); }
        catch (OperationCanceledException) { return Fail("Request timed out or was canceled. Check history before retrying."); }
        catch (JsonException) { return Fail("Invalid configuration, preview or response JSON. Publish requires saved plugin preview output."); }
        catch (FormatException) { return Fail("Invalid operator configuration."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Fail("Cannot read the saved preview or operator configuration.");
        }

        int Fail(string error, int? status = null)
        {
            if (args.OutputFormat == "json")
                Console.WriteLine(JsonSerializer.Serialize(new OperatorFailure(status, [error]), OperatorJson.Default.OperatorFailure));
            else
                ConsoleOutput.WriteError($"Error: {error}");
            return 1;
        }
    }

    private static async Task PrintResponseAsync(ParsedArgs args, PreviewRequest? preview, HttpResponseMessage response)
    {
        JsonNode? result = response.StatusCode == HttpStatusCode.NoContent
            ? new JsonObject { ["status"] = (int)response.StatusCode }
            : await response.Content.ReadFromJsonAsync(OperatorJson.Default.JsonNode);
        if (result is not (JsonObject or JsonArray))
            throw new InvalidDataException("Expected a JSON object or list from the operator endpoint.");
        if (preview != null)
        {
            if (result is not JsonObject review || review["pluginId"]?.ToString() != args.Positional[0]
                || review["revision"]?.ToString() != preview.Revision)
                throw new InvalidDataException("The preview does not match the requested plugin and revision.");
            // Effective names alone cannot distinguish inherited aliases from an explicit reset.
            review["requestedAliases"] = JsonSerializer.SerializeToNode(preview.Aliases, OperatorJson.Default.DictionaryStringString);
        }

        var output = result.ToJsonString(args.OutputFormat == "json" ? OperatorJson.Default.Options : CliJsonContext.Default.Options);
        if (response.RequestMessage?.Headers.Authorization?.Parameter is { } key
            && output.Contains(JsonEncodedText.Encode(key).ToString(), StringComparison.Ordinal))
            throw new InvalidDataException("The server response included the operator key. Check the configured destination.");
        Console.WriteLine(output);
    }

    private static HttpRequestMessage OperatorRequest(ParsedArgs args, out PreviewRequest? preview)
    {
        const string sources = "api/v1/plugin-sources";
        preview = null;
        var input = args.Positional;
        if (args.SubCommand == "status" && input.Count == 0)
            return new(HttpMethod.Get, sources);
        if (input.Count == 0)
            throw new InvalidDataException(Usage);

        var id = new PluginSubmission(input[0]).PluginId;
        var plugin = $"api/v1/plugins/{id}";
        var json = OperatorJson.Default;
        switch (args.SubCommand)
        {
            case "list" when input.Count == 1:
                return new(HttpMethod.Get, $"{plugin}/revisions");
            case "history" when input.Count == 1:
                return new(HttpMethod.Get, $"{plugin}/history");
            case "preview" when input.Count == 2:
                preview = new PreviewRequest(Revision(input[1]), Aliases(args));
                return new(HttpMethod.Post, $"{plugin}/preview") { Content = JsonContent.Create(preview, json.PreviewRequest) };
            case "publish" when input.Count == 2:
                return new(HttpMethod.Post, $"{plugin}/publish")
                {
                    Content = JsonContent.Create(ReadReview(id, input[1]), json.PublishRequest)
                };
            case "decline" when input.Count == 2:
            case "withdraw" or "rollback" when input.Count == 1:
                if (!long.TryParse(args.PluginOptions.GetValueOrDefault("--generation"), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var generation))
                    throw new InvalidDataException("Supply --generation with the nonnegative generation from plugin list.");
                var decision = new PublicationDecision(generation, input.Count == 2 ? Revision(input[1]) : null);
                return new(HttpMethod.Post, $"{plugin}/{args.SubCommand}") { Content = JsonContent.Create(decision, json.PublicationDecision) };
            case "subscribe" when input.Count == 2:
                return new(HttpMethod.Put, $"{sources}/{id}") { Content = JsonContent.Create(Subscription(args), json.SourceSubscription) };
            case "sync" or "disable" or "resume" when input.Count == 1:
                return new(HttpMethod.Post, $"{sources}/{id}/{args.SubCommand}");
            default:
                throw new InvalidDataException(Usage);
        }
    }

    private static string Revision(string digest) =>
        digest.Length == 71 && digest.StartsWith("sha256:", StringComparison.Ordinal) && digest[7..].All(char.IsAsciiHexDigit)
            ? digest : throw new InvalidDataException("Expected a revision digest of sha256: followed by 64 hex digits.");

    private static Dictionary<string, string>? Aliases(ParsedArgs args)
    {
        var clear = args.PluginOptions.ContainsKey("--clear-aliases");
        if (clear && args.Aliases.Count != 0)
            throw new InvalidDataException("Choose --alias or --clear-aliases.");
        if (!clear && args.Aliases.Count == 0)
            return null;

        var aliases = new Dictionary<string, string>();
        foreach (var value in args.Aliases)
        {
            if (value.Split('=') is not [var source, var name] || !aliases.TryAdd(source, name))
                throw new InvalidDataException("Use --alias original=name once per original skill.");
        }
        return ValidateAliases(aliases);
    }

    private static Dictionary<string, string>? ValidateAliases(Dictionary<string, string>? aliases)
    {
        static bool Valid(string name) => name is { Length: > 0 and <= 64 } && name[0] != '-' && name[^1] != '-'
            && !name.Contains("--", StringComparison.Ordinal)
            && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

        if (aliases != null && (aliases.Any(a => !Valid(a.Key) || !Valid(a.Value))
            || aliases.Values.Distinct().Count() != aliases.Count))
            throw new InvalidDataException("Use distinct canonical skill names for aliases.");
        return aliases;
    }

    private static PublishRequest ReadReview(string id, string file)
    {
        using var input = File.OpenRead(file);
        var review = JsonSerializer.Deserialize(input, OperatorJson.Default.ReviewedPreview);
        if (review == null || review.PluginId != id || !review.CanPublish || review.Generation < 0
            || string.IsNullOrWhiteSpace(review.ReviewToken) || review.ReviewToken.Any(char.IsControl))
            throw new InvalidDataException("Expected a publishable CLI preview for this plugin. Run plugin preview again.");
        return new PublishRequest(Revision(review.Revision), review.Generation, review.ReviewToken, ValidateAliases(review.RequestedAliases));
    }

    private static SourceSubscription Subscription(ParsedArgs args)
    {
        var repository = args.Positional[1];
        if (repository.Split('/') is not [var owner, var repo] || owner.Length is 0 or > 39 || owner[0] == '-' || owner[^1] == '-'
            || owner.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') || repo.Length is 0 or > 100 || repo is "." or ".."
            || repo.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
            throw new InvalidDataException("Expected a public GitHub repository in owner/repo form.");

        var options = args.PluginOptions;
        var branch = options.GetValueOrDefault("--branch");
        var tag = options.GetValueOrDefault("--tag");
        var commit = args.Commit;
        if (new[] { branch, tag, commit }.Count(v => v != null) != 1
            || (commit != null && (commit.Length != 40 || !commit.All(char.IsAsciiHexDigit))))
            throw new InvalidDataException("Specify exactly one --branch, --tag or --commit (full Git commit ID).");
        if ((branch ?? tag) is { } reference && (reference == "@" || reference.EndsWith('.') || reference.Contains("..")
            || reference.Contains("@{") || reference.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || "~^:?*[\\".Contains(c))
            || reference.Split('/').Any(p => p.Length == 0 || p.StartsWith('.') || p.EndsWith(".lock", StringComparison.Ordinal))))
            throw new InvalidDataException("Expected a valid Git branch or tag name.");

        var path = options.GetValueOrDefault("--path");
        if (path != null && (path.Any(char.IsControl) || path.AsSpan().IndexOfAny("\\:*?\"<>|#") >= 0
            || path.Split('/').Any(p => p is "" or "." or ".." || p != p.Trim())))
            throw new InvalidDataException("Supply a relative plugin directory without empty or traversal segments.");
        int? interval = null;
        if (options.TryGetValue("--interval-minutes", out var minutes))
        {
            if (!int.TryParse(minutes, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value is < 1 or > 525600)
                throw new InvalidDataException("Use 1 to 525600 for --interval-minutes.");
            interval = value;
        }
        return new SourceSubscription(repository, branch, tag, commit, path, interval, options.ContainsKey("--auto-publish"));
    }

    private static string OperatorError(int status) => status switch
    {
        400 => "HTTP 400: Check the plugin ID, revision, aliases and source settings.",
        401 or 403 => $"HTTP {status}: Check the registered operator key and permissions.",
        404 => "HTTP 404: Check plugin registration, source, revision and server support.",
        409 => "HTTP 409: Stale review or conflict. Refresh plugin list and status, resolve conflicts and preview again.",
        429 => "HTTP 429: Rate limited. Check plugin status before retrying.",
        >= 300 and < 400 => $"HTTP {status}: Redirect refused. Configure the trusted server URL directly.",
        _ => $"HTTP {status}: Operator request failed. Check plugin status and history before retrying."
    };
}
