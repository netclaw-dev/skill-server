// -----------------------------------------------------------------------
// <copyright file="ProgramDispatchTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------

using System.Diagnostics;
using Netclaw.SkillServer.Cli.Commands;
using Xunit;

namespace Netclaw.SkillServer.Cli.Tests;

public sealed partial class ProgramDispatchTests : IDisposable
{
    private readonly string _tempDir;

    public ProgramDispatchTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"skill-dispatch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("version: 1.0.0\n")]
    public async Task Publish_UsesExplicitVersionWithOrWithoutEmbeddedVersion(string embedded)
    {
        var ct = TestContext.Current.CancellationToken;
        var skillDir = Path.Combine(_tempDir, "example-skill");
        Directory.CreateDirectory(skillDir);
        var file = Path.Combine(skillDir, "SKILL.md");
        var content = $"---\nname: example-skill\n{embedded}description: A skill.\n---\n\n# Example\n\nBody.";
        await File.WriteAllTextAsync(file, content, ct);

        var result = await RunCliAsync(["publish", skillDir, "--version", "2.0.0-rc.1", "--dry-run",
            "--server-url", "http://127.0.0.1:1", "--api-key", "offline-fixture"], ct);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("example-skill@2.0.0-rc.1", result.StdErr);
        Assert.Equal(content, await File.ReadAllTextAsync(file, ct));
    }

    [Fact]
    public async Task Lint_DoesNotRequireServerUrl()
    {
        var ct = TestContext.Current.CancellationToken;
        var skillDir = Path.Combine(_tempDir, "example-skill");
        Directory.CreateDirectory(skillDir);
        await File.WriteAllTextAsync(Path.Combine(skillDir, "SKILL.md"),
            "---\nname: example-skill\nversion: 1.0.0\ndescription: A skill.\n---\n\n# Example\n\nBody.",
            ct);

        var result = await RunCliAsync(["lint", _tempDir], ct);

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("Server URL not configured", result.StdErr);
        Assert.DoesNotContain("Server URL not configured", result.StdOut);
    }

    [Fact]
    public async Task LintSubAgent_DoesNotRequireServerUrl()
    {
        var ct = TestContext.Current.CancellationToken;
        var agentPath = Path.Combine(_tempDir, "support-agent.md");
        await File.WriteAllTextAsync(agentPath, """
            ---
            name: support-agent
            description: Diagnose support issues.
            ---

            You are a support diagnostician.
            """, ct);

        var result = await RunCliAsync(["lint", "subagent", agentPath], ct);

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("Server URL not configured", result.StdErr);
        Assert.DoesNotContain("Server URL not configured", result.StdOut);
    }

    [Fact]
    public async Task LintSubAgents_DoesNotRequireServerUrl()
    {
        var ct = TestContext.Current.CancellationToken;
        var agentPath = Path.Combine(_tempDir, "support-agent.md");
        await File.WriteAllTextAsync(agentPath, """
            ---
            name: support-agent
            description: Diagnose support issues.
            ---

            You are a support diagnostician.
            """, ct);

        var result = await RunCliAsync(["lint", "subagents", _tempDir], ct);

        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("Server URL not configured", result.StdErr);
        Assert.DoesNotContain("Server URL not configured", result.StdOut);
    }

    [Fact]
    public async Task List_RequiresServerUrl()
    {
        var ct = TestContext.Current.CancellationToken;

        var result = await RunCliAsync(["list"], ct);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Server URL not configured", result.StdErr);
    }

    [Fact]
    public async Task ListSubAgents_RequiresServerUrl()
    {
        var ct = TestContext.Current.CancellationToken;

        var result = await RunCliAsync(["list-subagents"], ct);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Server URL not configured", result.StdErr);
    }

    [Fact]
    public async Task ListSubAgents_DoesNotRequireApiKey()
    {
        var ct = TestContext.Current.CancellationToken;

        // list-subagents mirrors 'list': a server URL is required, but no API key.
        // With only a server URL set, the CLI must not short-circuit on missing auth.
        var result = await RunCliAsync(
            ["list-subagents", "--server-url", "http://127.0.0.1:59999"], ct);

        Assert.DoesNotContain("Authentication required", result.StdErr);
        Assert.DoesNotContain("Authentication required", result.StdOut);
    }

    [Fact]
    public async Task DeleteSubAgent_RequiresApiKey()
    {
        var ct = TestContext.Current.CancellationToken;

        // delete-subagent mirrors 'delete': it is an authenticated write operation.
        var result = await RunCliAsync(
            ["delete-subagent", "support-agent", "1.0.0", "--yes", "--server-url", "http://127.0.0.1:59999"],
            ct);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Authentication required", result.StdErr);
    }

    private async Task<CliResult> RunCliAsync(string[] args, CancellationToken ct, string? url = null,
        string? key = null, string? project = null, string? feedUrl = null, string? feedToken = null,
        string? publisherUrl = null, string? publisherToken = null)
    {
        var dllPath = typeof(LintCommand).Assembly.Location;
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = project ?? _tempDir,
        };
        psi.ArgumentList.Add("exec");
        psi.ArgumentList.Add(dllPath);
        foreach (var a in args)
            psi.ArgumentList.Add(a);

        // Isolate from the host environment: a developer or CI runner with these
        // variables set must not mask the bug this test guards against.
        psi.Environment["HOME"] = _tempDir;
        psi.Environment["USERPROFILE"] = _tempDir;
        psi.Environment["SKILLSERVER_URL"] = url;
        psi.Environment["SKILLSERVER_API_KEY"] = key;
        psi.Environment["SKILLSERVER_FEED_URL"] = feedUrl;
        psi.Environment["SKILLSERVER_FEED_TOKEN"] = feedToken;
        psi.Environment["SKILLSERVER_PUBLISHER_URL"] = publisherUrl;
        psi.Environment["SKILLSERVER_PUBLISHER_TOKEN"] = publisherToken;

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start CLI process");

        var stdOutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stdErrTask = proc.StandardError.ReadToEndAsync(ct);

        await proc.WaitForExitAsync(ct).WaitAsync(TimeSpan.FromSeconds(30), ct);

        return new CliResult(proc.ExitCode, await stdOutTask, await stdErrTask);
    }

    private sealed record CliResult(int ExitCode, string StdOut, string StdErr);
}
