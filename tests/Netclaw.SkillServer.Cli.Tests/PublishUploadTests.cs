// -----------------------------------------------------------------------
// <copyright file="PublishUploadTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------

using System.Net;
using Netclaw.SkillClient;
using Netclaw.SkillServer.Cli.Commands;
using Xunit;

namespace Netclaw.SkillServer.Cli.Tests;

[CollectionDefinition(DisableParallelization = true)]
public sealed class ConsoleCollection;

[Collection(typeof(ConsoleCollection))]
public sealed class PublishUploadTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("skillserver-upload-");

    public void Dispose() => _root.Delete(recursive: true);

    [Theory]
    [InlineData("publish")]
    [InlineData("publish-all")]
    [InlineData("publish-subagent")]
    [InlineData("publish-subagents")]
    public async Task SuspiciousUpload_WarnsOnlyOnStderrAndSucceeds(string command)
    {
        var result = await PublishAsync(command, Response(HttpStatusCode.Created, "suspicious"));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Published", result.Stdout);
        Assert.DoesNotContain("SkillGuard", result.Stdout);
        Assert.Contains("SkillGuard", result.Stderr);
        Assert.Contains("suspicious", result.Stderr);
        Assert.Contains("example@1.0", result.Stderr);
    }

    [Theory]
    [InlineData("publish", HttpStatusCode.UnprocessableEntity, "malicious", "malicious")]
    [InlineData("publish-subagent", HttpStatusCode.UnprocessableEntity, "suspicious", "suspicious")]
    [InlineData("publish", HttpStatusCode.ServiceUnavailable, null, "unavailable")]
    [InlineData("publish-subagent", HttpStatusCode.RequestEntityTooLarge, null, "size limit")]
    public async Task RejectedUpload_IdentifiesFailureAndItem(
        string command, HttpStatusCode status, string? verdict, string reason)
    {
        var result = await PublishAsync(command, Response(status, verdict));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("example@1.0", result.Stderr);
        Assert.Contains(reason, result.Stderr);
        Assert.Equal(status == HttpStatusCode.ServiceUnavailable,
            result.Stderr.Contains("retry later", StringComparison.OrdinalIgnoreCase));
        if (status == HttpStatusCode.UnprocessableEntity)
            Assert.Contains("blocked", result.Stderr);
        Assert.DoesNotContain("Published", result.Stdout);
    }

    [Theory]
    [InlineData("publish-all")]
    [InlineData("publish-subagents")]
    public async Task Batch_ContinuesAfterBlockAndCountsDuplicatesAsSkipped(string command)
    {
        var result = await PublishAsync(command,
            Response(HttpStatusCode.UnprocessableEntity, "malicious"),
            Response(HttpStatusCode.Conflict, "suspicious"),
            Response(HttpStatusCode.Created, "suspicious"));

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("example1@1.0", result.Stderr);
        Assert.Contains("malicious", result.Stderr);
        Assert.DoesNotContain("example2@1.0", result.Stderr);
        Assert.Contains("example3@1.0", result.Stderr);
        Assert.Contains("suspicious", result.Stderr);
        Assert.Contains("1 published, 1 skipped, 1 failed", result.Stdout);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("clean")]
    [InlineData("suspicious-untrusted")]
    public async Task NoKnownWarning_PreservesNormalOutput(string? verdict)
    {
        var result = await PublishAsync("publish", Response(HttpStatusCode.Created, verdict));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> PublishAsync(
        string command, params HttpResponseMessage[] responses)
    {
        for (var i = 1; i <= responses.Length; i++)
        {
            var name = responses.Length == 1 ? "example" : $"example{i}";
            var dir = _root.CreateSubdirectory(name);
            File.WriteAllText(Path.Combine(dir.FullName, "SKILL.md"),
                $"---\nname: {name}\nversion: 1.0\ndescription: Example\n---\n\nExample body.");
        }

        using var http = new HttpClient(new Handler(responses)) { BaseAddress = new Uri("https://example.test/") };
        using var client = new SkillServerClient(http);
        var dirPath = Path.Combine(_root.FullName, "example");
        var path = command switch
        {
            "publish" => dirPath,
            "publish-subagent" => Path.Combine(dirPath, "SKILL.md"),
            _ => _root.FullName
        };
        var args = CliArgsParser.Parse([command, path, "--version", "1.0", "--output", "json"]);
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            var code = command switch
            {
                "publish" => await PublishCommand.ExecuteAsync(args, client),
                "publish-all" => await PublishAllCommand.ExecuteAsync(args, client),
                "publish-subagent" => await PublishSubAgentCommand.ExecuteAsync(args, client),
                "publish-subagents" => await PublishSubAgentsCommand.ExecuteAsync(args, client),
                _ => throw new ArgumentOutOfRangeException(nameof(command))
            };
            Assert.DoesNotContain("untrusted", stdout.ToString());
            Assert.DoesNotContain("untrusted", stderr.ToString());
            return (code, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string? verdict)
    {
        var response = new HttpResponseMessage(status)
        {
            ReasonPhrase = "untrusted",
            Content = new StringContent("""{"name":"example","version":"1.0","message":"untrusted","skillGuardVerdict":"suspicious"}""")
        };
        if (verdict is not null)
            response.Headers.Add("SkillGuard-Verdict", verdict);
        return response;
    }

    private sealed class Handler(HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly Queue<HttpResponseMessage> _responses = new(responses);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(_responses.Dequeue());
    }
}
