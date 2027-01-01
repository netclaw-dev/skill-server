// -----------------------------------------------------------------------
// <copyright file="FeedCliTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Netclaw.SkillServer.Cli.Tests;

public sealed partial class ProgramDispatchTests
{
    [Fact]
    public async Task Install_Uses_exact_index_and_preserves_companions_in_both_agents()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Archive("demo", "first"));
        var project = CreateProject(out var nested);

        var result = await RunCliAsync(["install", feed.IndexUrl], ct, project: nested,
            url: "https://unused.test", key: "unrelated-publisher-key");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("first", ReadSkillFile(project, ".agents", "demo", "references/notes.md"));
        Assert.Equal("first", ReadSkillFile(project, ".claude", "demo", "references/notes.md"));
        using var receipt = ReadFeedReceipt(project);
        Assert.Equal(feed.IndexUrl, receipt.RootElement.GetProperty("source").GetString());
        var installed = Assert.Single(receipt.RootElement.GetProperty("skills").EnumerateArray());
        Assert.Equal("1.0.0", installed.GetProperty("version").GetString());
        Assert.Contains("references/notes.md", installed.GetProperty("files").EnumerateObject().Select(file => file.Name));
        Assert.Equal(["/packs/demo/.well-known/agent-skills/index.json", "/packs/demo/.well-known/agent-skills/files/demo.zip"],
            feed.Requests.ToArray());
        Assert.Empty(feed.Authorization);
    }

    [Fact]
    public async Task Install_Does_not_activate_a_verified_skill_if_a_later_digest_fails()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Archive("demo", "first"),
            FeedFixture.Markdown("later", "Invalid digest fixture.") with { InvalidDigest = true });
        var project = CreateProject(out _);

        var result = await RunCliAsync(["install", feed.BaseUrl, "--agent", "codex"], ct, project: project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("digest mismatch", result.StdErr);
        Assert.False(Directory.Exists(Path.Combine(project, ".agents", "skills")));
        Assert.False(File.Exists(Path.Combine(project, ".skillserver", "feed.json")));
    }

    [Fact]
    public async Task Install_Rejects_an_unmanaged_copy_and_leaves_it_intact()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Markdown("demo", "From the feed."));
        var project = CreateProject(out _);
        var destination = Path.Combine(project, ".claude", "skills", "demo");
        Directory.CreateDirectory(destination);
        await File.WriteAllTextAsync(Path.Combine(destination, "SKILL.md"), "Local copy.", ct);

        var result = await RunCliAsync(["install", feed.IndexUrl], ct, project: project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Conflict for 'demo' in claude-code", result.StdErr);
        Assert.Equal("Local copy.", ReadSkillFile(project, ".claude", "demo", "SKILL.md"));
        Assert.False(Directory.Exists(Path.Combine(project, ".agents", "skills")));
        Assert.Single(feed.Requests);
    }

    private string CreateProject(out string nested)
    {
        var project = Path.Combine(_tempDir, "project");
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        nested = Path.Combine(project, "nested");
        Directory.CreateDirectory(nested);
        return project;
    }

    private static JsonDocument ReadFeedReceipt(string project) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(project, ".skillserver", "feed.json")));

    private static string ReadSkillFile(string project, string agent, string skill, string path) =>
        File.ReadAllText(Path.Combine(project, agent, "skills", skill, path));

    private sealed class FeedFixture : IAsyncDisposable
    {
        private const string IndexPath = "/packs/demo/.well-known/agent-skills/index.json";
        private const string FilesPath = "/packs/demo/.well-known/agent-skills/files/";
        private readonly WebApplication _app;
        private FixtureSkill[] _skills = [];
        public ConcurrentQueue<string> Requests { get; } = new();
        public ConcurrentQueue<string> Authorization { get; } = new();
        public string IndexUrl => $"{_app.Urls.Single()}{IndexPath}";
        public string BaseUrl => $"{_app.Urls.Single()}/packs/demo/";

        private FeedFixture(WebApplication app)
        {
            _app = app;
            app.Use(async (context, next) =>
            {
                Requests.Enqueue(context.Request.Path.Value!);
                if (context.Request.Headers.TryGetValue("Authorization", out var header))
                    Authorization.Enqueue(header.ToString());
                await next(context);
            });
            app.MapGet(IndexPath, () =>
            {
                var skills = Volatile.Read(ref _skills);
                var entries = skills.Select(skill => new
                {
                    name = skill.Name,
                    description = "Example.",
                    type = skill.Type,
                    url = $"files/{skill.FileName}",
                    digest = $"sha256:{(skill.InvalidDigest ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(skill.Bytes)))}",
                    version = skill.Version
                });
                var index = new Dictionary<string, object>
                {
                    ["$schema"] = "https://schemas.agentskills.io/discovery/0.2.0/schema.json",
                    ["skills"] = entries
                };
                return Results.Json(index);
            });
            app.MapGet(FilesPath + "{file}", (string file) =>
            {
                var skill = Volatile.Read(ref _skills).SingleOrDefault(skill => skill.FileName == file);
                return skill is null ? Results.NotFound() : Results.Bytes(skill.Bytes);
            });
        }

        public static async Task<FeedFixture> StartAsync(CancellationToken ct)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var fixture = new FeedFixture(app);
            await app.StartAsync(ct);
            return fixture;
        }

        public void SetSkills(params FixtureSkill[] skills) => Volatile.Write(ref _skills, skills);

        public static FixtureSkill Markdown(string name, string body, string version = "1.0.0") =>
            new(name, "skill-md", $"{name}.md", Encoding.UTF8.GetBytes(SkillText(name, body)), version);

        public static FixtureSkill Archive(string name, string notes, string version = "1.0.0")
        {
            using var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var skill = new StreamWriter(zip.CreateEntry("SKILL.md").Open()))
                    skill.Write(SkillText(name, "An inert fixture."));
                using var companion = new StreamWriter(zip.CreateEntry("references/notes.md").Open());
                companion.Write(notes);
            }
            return new(name, "archive", $"{name}.zip", output.ToArray(), version);
        }

        private static string SkillText(string name, string body) =>
            $"---\nname: {name}\ndescription: Example.\n---\n\n{body}\n";

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }

    private sealed record FixtureSkill(
        string Name, string Type, string FileName, byte[] Bytes, string Version, bool InvalidDigest = false);
}
