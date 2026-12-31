// -----------------------------------------------------------------------
// <copyright file="PluginCommandTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Netclaw.AgentPlugins;
using Netclaw.SkillServer.Cli.Publishing;
using Xunit;

namespace Netclaw.SkillServer.Cli.Tests;

public sealed partial class ProgramDispatchTests
{
    private const string Key = "synthetic-operator-token";
    private const string Commit = "1234567890abcdef1234567890abcdef12345678";
    private const string Manifest = ".codex-plugin/plugin.json";
    private const string Skill = "skills/alpha/SKILL.md";
    private string Source => Path.Combine(_tempDir, "plugin");

    private void WriteSource(string path, string content)
    {
        var file = Path.Combine(Source, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }

    [Fact]
    public async Task Plugin_round_trip_stages_only_the_reviewed_bytes_and_replays_one_revision()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bytes, second) = await InspectAndPackageAsync(ct);
        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

        await using var server = CreateServer();
        var revisions = new HashSet<string>();
        var requests = 0;
        server.Run(async context =>
        {
            requests++;
            var request = context.Request;
            Assert.Equal("POST", request.Method);
            Assert.Equal("/api/v1/plugins/dotnet-skills/revisions", request.Path + request.QueryString);
            Assert.Equal("application/zip", request.ContentType);
            Assert.Equal($"Bearer {Key}", request.Headers.Authorization.ToString());
            Assert.Equal(requests == 1 ? Commit : "", request.Headers["X-Plugin-Commit"].ToString());
            using var body = new MemoryStream();
            await request.Body.CopyToAsync(body, context.RequestAborted);
            var artifact = body.ToArray();
            Assert.Equal(bytes, artifact);
            var revision = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(artifact));
            context.Response.StatusCode = revisions.Add(revision) ? 201 : 200;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync($$"""
                {"pluginId":"dotnet-skills","revision":"{{revision}}","digest":"{{revision}}","status":"pending","requiresReview":true}
                """, context.RequestAborted);
        });
        await server.StartAsync(ct);
        var url = server.Urls.Single();
        var args = new[] { "plugin", "submit", "dotnet-skills", Source, "--output", "json", "--verbose" };
        foreach (var option in new[] { "--approve", "--server-url", "--api-key" })
        {
            string[] extra = option == "--approve" ? [option] : [option, url];
            Assert.NotEqual(0, (await RunCliAsync([.. args, .. extra], ct, url, Key)).ExitCode);
        }
        Assert.NotEqual(0, (await RunCliAsync(args, ct, url)).ExitCode);
        foreach (var invalidId in new[] { "demo..tools", "demo--tools" })
            Assert.NotEqual(0, (await RunCliAsync(["plugin", "submit", invalidId, Source, "--dry-run"], ct)).ExitCode);
        Assert.Equal(0, requests);
        var created = await RunCliAsync([.. args, "--commit", Commit], ct, url, Key);
        args[3] = second;
        var replay = await RunCliAsync(args, ct, url, Key);
        foreach (var result in new[] { created, replay })
        {
            Assert.DoesNotContain(Key, result.StdOut + result.StdErr);
            Assert.Equal(0, result.ExitCode);
            using var json = JsonDocument.Parse(result.StdOut);
            Assert.Equal(digest, json.RootElement.GetProperty("revision").GetString());
            Assert.Equal(digest, json.RootElement.GetProperty("digest").GetString());
            Assert.Equal("pending", json.RootElement.GetProperty("status").GetString());
            Assert.True(json.RootElement.GetProperty("requiresReview").GetBoolean());
            Assert.NotEmpty(json.RootElement.GetProperty("warnings").EnumerateArray());
        }
        Assert.Single(revisions);
        Assert.Equal(2, requests);
        Assert.False(File.Exists(Path.Combine(_tempDir, ".skillserver", "config.json")));
    }

    private async Task<(byte[] Bytes, string Second)> InspectAndPackageAsync(CancellationToken ct)
    {
        var expected = new Dictionary<string, string>
        {
            ["skills/alpha/references/café.md"] = "# Guide\n",
            [Skill] = "---\r\nname: alpha\r\ndescription: \"Example: first\"\r\n---\r\nBody.",
            ["skills/alpha/notes.md"] = "Keep this.\r\n",
            [Manifest] = """{"name":"demo","version":"preview","hooks":{}}"""
        };
        foreach (var (path, contents) in expected)
            WriteSource(path, contents);
        foreach (var path in new[] { ".git/config", ".github/workflows/example.yml", ".env", "README.md", "skills/alpha/scripts/run.md" })
            WriteSource(path, Key);

        var inspect = await RunCliAsync(["plugin", "inspect", Source, "--output", "json"], ct);
        Assert.Equal(0, inspect.ExitCode);
        using var preview = JsonDocument.Parse(inspect.StdOut);
        var root = preview.RootElement;
        Assert.Equal(Manifest, root.GetProperty("manifest").GetString());
        Assert.Equal("demo", root.GetProperty("name").GetString());
        Assert.Equal("preview", root.GetProperty("version").GetString());
        Assert.Equal("Example: first", root.GetProperty("skills")[0].GetProperty("description").GetString());
        Assert.Equal(2, root.GetProperty("references").GetArrayLength());
        Assert.Contains(".env", root.GetProperty("excluded").EnumerateArray().Select(p => p.GetString()));
        Assert.DoesNotContain(Key, inspect.StdOut + inspect.StdErr);

        var first = Path.Combine(_tempDir, "first.zip");
        var second = Path.Combine(_tempDir, "second.zip");
        Assert.Equal(0, (await RunCliAsync(["plugin", "package", Source, first], ct)).ExitCode);
        File.SetLastWriteTimeUtc(Path.Combine(Source, Skill), new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(0, (await RunCliAsync(["plugin", "package", Source, second], ct)).ExitCode);
        var bytes = await File.ReadAllBytesAsync(first, ct);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(second, ct));
        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.DoesNotContain(Key, Encoding.UTF8.GetString(bytes));
        using (var zip = ZipFile.OpenRead(first))
        {
            Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), zip.Entries.Select(e => e.FullName));
            foreach (var entry in zip.Entries)
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, ct);
                Assert.Equal(Encoding.UTF8.GetBytes(expected[entry.FullName]), buffer.ToArray());
            }
        }

        var dry = await RunCliAsync(["plugin", "submit", "dotnet-skills", first, "--dry-run", "--output", "json"], ct);
        Assert.Equal(0, dry.ExitCode);
        Assert.Contains(digest, dry.StdOut);

        return (bytes, second);
    }

    private static WebApplication CreateServer()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        return builder.Build();
    }

    [Theory]
    [InlineData(404)]
    [InlineData(307)]
    [InlineData(201)]
    public async Task Submission_stops_on_missing_support_redirect_or_mismatched_receipt(int status)
    {
        var ct = TestContext.Current.CancellationToken;
        WriteSource(Manifest, """{"name":"demo"}""");
        WriteSource(Skill, "---\nname: alpha\ndescription: Example\n---\nBody");
        await using var server = CreateServer();
        var requests = 0;
        server.Run(async context =>
        {
            requests++;
            context.Response.StatusCode = status;
            if (status == 307 && requests == 1)
                context.Response.Headers.Location = "/other";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(status == 201
                ? """{"pluginId":"demo","revision":"wrong","digest":"wrong","status":"pending","requiresReview":false}"""
                : $$"""{"error":"failed","message":"{{Key}}"}""", context.RequestAborted);
        });
        await server.StartAsync(ct);
        var result = await RunCliAsync(["plugin", "submit", "demo", Source, "--output", "json", "-v"], ct, server.Urls.Single(), Key);
        Assert.Equal(1, requests);
        Assert.NotEqual(0, result.ExitCode);
        Assert.DoesNotContain(Key, result.StdOut + result.StdErr);
        using var json = JsonDocument.Parse(result.StdOut);
        Assert.NotEmpty(json.RootElement.GetProperty("errors").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("revision").ValueKind);
    }

    [Fact]
    public async Task Invalid_skill_blocks_packaging_even_with_a_valid_sibling_and_exclusions_block_zip_submission()
    {
        var ct = TestContext.Current.CancellationToken;
        WriteSource(Manifest, """{"name":"demo"}""");
        var target = Path.Combine(_tempDir, "archive.zip");
        Assert.NotEqual(0, (await RunCliAsync(["plugin", "inspect", Source], ct)).ExitCode);
        WriteSource(Skill, "---\nname: alpha\ndescription: Example\n---\nBody");
        WriteSource("skills/beta/SKILL.md", "Missing front matter");
        var invalid = await RunCliAsync(["plugin", "package", Source, target, "--output", "json"], ct);
        Assert.NotEqual(0, invalid.ExitCode);
        Assert.False(File.Exists(target));
        using var json = JsonDocument.Parse(invalid.StdOut);
        Assert.Contains(json.RootElement.GetProperty("errors").EnumerateArray(), p => p.GetString()!.Contains("skills/beta/SKILL.md"));

        WriteSource("skills/beta/SKILL.md", "---\nname: beta\ndescription: Example\n---\nBody");
        WriteSource(".env", Key);
        ZipFile.CreateFromDirectory(Source, target);
        var result = await RunCliAsync(["plugin", "submit", "demo", target, "--dry-run", "--output", "json"], ct);
        Assert.NotEqual(0, result.ExitCode);
        Assert.DoesNotContain(Key, result.StdOut + result.StdErr);
    }

    [Fact]
    public void Packaging_detects_same_length_content_change_after_inspection()
    {
        WriteSource(Manifest, """{"name":"demo"}""");
        WriteSource(Skill, "---\nname: alpha\ndescription: Example\n---\nBody");
        var inspection = PluginReader.InspectDirectory(Source);
        WriteSource(Skill, "---\nname: alpha\ndescription: Example\n---\nEdit");
        Assert.Throws<InvalidDataException>(() => PluginPackage.Create(Source, inspection));
    }
}
