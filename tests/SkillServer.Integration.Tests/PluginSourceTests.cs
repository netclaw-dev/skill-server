// -----------------------------------------------------------------------
// <copyright file="PluginSourceTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Netclaw.AgentPlugins;
using SkillServer.Services;
using Xunit;

namespace SkillServer.Integration.Tests;

public sealed class PluginSourceTests : IDisposable
{
    private const string Base = "/api/v1/plugin-sources";
    private const string Route = Base + "/demo";
    private static readonly PluginSourceRequest Main = new("owner/repo", Branch: "main", Path: "tools");
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private readonly string _path = Directory.CreateTempSubdirectory().FullName;
    private readonly Clock _clock = new();
    private readonly Upstream _upstream = new();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Server(PluginSourceTests test) : WebApplicationFactory<Program>, IPluginAutoPublisher
    {
        public List<(string Digest, long Generation)> Published { get; } = [];
        public Func<Task>? BeforeActivation { get; set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("SkillServer:DataPath", test._path);
            builder.UseSetting("SkillServer:PluginBindings:demo", "example");
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<TimeProvider>(test._clock);
                services.AddSingleton(new GitHubSnapshot(new HttpClient(test._upstream, false), test._clock));
                services.AddSingleton<IPluginAutoPublisher>(this);
            });
        }

        public async Task<bool> TryPublishAsync(string pluginId, string revision, long expectedGeneration,
            Func<SqliteConnection, SqliteTransaction, CancellationToken, Task<bool>> stillEligible, CancellationToken ct)
        {
            Assert.Equal("demo", pluginId);
            if (BeforeActivation is not null)
                await BeforeActivation();
            var publication = Services.GetRequiredService<PluginPublication>();
            if (!await publication.TryPublishAsync(pluginId, revision, expectedGeneration, stillEligible, ct))
                return false;
            Published.Add((revision, expectedGeneration));
            return true;
        }

        internal Task Tick() => Services.GetServices<IHostedService>().OfType<PluginSourceWorker>().Single().CheckDueAsync(Token);
    }

    private sealed class Upstream : HttpMessageHandler
    {
        public string Sha = new('a', 40);
        public string? RefJson;
        public string Notes = "notes";
        public string Manifest = """{"name":"example"}""";
        public int Downloads;
        public int Requests;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public Func<Task>? DuringDownload;
        public Dictionary<string, byte[]> Files => new()
        {
            [".codex-plugin/plugin.json"] = Encoding.UTF8.GetBytes(Manifest),
            ["skills/demo/SKILL.md"] = "---\nname: demo\ndescription: Example\n---\n# Demo"u8.ToArray(),
            ["skills/demo/references/file.md"] = Encoding.UTF8.GetBytes(Notes)
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Null(request.Headers.Authorization);
            var uri = request.RequestUri!;
            Assert.Equal("https", uri.Scheme);
            if (uri.Host == "api.github.com")
            {
                var reference = uri.AbsolutePath.EndsWith("/main", StringComparison.Ordinal) ? "heads/main" : "tags/v1";
                Assert.Equal("/repos/owner/repo/git/ref/" + reference, uri.AbsolutePath);
                return new(HttpStatusCode.OK)
                {
                    Content = RefJson is null
                        ? JsonContent.Create(new { @ref = "refs/" + reference, @object = new { type = "commit", sha = Sha } })
                        : new StringContent(RefJson, Encoding.UTF8, "application/json")
                };
            }
            Assert.Equal("codeload.github.com", uri.Host);
            Assert.Equal("/owner/repo/zip/" + Sha, uri.AbsolutePath);
            Downloads++;
            if (DuringDownload is not null)
                await DuringDownload();
            return new(Status)
            {
                Content = new ByteArrayContent(Archive()),
                Headers = { RetryAfter = Status == HttpStatusCode.TooManyRequests ? new(TimeSpan.FromMinutes(5)) : null }
            };
        }

        internal byte[] Archive(string extra = "readme.md", int mode = 0, int size = 0)
        {
            using var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                var wrapper = $"repo-{Sha}/";
                zip.CreateEntry(wrapper).ExternalAttributes = 0x41ed << 16;
                var entry = zip.CreateEntry(wrapper + extra);
                entry.ExternalAttributes = mode << 16;
                using (var stream = entry.Open())
                    stream.Write(size == 0 ? Encoding.UTF8.GetBytes(Sha) : new byte[size]);
                foreach (var (path, bytes) in Files)
                {
                    using var stream = zip.CreateEntry(wrapper + "tools/" + path).Open();
                    stream.Write(bytes);
                }
            }
            return buffer.ToArray();
        }
    }

    [Theory]
    [InlineData("tools/link", 0xa1ff)]
    [InlineData("../outside", 0)]
    [InlineData("tools/../other", 0)]
    [InlineData("tools/skills\\demo", 0)]
    [InlineData("tools/skills/DEMO/SKILL.md", 0)]
    public void RejectsUnsafeSnapshotEvenOutsideRoot(string extra, int mode)
    {
        var zip = _upstream.Archive(extra, mode);
        Assert.Throws<SourceException>(() => GitHubSnapshot.Package(zip, $"repo-{_upstream.Sha}", "tools", Token));
    }

    [Fact]
    public void RequiresExactWrapperAndCountsExpandedBytesOutsideThePlugin()
    {
        var wrapper = $"repo-{_upstream.Sha}";
        Assert.Throws<SourceException>(() => GitHubSnapshot.Package(_upstream.Archive(), "other-" + _upstream.Sha, "tools", Token));
        var zip = _upstream.Archive(size: 4 * 1024 * 1024 + 1);
        Assert.Throws<SourceException>(() => GitHubSnapshot.Package(zip, wrapper, "tools", Token));
    }

    [Fact]
    public async Task WrongManifestCannotStageAndReviewWarningsNeverAutoPublish()
    {
        await using var server = new Server(this);
        using var client = Start(server);
        await Put(client, Main with { AutoPublish = true });
        _upstream.Manifest = """{"name":"wrong"}""";
        await Post(client, "sync", 409);
        Assert.Null((await Read(client)).LastSuccessfulCommit);
        _upstream.Manifest = """{"name":"example","hooks":{}}""";
        await Post(client, "sync");
        Assert.NotNull((await Read(client)).PendingDigest);
        Assert.Empty(server.Published);
    }

    [Fact]
    public async Task A_reference_excluded_by_packaging_stops_automatic_removal()
    {
        await using var server = new Server(this);
        using var client = Start(server);
        await Put(client, Main with { AutoPublish = true });
        await Post(client, "sync");
        var initial = await Read(client);
        Assert.NotNull(initial.ActiveRevision);
        _upstream.Sha = new('b', 40);
        _upstream.Notes = "";
        await Post(client, "sync");
        var staged = await Read(client);
        Assert.Equal(initial.ActiveRevision, staged.ActiveRevision);
        Assert.NotNull(staged.PendingDigest);
        var preview = await server.Services.GetRequiredService<PluginPublication>().PreviewAsync(
            "demo", new PreviewRequest(staged.PendingDigest), Token);
        Assert.Contains(preview.Warnings, w => w.Contains("references/file.md", StringComparison.Ordinal));
        Assert.Equal("removed", Assert.Single(preview.References).Change);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_approval_recovers_only_with_the_original_policy(bool reconfigure)
    {
        var policy = Main with { AutoPublish = true };
        await using (var server = new Server(this))
        {
            using var client = Start(server);
            await Put(client, policy);
            server.BeforeActivation = () => throw new OperationCanceledException("Interrupted after staging");
            await Post(client, "sync", 504);
            Assert.Null((await Read(client)).ActiveRevision);
        }
        await using var restarted = new Server(this);
        using var reader = Start(restarted);
        if (reconfigure)
        {
            await Put(reader, Main);
            await Put(reader, policy);
        }
        await Post(reader, "sync");
        var result = await Read(reader);
        Assert.Equal(reconfigure ? 0 : 1, result.Generation);
        Assert.Equal(reconfigure ? null : result.LastDigest, result.ActiveRevision);
        Assert.Equal(1L, await Sql("SELECT COUNT(*) FROM plugin_revisions"));
    }

    [Fact]
    public async Task OperatorOnlyAndBoundToOneRepositoryAndRoot()
    {
        await using var server = new Server(this);
        using var client = Start(server);
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Base, Token)).StatusCode);
        await Put(client, Main, 401);
        foreach (var action in new[] { "sync", "resume", "disable" })
            await Post(client, action, 401);
        client.DefaultRequestHeaders.Authorization = new("Bearer", SkillServerFixture.TestApiKey);
        foreach (var bad in new[] { Main with { Repository = "https://example.com" }, Main with { Path = "../bad" },
                     Main with { Branch = null }, Main with { Tag = "v1" }, Main with { Branch = "a?b" },
                     Main with { IntervalMinutes = 0 }, Main with { Branch = null, Commit = "deadbeef" } })
            await Put(client, bad, 400);
        await Put(client, Main);
        await Put(client, Main with { Repository = "owner/other" }, 409);
        await Put(client, Main with { Path = "other" }, 409);
        await Post(client, "disable");
        await Post(client, "sync", 409);
        Assert.Equal(0, _upstream.Requests);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task ManualAndScheduledChecksShareStagingAndOnlyPromoteNewCandidates(bool scheduled, bool auto)
    {
        await using var server = new Server(this);
        using var client = Start(server);
        await server.Tick();
        await Put(client, Main with { IntervalMinutes = scheduled ? 1 : null, AutoPublish = auto });
        await server.Tick();
        Assert.Equal(0, _upstream.Requests);
        var before = await client.GetStringAsync("/.well-known/agent-skills/index.json", Token);
        if (scheduled)
        {
            _clock.Now = _clock.Now.AddMinutes(1);
            await server.Tick();
        }
        else
            await Post(client, "sync");

        var first = await Read(client);
        Assert.Equal(_upstream.Sha, first.LastSuccessfulCommit);
        Assert.Equal(PluginPackage.Create(_upstream.Files), Assert.IsType<byte[]>(await Sql("SELECT archive FROM plugin_revisions")));
        Assert.Equal(auto ? 1 : 0, server.Published.Count);
        if (auto)
            Assert.Equal((first.LastDigest, 0L), Assert.Single(server.Published));
        await Post(client, "sync");
        Assert.Equal(1, _upstream.Downloads);
        _upstream.Sha = new('b', 40);
        await Post(client, "sync");
        Assert.Equal(1L, await Sql("SELECT COUNT(*) FROM plugin_revisions"));
        Assert.Equal(2L, await Sql("SELECT COUNT(*) FROM plugin_checks WHERE source_id IS NOT NULL AND submitter_key_id IS NULL"));
        if (!auto)
        {
            using var decline = await client.PostAsJsonAsync("/api/v1/plugins/demo/decline",
                new { revision = first.PendingDigest, generation = 0 }, Token);
            decline.EnsureSuccessStatusCode();
        }
        _upstream.Sha = new('c', 40);
        await Post(client, "sync");
        Assert.Null((await Read(client)).PendingDigest);
        _upstream.Sha = new('d', 40);
        _upstream.Notes = "changed";
        await Post(client, "sync");
        var changed = await Read(client);
        Assert.NotEqual(first.LastDigest, changed.LastDigest);
        Assert.Equal(auto ? 2 : 0, changed.Generation);
        Assert.Equal(auto ? changed.LastDigest : null, changed.ActiveRevision);
        Assert.Equal(auto ? 2 : 0, server.Published.Count);
        Assert.Equal(!auto, before == await client.GetStringAsync("/.well-known/agent-skills/index.json", Token));
    }

    [Fact]
    public async Task TagPinAndBackoffSurviveFailedDownloadAndRestart()
    {
        await using (var server = new Server(this))
        {
            using var client = Start(server);
            await Put(client, Main with { Branch = null, Tag = "v1", IntervalMinutes = 1 });
            _upstream.Status = HttpStatusCode.TooManyRequests;
            await Post(client, "sync", 429);
            Assert.NotNull((await Read(client)).LastError);
        }
        await using var restarted = new Server(this);
        using var reader = Start(restarted);
        _clock.Now = _clock.Now.AddMinutes(2);
        await restarted.Tick();
        await Post(reader, "sync", 429);
        Assert.Equal(1, _upstream.Downloads);
        _clock.Now = _clock.Now.AddMinutes(3);
        _upstream.Status = HttpStatusCode.OK;
        _upstream.Sha = new('b', 40);
        await Post(reader, "sync", 409);
        Assert.Equal(1, _upstream.Downloads);
        await Put(reader, Main with { Branch = null, Commit = _upstream.Sha });
        _upstream.Status = HttpStatusCode.BadGateway;
        await Post(reader, "sync", 502);
        _upstream.Status = HttpStatusCode.OK;
        await Post(reader, "sync");
        Assert.Equal(1L, await Sql("SELECT COUNT(*) FROM plugin_revisions"));
        Assert.Null((await Read(reader)).LastError);
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(10, 10)]
    [InlineData(null, null)]
    public async Task StaleDownloadPreservesBackoffAndReplacementSchedule(int? interval, int? nextMinutes)
    {
        await using var server = new Server(this);
        using var client = Start(server);
        await Put(client, Main with { IntervalMinutes = 1 });
        _upstream.DuringDownload = () => Put(client, Main with { IntervalMinutes = interval });
        _upstream.Status = HttpStatusCode.TooManyRequests;
        await Post(client, "sync", 409);

        var status = await Read(client);
        Assert.Equal(_clock.Now.AddMinutes(5), status.RetryAfter);
        Assert.Equal(nextMinutes is int minutes ? _clock.Now.AddMinutes(minutes) : null, status.NextCheck);
        Assert.Null(status.LastResult);
        _clock.Now = _clock.Now.AddMinutes(2);
        await server.Tick();
        await Post(client, "sync", 429);
        Assert.Equal(1, _upstream.Downloads);
    }

    [Fact]
    public async Task MalformedRefRecordsFailureAndAdvancesScheduleWithoutLosingLastSuccess()
    {
        await using var server = new Server(this);
        using var client = Start(server);
        await Put(client, Main with { IntervalMinutes = 1 });
        await Post(client, "sync");
        var good = await Read(client);

        _upstream.RefJson = """{"ref":"refs/heads/main","object":{"type":"commit","sha":"\uD800"}}""";
        _clock.Now = _clock.Now.AddMinutes(1);
        await server.Tick();
        var failed = await Read(client);
        Assert.Equal("failed", failed.LastResult);
        Assert.NotNull(failed.LastError);
        Assert.Equal(good.LastSuccessfulCommit, failed.LastSuccessfulCommit);
        Assert.Equal(good.PendingDigest, failed.PendingDigest);
        Assert.Equal(_clock.Now.AddMinutes(1), failed.NextCheck);
        var requests = _upstream.Requests;
        await server.Tick();
        Assert.Equal(requests, _upstream.Requests);
    }

    [Fact]
    public async Task OverlappingTriggersAndPolicyRoundTripsCannotCommitStaleWork()
    {
        await using var server = new Server(this);
        using var client = Start(server);
        var policy = Main with { AutoPublish = true, IntervalMinutes = 1 };
        await Put(client, policy);
        _clock.Now = _clock.Now.AddMinutes(1);
        _upstream.DuringDownload = async () =>
        {
            await Post(client, "sync", 409);
            await Post(client, "disable");
            await Put(client, policy);
        };
        await server.Tick();
        Assert.Equal(1, _upstream.Downloads);
        Assert.Equal(0L, await Sql("SELECT COUNT(*) FROM plugin_revisions"));
        _upstream.DuringDownload = null;
        server.BeforeActivation = async () =>
        {
            await Put(client, Main);
            await Put(client, policy);
        };
        await Post(client, "sync", 409);
        await Post(client, "sync");
        Assert.Empty(server.Published);
        Assert.Equal(5L, await Sql("SELECT COUNT(*) FROM plugin_source_history"));
    }

    [Fact]
    public async Task RollbackDuringFetchAndRestartFencePublicationUntilExplicitResume()
    {
        string? original;
        await using (var server = new Server(this))
        {
            using var client = Start(server);
            await Put(client, Main with { AutoPublish = true, IntervalMinutes = 1 });
            await Post(client, "sync");
            original = (await Read(client)).ActiveRevision;
            Assert.NotNull(original);
            _upstream.Sha = new('b', 40);
            _upstream.Notes = "second";
            await Post(client, "sync");
            Assert.NotEqual(original, (await Read(client)).ActiveRevision);
            _upstream.Sha = new('c', 40);
            _upstream.Notes = "third";
            _upstream.DuringDownload = async () =>
            {
                using var response = await client.PostAsJsonAsync("/api/v1/plugins/demo/rollback", new { generation = 2 }, Token);
                response.EnsureSuccessStatusCode();
            };
            await Post(client, "sync");
            Assert.Equal(original, (await Read(client)).ActiveRevision);
        }

        _upstream.DuringDownload = null;
        await using var restarted = new Server(this);
        using var reader = Start(restarted);
        _clock.Now = _clock.Now.AddMinutes(1);
        _upstream.Sha = new('d', 40);
        _upstream.Notes = "fourth";
        await restarted.Tick();
        var paused = await Read(reader);
        Assert.True(paused.Paused);
        Assert.Equal(original, paused.ActiveRevision);
        Assert.Equal(_upstream.Sha, paused.LastSuccessfulCommit);
        Assert.NotNull(paused.PendingDigest);
        Assert.Empty(restarted.Published);
        await Post(reader, "resume");
        var resumed = await Read(reader);
        Assert.False(resumed.Paused);
        Assert.Equal(paused.Epoch + 1, resumed.Epoch);
        Assert.Equal(4, resumed.Generation);
        await Post(reader, "sync");
        Assert.Empty(restarted.Published);
        _upstream.Sha = new('e', 40);
        _upstream.Notes = "fifth";
        await Post(reader, "sync");
        Assert.Equal(4, Assert.Single(restarted.Published).Generation);
        Assert.Equal(5, (await Read(reader)).Generation);
    }

    [Fact]
    public async Task Neither_automatic_nor_manual_approval_can_replace_a_standalone_skill()
    {
        await using var server = new Server(this);
        using var client = Start(server);
        using var form = new MultipartFormDataContent
        {
            { new StringContent("demo"), "name" },
            { new StringContent("1.0.0"), "version" },
            { new ByteArrayContent(_upstream.Files["skills/demo/SKILL.md"]), "file", "SKILL.md" }
        };
        using var upload = await client.PostAsync("/api/v1/skills", form, Token);
        upload.EnsureSuccessStatusCode();
        const string index = "/.well-known/agent-skills/index.json";
        var before = await client.GetStringAsync(index, Token);
        await Put(client, Main with { AutoPublish = true });
        await Post(client, "sync");
        var staged = await Read(client);
        Assert.NotNull(staged.PendingDigest);
        Assert.Null(staged.ActiveRevision);
        var publication = server.Services.GetRequiredService<PluginPublication>();
        var review = await publication.PreviewAsync("demo", new PreviewRequest(staged.PendingDigest), Token);
        Assert.False(review.CanPublish);
        Assert.Contains("standalone", Assert.Single(review.Blocks));
        Assert.Equal(before, await client.GetStringAsync(index, Token));
    }

    public void Dispose()
    {
        using var db = Connection();
        SqliteConnection.ClearPool(db);
        Directory.Delete(_path, recursive: true);
    }

    private static HttpClient Start(Server server)
    {
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", SkillServerFixture.TestApiKey);
        return client;
    }

    private SqliteConnection Connection() => new($"Data Source={Path.Combine(_path, "skills.db")}");
    private async Task<object?> Sql(string sql)
    {
        await using var db = Connection();
        await db.OpenAsync(Token);
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(Token);
    }

    private static async Task<PluginSource> Read(HttpClient client) =>
        Assert.Single((await client.GetFromJsonAsync<PluginSource[]>(Base, Token))!);

    private static async Task Put(HttpClient client, PluginSourceRequest config, int expected = 200)
    {
        using var reply = await client.PutAsJsonAsync(Route, config, Token);
        Assert.Equal(expected, (int)reply.StatusCode);
    }

    private static async Task Post(HttpClient client, string action, int expected = 200)
    {
        using var reply = await client.PostAsync($"{Route}/{action}", null, Token);
        Assert.Equal(expected, (int)reply.StatusCode);
    }
}
