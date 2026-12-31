// -----------------------------------------------------------------------
// <copyright file="PluginAdministrationTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Netclaw.SkillServer.Cli.Tests;

public sealed partial class ProgramDispatchTests
{
    private static readonly string Revision = "sha256:" + new string('a', 64);

    private async Task<CliResult> OperatorAsync(string[] args, string route, string? body, string reply, int status = 200)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = CreateServer();
        var requests = new List<(string Route, string Auth, string Body)>();
        server.Run(async context =>
        {
            var request = context.Request;
            using var reader = new StreamReader(request.Body);
            Assert.True(request.Path.StartsWithSegments("/registry/api/v1", out var path));
            requests.Add(($"{request.Method} {path}{request.QueryString}", request.Headers.Authorization.ToString(),
                await reader.ReadToEndAsync(context.RequestAborted)));
            context.Response.StatusCode = status;
            if (status == 307 && requests.Count == 1)
                context.Response.Headers.Location = "/other";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(reply, context.RequestAborted);
        });
        await server.StartAsync(ct);
        var result = await RunCliAsync(["plugin", .. args, "-v"], ct, server.Urls.Single() + "/registry", Key);
        Assert.DoesNotContain(Key, result.StdOut + result.StdErr);
        var sent = Assert.Single(requests);
        Assert.Equal(route, sent.Route);
        Assert.Equal($"Bearer {Key}", sent.Auth);
        if (body == null)
            Assert.Empty(sent.Body);
        else
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(body), JsonNode.Parse(sent.Body)), sent.Body);
        return result;
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("--clear-aliases", ""","aliases":{}""")]
    [InlineData("--alias review=team-review --alias docs=team-docs", ""","aliases":{"review":"team-review","docs":"team-docs"}""")]
    public async Task Publish_replays_exact_preview_without_putting_review_token_in_arguments(string options, string aliases)
    {
        var preview = await OperatorAsync(["preview", "demo", Revision, .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries), "--output", "json"],
            "POST /plugins/demo/preview", $$"""{"revision":"{{Revision}}"{{aliases}}}""",
            $$"""
            {"pluginId":"demo","revision":"{{Revision}}","generation":0,"reviewToken":"opaque","canPublish":true,
             "changes":[{"name":"review","change":"added","verdict":"suspicious"}],"warnings":["check links"]}
            """);
        Assert.Equal(0, preview.ExitCode);
        Assert.Contains("suspicious", preview.StdOut);
        Assert.Contains("check links", preview.StdOut);
        var file = Path.Combine(_tempDir, "review.json");
        await File.WriteAllTextAsync(file, preview.StdOut, TestContext.Current.CancellationToken);
        var publish = await OperatorAsync(["publish", "demo", file], "POST /plugins/demo/publish",
            $$"""{"revision":"{{Revision}}","generation":0,"reviewToken":"opaque"{{aliases}}}""",
            $$"""{"pluginId":"demo","generation":1,"activeRevision":"{{Revision}}","paused":false}""");
        Assert.Equal(0, publish.ExitCode);
        Assert.Contains(Revision, publish.StdOut);
    }

    [Theory]
    [InlineData("list demo", "GET /plugins/demo/revisions", null)]
    [InlineData("history demo", "GET /plugins/demo/history", null)]
    [InlineData("rollback demo --generation 2", "POST /plugins/demo/rollback", """{"generation":2}""")]
    [InlineData("withdraw demo --generation 3", "POST /plugins/demo/withdraw", """{"generation":3}""")]
    [InlineData("status", "GET /plugin-sources", null)]
    [InlineData("sync demo", "POST /plugin-sources/demo/sync", null)]
    [InlineData("disable demo", "POST /plugin-sources/demo/disable", null)]
    [InlineData("resume demo", "POST /plugin-sources/demo/resume", null)]
    [InlineData("subscribe demo team/repo --branch feature/main --path plugins/demo", "PUT /plugin-sources/demo",
        """{"repository":"team/repo","branch":"feature/main","path":"plugins/demo","autoPublish":false}""")]
    [InlineData("subscribe demo team/repo --tag v1 --interval-minutes 60", "PUT /plugin-sources/demo",
        """{"repository":"team/repo","tag":"v1","intervalMinutes":60,"autoPublish":false}""")]
    [InlineData("subscribe demo team/repo --commit " + Commit + " --auto-publish", "PUT /plugin-sources/demo",
        "{\"repository\":\"team/repo\",\"commit\":\"" + Commit + "\",\"autoPublish\":true}")]
    public async Task Operator_commands_use_private_routes_and_explicit_policy(string args, string route, string? body)
    {
        const string response = """{"pluginId":"demo","paused":true}""";
        var result = await OperatorAsync([.. args.Split(' '), "--output", "json"], route, body, response);
        Assert.Equal(0, result.ExitCode);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(response), JsonNode.Parse(result.StdOut)));
    }

    [Theory]
    [InlineData(409, "json")]
    [InlineData(307, "text")]
    [InlineData(403, "json")]
    [InlineData(200, "text")]
    public async Task Decline_rejects_http_failure_or_reflected_key_without_retry_or_redirect(int status, string format)
    {
        var result = await OperatorAsync(["decline", "demo", Revision, "--generation", "7", "--output", format],
            "POST /plugins/demo/decline", $$"""{"revision":"{{Revision}}","generation":7}""",
            $$"""{"error":"failed","message":"{{Key}}"}""", status);
        Assert.NotEqual(0, result.ExitCode);
        if (format == "json")
        {
            var error = JsonNode.Parse(result.StdOut)!;
            Assert.Equal(status, error["status"]!.GetValue<int>());
            if (status == 409)
                Assert.Contains("preview", error["errors"]![0]!.GetValue<string>());
        }
        else if (status != 200)
            Assert.Contains($"HTTP {status}", result.StdErr);
    }

    [Fact]
    public async Task Invalid_operator_arguments_and_blocked_reviews_never_contact_the_server()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = CreateServer();
        var requests = 0;
        server.Run(_ => { requests++; return Task.CompletedTask; });
        await server.StartAsync(ct);
        var url = server.Urls.Single();
        Assert.NotEqual(0, (await RunCliAsync(["plugin", "list", "demo"], ct, url)).ExitCode);
        foreach (var input in new[]
        {
            "status --api-key ignored", "sync demo --server-url " + url, "history ../demo", "disable demo --dry-run",
            "resume demo --skip bad", "withdraw demo --generation 2 --generation 3", "rollback demo --generation -1",
            "decline demo " + Revision, "preview demo sha256:abc", $"preview demo {Revision} --alias a=b --alias a=c",
            $"preview demo {Revision} --clear-aliases --alias a=b", "subscribe demo owner/repo --branch main --tag v1",
            "subscribe demo owner/repo --commit abcdef0", "subscribe demo owner/repo --tag v1 --path ../other",
            "subscribe demo https://github.com/owner/repo --branch main", "subscribe demo owner/repo --branch --auto-publish",
            "subscribe demo owner/repo --branch main --interval-minutes 0", "sync demo --auto-publish"
        })
        {
            var result = await RunCliAsync(["plugin", .. input.Split(' '), "--output", "json"], ct, url, Key);
            Assert.NotEqual(0, result.ExitCode);
            Assert.NotEmpty(JsonNode.Parse(result.StdOut)!["errors"]!.AsArray());
        }
        var file = Path.Combine(_tempDir, "review.json");
        foreach (var fields in new[]
        {
            ""","pluginId":"demo","generation":2,"canPublish":false""",
            ""","pluginId":"other","generation":2,"canPublish":true""",
            ""","pluginId":"demo","canPublish":true""",
            ""","pluginId":"demo","generation":1,"generation":2,"canPublish":true"""
        })
        {
            await File.WriteAllTextAsync(file, $$"""
                {"revision":"{{Revision}}","reviewToken":"opaque","requestedAliases":null{{fields}}}
                """, ct);
            Assert.NotEqual(0, (await RunCliAsync(["plugin", "publish", "demo", file], ct, url, Key)).ExitCode);
        }
        Assert.Equal(0, requests);
    }
}
