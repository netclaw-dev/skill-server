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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Install_Uses_exact_index_and_preserves_companions_in_both_agents(bool linkedWorktree)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Archive("demo", "first"));
        var project = CreateProject(out var nested, linkedWorktree);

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

    [Fact]
    public async Task Install_Explains_how_to_correct_a_base_URL_without_probing_another_path()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        var project = CreateProject(out _);

        var result = await RunCliAsync(["install", feed.BaseUrl.TrimEnd('/')], ct, project: project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("HTTP 404", result.StdErr);
        Assert.Contains("add a trailing slash or supply the full index URL", result.StdErr);
        Assert.Equal("/packs/demo", Assert.Single(feed.Requests));
        Assert.False(File.Exists(Path.Combine(project, ".skillserver", "feed.json")));
    }

    [Fact]
    public async Task Install_Distinguishes_reinstall_from_a_different_source_or_targets()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Markdown("demo", "Original."));
        var project = CreateProject(out _);
        Assert.Equal(0, (await RunCliAsync(["install", feed.BaseUrl], ct, project: project)).ExitCode);
        var receipt = Path.Combine(project, ".skillserver", "feed.json");
        var before = File.ReadAllBytes(receipt);
        feed.Requests.Clear();

        var differentSource = await RunCliAsync(["install", feed.IndexUrl + ".other"], ct, project: project);
        Assert.Equal(1, differentSource.ExitCode);
        Assert.Contains("one feed per project", differentSource.StdErr);
        Assert.DoesNotContain("skillserver update", differentSource.StdErr);

        var differentTargets = await RunCliAsync(["install", feed.IndexUrl, "--agent", "codex"], ct, project: project);
        Assert.Equal(1, differentTargets.ExitCode);
        Assert.Contains("different agent targets", differentTargets.StdErr);
        Assert.DoesNotContain("skillserver update", differentTargets.StdErr);

        var retry = await RunCliAsync(["install", feed.IndexUrl, "--agent", "claude-code", "--agent", "codex"], ct,
            project: project);
        Assert.Equal(1, retry.ExitCode);
        Assert.Contains("skillserver update", retry.StdErr);
        Assert.Equal(before, File.ReadAllBytes(receipt));
        Assert.Empty(feed.Requests);
    }

    [Fact]
    public async Task Update_Previews_applies_replacements_and_requires_opt_in_for_new_members()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Archive("demo", "first"), FeedFixture.Markdown("retired", "Keep this."));
        var project = CreateProject(out _);
        Assert.Equal(0, (await RunCliAsync(["install", feed.IndexUrl], ct, project: project)).ExitCode);
        feed.SetSkills(FeedFixture.Archive("demo", "second", "2.0.0"), FeedFixture.Markdown("new", "New member."));

        feed.Requests.Clear();
        var preview = await RunCliAsync(["update", "--check"], ct, project: project);
        Assert.Equal(0, preview.ExitCode);
        Assert.Contains("Update: demo", preview.StdOut);
        Assert.Contains("New in feed: new", preview.StdOut);
        Assert.Contains("Absent from feed: retired", preview.StdOut);
        Assert.Single(feed.Requests);
        Assert.Equal("first", ReadSkillFile(project, ".agents", "demo", "references/notes.md"));

        var update = await RunCliAsync(["update"], ct, project: project);
        Assert.Equal(0, update.ExitCode);
        Assert.Equal("second", ReadSkillFile(project, ".agents", "demo", "references/notes.md"));
        Assert.Equal("second", ReadSkillFile(project, ".claude", "demo", "references/notes.md"));
        Assert.False(Directory.Exists(Path.Combine(project, ".agents", "skills", "new")));
        Assert.Contains("Keep this.", ReadSkillFile(project, ".agents", "retired", "SKILL.md"));

        var include = await RunCliAsync(["update", "--include-new"], ct, project: project);
        Assert.Equal(0, include.ExitCode);
        Assert.Contains("New member.", ReadSkillFile(project, ".claude", "new", "SKILL.md"));
        using var receipt = ReadFeedReceipt(project);
        var skills = receipt.RootElement.GetProperty("skills").EnumerateArray().ToArray();
        Assert.Equal(3, skills.Length);
        Assert.Equal("2.0.0", skills.Single(skill => skill.GetProperty("name").GetString() == "demo")
            .GetProperty("version").GetString());
    }

    [Fact]
    public async Task Update_Does_not_overwrite_a_locally_edited_copy()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Archive("demo", "first"));
        var project = CreateProject(out _);
        Assert.Equal(0, (await RunCliAsync(["install", feed.IndexUrl], ct, project: project)).ExitCode);
        await File.WriteAllTextAsync(Path.Combine(project, ".claude", "skills", "demo", "references", "notes.md"),
            "Local edit.", ct);
        feed.SetSkills(FeedFixture.Archive("demo", "second", "2.0.0"));

        feed.Requests.Clear();
        var result = await RunCliAsync(["update"], ct, project: project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Conflict for 'demo' in claude-code", result.StdErr);
        Assert.Single(feed.Requests);
        Assert.Equal("first", ReadSkillFile(project, ".agents", "demo", "references/notes.md"));
        Assert.Equal("Local edit.", ReadSkillFile(project, ".claude", "demo", "references/notes.md"));
    }

    [Fact]
    public async Task Update_Leaves_the_files_and_receipt_if_artifact_verification_fails()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Archive("demo", "first"), FeedFixture.Markdown("later", "First."));
        var project = CreateProject(out _);
        Assert.Equal(0, (await RunCliAsync(["install", feed.IndexUrl], ct, project: project)).ExitCode);
        var receipt = Path.Combine(project, ".skillserver", "feed.json");
        var before = File.ReadAllBytes(receipt);
        feed.SetSkills(FeedFixture.Archive("demo", "second", "2.0.0"),
            FeedFixture.Markdown("later", "Second.", "2.0.0") with { InvalidDigest = true });

        var result = await RunCliAsync(["update"], ct, project: project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("digest mismatch", result.StdErr);
        Assert.Equal(before, File.ReadAllBytes(receipt));
        Assert.Equal("first", ReadSkillFile(project, ".agents", "demo", "references/notes.md"));
        Assert.Equal("first", ReadSkillFile(project, ".claude", "demo", "references/notes.md"));
        Assert.Contains("First.", ReadSkillFile(project, ".agents", "later", "SKILL.md"));
    }

    [Fact]
    public async Task Update_Restores_earlier_replacements_if_a_copy_changes_during_staging()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Archive("demo", "first"), FeedFixture.Markdown("later", "First."));
        var project = CreateProject(out _);
        Assert.Equal(0, (await RunCliAsync(["install", feed.IndexUrl], ct, project: project)).ExitCode);
        var receipt = Path.Combine(project, ".skillserver", "feed.json");
        var before = File.ReadAllBytes(receipt);
        feed.SetSkills(FeedFixture.Archive("demo", "second", "2.0.0"), FeedFixture.Markdown("later", "Second.", "2.0.0"));
        feed.OnArtifactRequested = file =>
        {
            if (file == "later.md")
                File.WriteAllText(Path.Combine(project, ".claude", "skills", "later", "SKILL.md"), "Concurrent local edit.");
        };

        var result = await RunCliAsync(["update"], ct, project: project);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Conflict for 'later' in claude-code", result.StdErr);
        Assert.Equal(before, File.ReadAllBytes(receipt));
        Assert.Equal("first", ReadSkillFile(project, ".agents", "demo", "references/notes.md"));
        Assert.Equal("first", ReadSkillFile(project, ".claude", "demo", "references/notes.md"));
        Assert.Contains("First.", ReadSkillFile(project, ".agents", "later", "SKILL.md"));
        Assert.Equal("Concurrent local edit.", ReadSkillFile(project, ".claude", "later", "SKILL.md"));
    }

    [Fact]
    public async Task Update_Reports_an_authorization_failure_without_probing_another_url()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Markdown("demo", "First."));
        var project = CreateProject(out _);
        Assert.Equal(0, (await RunCliAsync(["install", feed.IndexUrl], ct, project: project)).ExitCode);
        feed.Requests.Clear();
        feed.IndexStatus = StatusCodes.Status401Unauthorized;

        var result = await RunCliAsync(["update"], ct, project: project, key: "unrelated-publisher-key");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("HTTP 401", result.StdErr);
        Assert.Equal("/packs/demo/.well-known/agent-skills/index.json", Assert.Single(feed.Requests));
        Assert.Empty(feed.Authorization);
        Assert.Contains("First.", ReadSkillFile(project, ".agents", "demo", "SKILL.md"));
    }

    [Fact]
    public async Task Install_and_update_ignore_an_empty_git_marker_above_the_project()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var feed = await FeedFixture.StartAsync(ct);
        feed.SetSkills(FeedFixture.Markdown("demo", "Original."));
        var parent = Path.Combine(_tempDir, "parent");
        Directory.CreateDirectory(Path.Combine(parent, ".git"));
        var project = Path.Combine(parent, "project");
        Directory.CreateDirectory(project);

        Assert.Equal(0, (await RunCliAsync(["install", feed.IndexUrl, "--agent", "codex"], ct,
            project: project)).ExitCode);
        Assert.False(Directory.Exists(Path.Combine(parent, ".skillserver")));
        feed.SetSkills(FeedFixture.Markdown("demo", "Changed."));
        Assert.Equal(0, (await RunCliAsync(["update"], ct, project: project)).ExitCode);
        Assert.Contains("Changed.", ReadSkillFile(project, ".agents", "demo", "SKILL.md"));
    }

    private string CreateProject(out string nested, bool linkedWorktree = false)
    {
        var project = Path.Combine(_tempDir, "project");
        nested = Path.Combine(project, "nested");
        Directory.CreateDirectory(nested);
        var marker = Path.Combine(project, ".git");
        if (linkedWorktree)
        {
            var gitDirectory = Path.Combine(_tempDir, "worktree-metadata");
            Directory.CreateDirectory(gitDirectory);
            File.WriteAllText(Path.Combine(gitDirectory, "HEAD"), "ref: refs/heads/main\n");
            File.WriteAllText(Path.Combine(gitDirectory, "commondir"), "..\n");
            File.WriteAllText(marker, "gitdir: ../worktree-metadata\n");
        }
        else
        {
            Directory.CreateDirectory(Path.Combine(marker, "objects"));
            File.WriteAllText(Path.Combine(marker, "HEAD"), "ref: refs/heads/main\n");
        }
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
        public Action<string>? OnArtifactRequested { get; set; }
        public int IndexStatus { get; set; } = StatusCodes.Status200OK;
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
            app.MapGet(IndexPath, IResult () =>
            {
                if (IndexStatus != StatusCodes.Status200OK)
                    return Results.StatusCode(IndexStatus);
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
                OnArtifactRequested?.Invoke(file);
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
