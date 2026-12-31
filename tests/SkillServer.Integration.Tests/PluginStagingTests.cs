// -----------------------------------------------------------------------
// <copyright file="PluginStagingTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Netclaw.AgentPlugins;
using Netclaw.SkillClient;
using SkillServer.Data;
using SkillServer.Services;
using Xunit;

namespace SkillServer.Integration.Tests;

public sealed partial class PluginStagingTests : IDisposable
{
    private const string Route = "/api/v1/plugins/demo.tools/revisions";
    private const string Manifest = """{"name":"example","version":"preview A"}""";
    private const string Shared = "---\nname: shared\ndescription: Shared skill\n---\n# Shared";
    private const string Draft = "---\nname: draft\ndescription: Unpublished skill\n---\n# Draft";
    private readonly string _path = Directory.CreateTempSubdirectory().FullName;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Server(string path, string name = "example") : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("SkillServer:DataPath", path);
            builder.UseSetting("SkillServer:PluginBindings:demo.tools", name);
            builder.UseSetting("SkillServer:PluginBindings:other", name);
        }
    }

    [Fact]
    public async Task RequiresOperatorAndConfiguredIdentityBeforeStaging()
    {
        await using var server = new Server(_path);
        using var client = server.CreateClient();
        var zip = Package();
        await Submit(client, zip, 401, key: null);
        await Submit(client, zip, 403, key: "unknown-test-key");
        await Submit(client, zip, 404, route: "/api/v1/plugins/unknown/revisions");
        await Submit(client, zip, 400, route: "/api/v1/plugins/Demo/revisions");
        await Submit(client, Package(manifest: """{"name":"other"}"""), 409);
        await Submit(client, zip, 400, commit: "not-a-commit");
        await Submit(client, zip, 415, type: "text/plain");
        await Submit(client, new byte[PluginReader.MaxArchiveBytes + 1], 413);
        await Submit(client, zip[..^10], 400);
        await Submit(client, Package(extra: ("README.md", "Outside the inventory")), 400);
        await Submit(client, Package(extra: ("skills/empty/SKILL.md", "# No header")), 400);
        await Submit(client, Package(skills: false), 400);
        await Submit(client, Package(manifest: """{"name":"example","skills":".github/workflows"}""",
            extra: (".github/workflows/shared/SKILL.md", Shared), skills: false), 400);
        Assert.Equal(0L, await Scalar("SELECT count(*) FROM plugin_revisions"));
    }

    [Fact]
    public async Task InterruptedUploadAndSuccessfulRetryKeepEveryFeedUnchangedAcrossRestart()
    {
        var zip = Package(manifest: """{"name":"example","interface":{},"extra":"review"}""");
        var digest = "sha256:" + Hex(zip);
        await using (var server = new Server(_path))
        {
            using var client = server.CreateClient();
            using var publisher = server.CreateClient();
            publisher.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", SkillServerFixture.TestApiKey);
            using var skills = new SkillServerClient(publisher);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Shared));
            await skills.UploadSkillWithResourcesAsync("shared", "1.0", stream, [], ct: Token);
            await Submit(client, zip[..(zip.Length / 2)], 400);
        }

        await using (var server = new Server(_path))
        {
            using var client = server.CreateClient();
            Assert.Equal(0L, await Scalar("SELECT count(*) FROM plugin_revisions"));
            var paths = new[] { "/.well-known/agent-skills/index.json", "/plugins/v1/index.json", "/skills/v1/pages/all.json",
                "/api/v1/skills", "/api/v1/skills/shared", "/api/v1/skills?q=draft", "/subagents/v1/pages/all.json" };
            var before = await Task.WhenAll(paths.Select(path => client.GetStringAsync(path, Token)));
            var result = await Submit(client, zip, 201);
            Assert.Equal("demo.tools", result.GetProperty("pluginId").GetString());
            Assert.Equal(digest, result.GetProperty("revision").GetString());
            Assert.Equal(digest, result.GetProperty("digest").GetString());
            Assert.Equal("pending", result.GetProperty("status").GetString());
            Assert.True(result.GetProperty("requiresReview").GetBoolean());
            Assert.Equal(before, await Task.WhenAll(paths.Select(path => client.GetStringAsync(path, Token))));
        }

        await using var restarted = new Server(_path);
        using var reader = restarted.CreateClient();
        var retry = await Submit(reader, zip, 200, commit: new string('a', 40));
        Assert.Equal(digest, retry.GetProperty("revision").GetString());
        Assert.Equal(2L, await Scalar("SELECT count(*) FROM plugin_checks WHERE submitter_key_id = (SELECT id FROM api_keys)"));
        Assert.Equal(new string('a', 40), await Scalar("SELECT reported_commit FROM plugin_checks ORDER BY id DESC LIMIT 1"));
        Assert.Equal(zip, Assert.IsType<byte[]>(await Scalar("SELECT archive FROM plugin_revisions")));
        var report = JsonSerializer.Deserialize<JsonElement>(Assert.IsType<string>(await Scalar("SELECT report FROM plugin_revisions")));
        Assert.Equal("Codex", report.GetProperty("format").GetString());
        Assert.Equal(2, report.GetProperty("skills").GetArrayLength());
        Assert.Equal(4, report.GetProperty("files").GetArrayLength());
        Assert.Equal("Review", report.GetProperty("diagnostics")[0].GetProperty("kind").GetString());
        Assert.Equal(Shared, await reader.GetStringAsync($"/api/v1/blobs/sha256/{Hex(Encoding.UTF8.GetBytes(Shared))}", Token));
        foreach (var path in new[] { "/skills/v1/draft/index.json", "/api/v1/skills/draft",
                     "/api/v1/skills/draft/1.0/archive.zip", "/api/v1/skills/shared/1.0/references/notes.md",
                     $"/api/v1/blobs/sha256/{Hex(zip)}", $"/api/v1/blobs/sha256/{Hex(Encoding.UTF8.GetBytes(Draft))}",
                     $"/api/v1/blobs/sha256/{Hex("private notes"u8.ToArray())}" })
        {
            using var response = await reader.GetAsync(path, Token);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task PublishedMemberIsSharedByBothIndexesAndRemainsReadableAfterWithdrawal()
    {
        await using var server = new Server(_path);
        using var http = server.CreateClient(new() { BaseAddress = new Uri("http://localhost:8080") });
        using var client = new SkillServerClient(http);
        var link = (await client.ResolveVersionAsync(Token)).Plugins;
        Assert.Equal("/plugins/v1/index.json", link?.Href);
        Assert.Empty((await client.GetNativePluginIndexAsync(link!, Token)).Plugins);
        Assert.Null((await client.GetRfcIndexAsync(Token))!.PluginGroups);

        using var admin = Operator(server);
        var aliases = new Dictionary<string, string> { ["shared"] = "alias" };
        var preview = await Preview(admin, Package(), aliases);
        Assert.Equal(HttpStatusCode.OK, await Publish(admin, preview, aliases));
        var revision = preview.Revision;
        var plugin = Assert.Single((await client.GetNativePluginIndexAsync(Token))!.Plugins);
        var member = Assert.Single(plugin.Skills, s => s.Name == "alias");
        Assert.Equal(("demo.tools", 1L, revision), (plugin.PluginId, plugin.Generation, plugin.Revision));
        Assert.Equal(("shared", "alias", "archive"), (member.OriginalName, member.Name, member.Type));
        var index = (await client.GetRfcIndexAsync(Token))!;
        Assert.Equal(["alias", "draft"], Assert.Single(index.PluginGroups!).Names);
        var entry = Assert.Single(index.Skills, s => s.Name == "alias");
        Assert.Equal((member.Name, member.Url, member.Digest), (entry.Name, entry.Url, entry.Digest));
        Assert.Equal((plugin.PluginId, plugin.Generation, revision), (entry.PluginId, entry.Generation, entry.PluginRevision));

        using var withdrawal = await admin.PostAsJsonAsync(Root + "withdraw", new { generation = 1 }, Token);
        withdrawal.EnsureSuccessStatusCode();
        using var output = new MemoryStream();
        await client.DownloadNativePluginSkillAsync(member, output, Token);
        var bytes = output.ToArray();
        Assert.Equal("sha256:" + Hex(bytes), member.Digest);
        using var archive = new ZipArchive(new MemoryStream(bytes));
        using var markdown = new StreamReader(archive.GetEntry("SKILL.md")!.Open());
        using var reference = new StreamReader(archive.GetEntry("references/notes.md")!.Open());
        Assert.Contains("name: alias", await markdown.ReadToEndAsync(Token));
        Assert.Equal("private notes", await reference.ReadToEndAsync(Token));
        Assert.Equal(bytes, await http.GetByteArrayAsync(entry.Url, Token));
        var withdrawn = Assert.Single((await client.GetNativePluginIndexAsync(Token))!.Plugins);
        Assert.Equal(2, withdrawn.Generation);
        Assert.Null(withdrawn.Revision);
        Assert.Empty(withdrawn.Skills);
        var after = (await client.GetRfcIndexAsync(Token))!;
        Assert.Empty(after.Skills);
        Assert.Empty(Assert.Single(after.PluginGroups!).Names);
    }

    [Fact]
    public async Task ServerSyncAndUploadShareBytesButKeepIndependentProvenance()
    {
        await using var server = new Server(_path);
        using var client = server.CreateClient();
        var repository = server.Services.GetRequiredService<PluginRevisionRepository>();
        var binding = new PluginBinding("demo.tools", "example");
        var zip = Package();
        var commit = new string('b', 40);
        var source = new PluginOrigin.ServerSync("example-source", commit);

        Assert.Throws<ArgumentException>(() => new PluginOrigin.ServerSync("example-source", "1234567"));
        Assert.IsType<StageResult.Invalid>(await repository.StageAsync(binding, zip[..10], source, Token));
        Assert.IsType<StageResult.Conflict>(await repository.StageAsync(binding, Package(manifest: """{"name":"other"}"""), source, Token));
        var synced = Assert.IsType<StageResult.Pending>(await repository.StageAsync(binding, zip, source, Token));
        Assert.True(synced.Created);
        var receipt = await Submit(client, zip, 200, commit: commit);
        Assert.Equal(synced.Digest.Value, receipt.GetProperty("revision").GetString());

        var changedSource = new PluginOrigin.ServerSync("other-source", commit);
        Assert.IsType<StageResult.Conflict>(await repository.StageAsync(binding, zip, changedSource, Token));
        Assert.Equal(1L, await Scalar("SELECT count(*) FROM plugin_revisions"));
        Assert.Equal(2L, await Scalar("SELECT count(*) FROM plugin_checks"));
        Assert.Equal(commit, await Scalar("SELECT resolved_commit FROM plugin_checks WHERE source_id = 'example-source' AND submitter_key_id IS NULL"));
        Assert.Equal(commit, await Scalar("SELECT reported_commit FROM plugin_checks WHERE submitter_key_id IS NOT NULL AND source_id IS NULL"));

        var mixed = await Assert.ThrowsAsync<SqliteException>(() =>
            Scalar("UPDATE plugin_checks SET submitter_key_id = 1 WHERE source_id IS NOT NULL"));
        Assert.Equal(275, mixed.SqliteExtendedErrorCode);
    }

    [Fact]
    public async Task ConcurrentDraftsShareLabelButOnlyOneCanClaimIt()
    {
        await using var server = new Server(_path);
        using var client = server.CreateClient();
        var first = Package();
        var other = Package(notes: "changed companion");
        var drafts = await Task.WhenAll(Submit(client, first, 201), Submit(client, other, 201));
        Assert.Single(drafts, d => d.GetProperty("requiresReview").GetBoolean());
        Assert.True((await Submit(client, first, 200)).GetProperty("requiresReview").GetBoolean());

        // Simulate existing decisions. Staging itself has no approval or rejection endpoint.
        await Scalar("UPDATE plugin_revisions SET status = 'approved' WHERE digest = $digest", first);
        await Submit(client, other, 409);
        var collision = await Assert.ThrowsAsync<SqliteException>(() =>
            Scalar("UPDATE plugin_revisions SET status = 'approved' WHERE digest = $digest", other));
        Assert.Equal(2067, collision.SqliteExtendedErrorCode);
        await Scalar("UPDATE plugin_revisions SET status = 'rejected' WHERE digest = $digest", other);
        Assert.Equal("rejected", (await Submit(client, other, 200)).GetProperty("status").GetString());
        Assert.Equal("approved", (await Submit(client, first, 200)).GetProperty("status").GetString());
        await Submit(client, Package(notes: "third"), 409);
        await Scalar("UPDATE plugin_revisions SET policy = 0 WHERE digest = $digest", first);
        await Submit(client, first, 409);
        Assert.Equal(2L, await Scalar("SELECT count(*) FROM plugin_revisions"));
    }

    [Fact]
    public async Task ConcurrentRetryCreatesOneRevisionAndBindingCannotDrift()
    {
        var zip = Package();
        await using (var server = new Server(_path))
        {
            using var client = server.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", SkillServerFixture.TestApiKey);
            var replies = await Task.WhenAll(client.PostAsync(Route, Content(zip), Token),
                client.PostAsync(Route, Content(zip), Token));
            Assert.Equal([200, 201], replies.Select(r => (int)r.StatusCode).Order());
            foreach (var reply in replies)
                reply.Dispose();
            Assert.Equal(2L, await Scalar("SELECT count(*) FROM plugin_checks"));
        }
        await using var changed = new Server(_path, "different");
        using var rebound = changed.CreateClient();
        await Submit(rebound, Package(manifest: """{"name":"different"}"""), 409);
    }

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static byte[] Package(string manifest = Manifest, string notes = "private notes",
        (string Path, string Body)? extra = null, bool skills = true)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(".codex-plugin/plugin.json", manifest);
            if (skills)
            {
                Add("skills/shared/SKILL.md", Shared);
                Add("skills/shared/references/notes.md", notes);
                Add("skills/draft/SKILL.md", Draft);
            }
            if (extra is { } file)
                Add(file.Path, file.Body);

            void Add(string path, string body)
            {
                var entry = zip.CreateEntry(path);
                entry.LastWriteTime = DateTimeOffset.UnixEpoch.AddYears(40);
                using var stream = entry.Open();
                stream.Write(Encoding.UTF8.GetBytes(body));
            }
        }
        return output.ToArray();
    }

    private static ByteArrayContent Content(byte[] bytes, string type = "application/zip") =>
        new(bytes) { Headers = { ContentType = new MediaTypeHeaderValue(type) } };

    private static async Task<JsonElement> Submit(HttpClient client, byte[] zip, int expected,
        string? key = SkillServerFixture.TestApiKey, string route = Route, string? commit = null, string type = "application/zip")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = Content(zip, type) };
        if (key is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (commit is not null)
            request.Headers.Add("X-Plugin-Commit", commit);
        using var response = await client.SendAsync(request, Token);
        Assert.Equal(expected, (int)response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(Token);
        if (expected >= 400)
        {
            Assert.NotEmpty(result.GetProperty("error").GetString()!);
            Assert.NotEmpty(result.GetProperty("message").GetString()!);
        }
        return result;
    }

    private async Task<object?> Scalar(string sql, byte[]? zip = null)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(_path, "skills.db")}");
        await connection.OpenAsync(Token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        if (zip is not null)
            command.Parameters.AddWithValue("$digest", "sha256:" + Hex(zip));
        return await command.ExecuteScalarAsync(Token);
    }

    public void Dispose()
    {
        using var connection = new SqliteConnection($"Data Source={Path.Combine(_path, "skills.db")}");
        SqliteConnection.ClearPool(connection);
        Directory.Delete(_path, recursive: true);
    }
}
