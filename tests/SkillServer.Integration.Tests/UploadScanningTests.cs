// -----------------------------------------------------------------------
// <copyright file="UploadScanningTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SkillGuard;
using SkillServer.Data;
using SkillServer.Models;
using Xunit;

namespace SkillServer.Integration.Tests;

public sealed class UploadScanningTests
{
    private const string Name = "scan-test";
    private const string Version = "1.0.0";
    private const string Markdown = $"---\nname: {Name}\ndescription: Review a guide\n---\nRead the guide.";
    private const string ResourcePath = "references/guide.md";
    private const string Guide = "# Guide\nCafé";
    private const string Header = "SkillGuard-Verdict";

    [Fact]
    public async Task Disabled_scanning_needs_no_model_and_preserves_the_original_response()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ScanServer("Off", verdict: null);
        using var client = server.CreateClient();
        using var response = await UploadAsync(client, "skills", withResource: true, ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(response.Headers.Contains(Header));
        Assert.Equal(0, server.Scanner.Calls);
    }

    [Theory]
    [InlineData("Normal", SkillVerdict.Benign, "skills")]
    [InlineData("Normal", SkillVerdict.Suspicious, "skills", true)]
    [InlineData("Strict", SkillVerdict.Benign, "subagents")]
    public async Task Accepted_upload_preserves_receipt_and_reports_verdict(
        string mode, SkillVerdict verdict, string endpoint, bool withResource = false)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ScanServer(mode, verdict);
        using var client = server.CreateClient();
        using var response = await UploadAsync(client, endpoint, withResource, ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(verdict.ToString().ToLowerInvariant(), Assert.Single(response.Headers.GetValues(Header)));
        using var duplicate = await UploadAsync(client, endpoint, withResource, ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.False(duplicate.Headers.Contains(Header));
        server.Scanner.AssertScannedOnce(withResource);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var receipt = body.RootElement;
        Assert.Equal(Name, receipt.GetProperty("name").GetString());
        Assert.Equal(Version, receipt.GetProperty("version").GetString());
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Markdown)));
        Assert.Equal($"sha256:{digest}", receipt.GetProperty("sha256").GetString());
        var path = $"/api/v1/{endpoint}/{Name}/{Version}";
        Assert.EndsWith($"{path}/{FileName(endpoint)}", receipt.GetProperty("url").GetString(), StringComparison.Ordinal);
        if (withResource)
            Assert.Equal(Guide, await client.GetStringAsync($"{path}/{ResourcePath}", ct));
    }

    [Theory]
    [InlineData("Normal", SkillVerdict.Malicious, "skills", true)]
    [InlineData("Strict", SkillVerdict.Suspicious, "skills")]
    [InlineData("Strict", SkillVerdict.Malicious, "subagents")]
    public async Task Blocked_upload_reports_verdict_and_stores_nothing(
        string mode, SkillVerdict verdict, string endpoint, bool withResource = false)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ScanServer(mode, verdict);
        using var client = server.CreateClient();
        using var response = await UploadAsync(client, endpoint, withResource, ct);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(verdict.ToString().ToLowerInvariant(), Assert.Single(response.Headers.GetValues(Header)));
        var error = await response.Content.ReadFromJsonAsync(SkillServerJsonContext.Default.ErrorResponse, ct);
        Assert.Equal("skillguard_rejected", error?.Error);
        server.Scanner.AssertScannedOnce(withResource);
        await server.AssertNothingStoredAsync(client, endpoint, ct);
    }

    [Fact]
    public async Task Scanner_failure_returns_service_unavailable_without_publishing()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new ScanServer("Normal", verdict: null);
        using var client = server.CreateClient();
        using var response = await UploadAsync(client, "skills", withResource: true, ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(response.Headers.Contains(Header));
        var error = await response.Content.ReadFromJsonAsync(SkillServerJsonContext.Default.ErrorResponse, ct);
        Assert.Equal("skillguard_unavailable", error?.Error);
        server.Scanner.AssertScannedOnce(withResource: true);
        await server.AssertNothingStoredAsync(client, "skills", ct);
    }

    private static string FileName(string endpoint) => endpoint == "skills" ? "SKILL.md" : "agent.md";

    private static async Task<HttpResponseMessage> UploadAsync(
        HttpClient client, string endpoint, bool withResource, CancellationToken ct)
    {
        client.DefaultRequestHeaders.Authorization = new("Bearer", SkillServerFixture.TestApiKey);
        using var form = new MultipartFormDataContent
        {
            { new StringContent(Name), "name" },
            { new StringContent(Version), "version" },
            { new StringContent(Markdown, Encoding.UTF8, "text/markdown"), "file", FileName(endpoint) }
        };
        if (withResource)
            form.Add(new StringContent(Guide, Encoding.UTF8, "text/markdown"), "resources", ResourcePath);
        return await client.PostAsync($"/api/v1/{endpoint}", form, ct);
    }

    private sealed class StubScanner(SkillVerdict? verdict) : ISkillScanner
    {
        private readonly List<(string Markdown, IReadOnlyList<SkillResource> Resources)> _calls = [];

        public int Calls => _calls.Count;

        public SkillVerdict Scan(string markdown, IReadOnlyList<SkillResource>? resources = null)
        {
            _calls.Add((markdown, resources ?? []));
            return verdict ?? throw new InvalidOperationException("Scanner unavailable");
        }

        public void AssertScannedOnce(bool withResource)
        {
            var call = Assert.Single(_calls);
            Assert.Equal(Markdown, call.Markdown);
            if (withResource)
            {
                var resource = Assert.Single(call.Resources);
                Assert.Equal(ResourcePath, resource.Path);
                Assert.Equal(Encoding.UTF8.GetBytes(Guide), resource.Content.ToArray());
            }
            else
                Assert.Empty(call.Resources);
        }
    }

    private sealed class ScanServer(string mode, SkillVerdict? verdict) : WebApplicationFactory<Program>
    {
        private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("skillserver-scan-");
        public StubScanner Scanner { get; } = new(verdict);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("SkillServer:DataPath", _data.FullName)
                .UseSetting("SkillServer:SeedData", "false")
                .UseSetting("SkillServer:SkillGuard:Mode", mode)
                .ConfigureTestServices(services => services.RemoveAll<ISkillScanner>().AddSingleton<ISkillScanner>(Scanner));
        }

        public async Task AssertNothingStoredAsync(HttpClient client, string endpoint, CancellationToken ct)
        {
            using var version = await client.GetAsync($"/api/v1/{endpoint}/{Name}/{Version}", ct);
            Assert.Equal(HttpStatusCode.NotFound, version.StatusCode);
            Assert.Empty(Directory.EnumerateFiles(Path.Combine(_data.FullName, "blobs"), "*", SearchOption.AllDirectories));
        }

        public override async ValueTask DisposeAsync()
        {
            using var database = new SqliteConnection(Services.GetRequiredService<DatabaseInitializer>().ConnectionString);
            await base.DisposeAsync();
            SqliteConnection.ClearPool(database);
            _data.Delete(recursive: true);
        }
    }
}
