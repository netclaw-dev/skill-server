// -----------------------------------------------------------------------
// <copyright file="PluginPublicationTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SkillGuard;
using SkillServer.Services;
using SkillServer.Data;
using Xunit;

namespace SkillServer.Integration.Tests;

public sealed partial class PluginStagingTests
{
    private const string Root = "/api/v1/plugins/demo.tools/";
    private const string Second = "/api/v1/plugins/other/";

    private static HttpClient Operator(Server server)
    {
        var client = server.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", SkillServerFixture.TestApiKey);
        return client;
    }

    private static async Task<PluginPreview> Preview(HttpClient client, byte[] package,
        Dictionary<string, string>? aliases = null, string root = Root)
    {
        await Submit(client, package, 201, route: root + "revisions");
        return await Review(client, "sha256:" + Hex(package), aliases, root);
    }

    private static async Task<PluginPreview> Review(HttpClient client, string revision,
        Dictionary<string, string>? aliases = null, string root = Root)
    {
        using var response = await client.PostAsJsonAsync(root + "preview", new { revision, aliases }, Token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PluginPreview>(Token))!;
    }

    private static async Task<HttpStatusCode> Publish(HttpClient client, PluginPreview preview,
        Dictionary<string, string>? aliases = null)
    {
        var route = $"/api/v1/plugins/{preview.PluginId}/publish";
        using var response = await client.PostAsJsonAsync(route,
            new { preview.Revision, preview.Generation, preview.ReviewToken, aliases }, Token);
        return response.StatusCode;
    }

    [Fact]
    public async Task Exact_approval_is_single_use_even_after_an_offline_rollback()
    {
        var aliases = new Dictionary<string, string> { ["shared"] = "local-inspect" };
        PluginPreview a;
        PluginPreview b;
        await using (var server = new Server(_path))
        {
            using var client = Operator(server);
            a = await Preview(client, Package(), aliases);
            Assert.True(a.CanPublish);
            Assert.Equal(HttpStatusCode.Conflict, await Publish(client, a));
            Assert.Equal(HttpStatusCode.OK, await Publish(client, a, aliases));
            Assert.Equal(HttpStatusCode.Conflict, await Publish(client, a, aliases));
            b = await Preview(client, Package("""{"name":"example","version":"2"}""", "revised"));
            Assert.Equal("changed", Assert.Single(b.References).Change);
            Assert.Contains(b.Changes, c => c.Name == "local-inspect" && c.Change == "changed");
            Assert.Equal(HttpStatusCode.OK, await Publish(client, b));
        }
        await using var restarted = new Server(_path);
        using var admin = Operator(restarted);
        using var rollback = await admin.PostAsJsonAsync(Root + "rollback", new { generation = 2 }, Token);
        var restored = await rollback.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PublicationState>(Token);
        Assert.Equal(new PublicationState("demo.tools", 3, a.Revision, true), restored);
        Assert.Equal(HttpStatusCode.Conflict, await Publish(admin, b));
        var history = await admin.GetFromJsonAsync<PublicationEvent[]>(Root + "history", Token);
        Assert.Equal(["rollback", "publish", "publish"], history!.Select(e => e.Action));
        Assert.Equal(b.Revision, history![0].PreviousRevision);
        Assert.Contains("local-inspect", history[0].Review);
        using var withdraw = await admin.PostAsJsonAsync(Root + "withdraw", new { generation = 3 }, Token);
        Assert.Equal(new PublicationState("demo.tools", 4, null, true),
            await withdraw.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<PublicationState>(Token));
    }

    [Fact]
    public async Task Concurrent_plugins_and_standalone_uploads_cannot_steal_a_name()
    {
        await using var server = new Server(_path);
        using var client = Operator(server);
        var first = await Preview(client, Package());
        var second = await Preview(client, Package(), root: Second);
        var results = await Task.WhenAll(Publish(client, first), Publish(client, second));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], results.Order());
        var loser = results[0] == HttpStatusCode.OK ? Second : Root;
        var conflict = await Review(client, first.Revision, root: loser);
        Assert.False(conflict.CanPublish);
        Assert.Equal(2, conflict.Blocks.Length);
        const string rejected = Shared + "\nUnpublished standalone edit";
        using var form = new MultipartFormDataContent
        {
            { new StringContent("shared"), "name" },
            { new StringContent("1.0.0"), "version" },
            { new StringContent(rejected, Encoding.UTF8, "text/markdown"), "file", "SKILL.md" }
        };
        using var attempt = await client.PostAsync("/api/v1/skills", form, Token);
        Assert.Equal(HttpStatusCode.Conflict, attempt.StatusCode);
        // Also model a race where a blob reached storage before the database refused the write.
        var store = server.Services.GetRequiredService<BlobStorage>();
        var bytes = Encoding.UTF8.GetBytes(rejected);
        await store.StoreAsync(bytes, Token);
        using var blob = await client.GetAsync("/api/v1/blobs/sha256/" + Hex(bytes), Token);
        Assert.Equal(HttpStatusCode.NotFound, blob.StatusCode);
        var aliases = new Dictionary<string, string> { ["shared"] = "second-shared", ["draft"] = "second-draft" };
        Assert.Equal(HttpStatusCode.OK, await Publish(client, await Review(client, first.Revision, aliases, loser), aliases));
    }

    [Fact]
    public async Task A_new_original_name_cannot_acquire_a_retired_members_alias()
    {
        await using var server = new Server(_path);
        using var client = Operator(server);
        var aliases = new Dictionary<string, string> { ["shared"] = "local-inspect" };
        var original = await Preview(client, Package(), aliases);
        Assert.Equal(HttpStatusCode.OK, await Publish(client, original, aliases));
        var renamed = Package("""{"name":"example"}""", extra: ("skills/local-inspect/SKILL.md",
            "---\nname: local-inspect\ndescription: New owner\n---\n# New"), skills: false);
        var review = await Preview(client, renamed);
        Assert.Contains("shared", Assert.Single(review.Blocks));
        Assert.Equal(HttpStatusCode.Conflict, await Publish(client, review));
        var repository = server.Services.GetRequiredService<PluginRevisionRepository>();
        await repository.StageAsync(new PluginBinding("demo.tools", "example"), renamed,
            new PluginOrigin.ServerSync("demo", new string('a', 40)), Token);
        var publication = server.Services.GetRequiredService<PluginPublication>();
        Assert.False(await publication.TryPublishAsync("demo.tools", review.Revision, 1,
            (_, _, _) => Task.FromResult(true), Token));
        Assert.Equal(original.Revision, (await publication.ListAsync("demo.tools", Token)).ActiveRevision);
    }

    [Fact]
    public async Task Anonymous_management_and_replaying_a_declined_review_leave_no_feed()
    {
        await using var server = new Server(_path);
        using var client = Operator(server);
        using var anonymous = server.CreateClient();
        var a = await Preview(client, Package());
        foreach (var action in new[] { "preview", "publish", "decline", "rollback", "withdraw" })
        {
            using var result = await anonymous.PostAsJsonAsync(Root + action, new { a.Revision, a.Generation, a.ReviewToken }, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
        }
        foreach (var resource in new[] { "history", "revisions" })
        {
            using var result = await anonymous.GetAsync(Root + resource, Token);
            Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
        }
        using var missing = await client.PostAsJsonAsync(Root + "publish", new { a.Revision, a.ReviewToken }, Token);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        using var declined = await client.PostAsJsonAsync(Root + "decline", new { a.Revision, a.Generation }, Token);
        declined.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, await Publish(client, a));
        var listing = await client.GetFromJsonAsync<RevisionList>(Route, Token);
        Assert.Equal("rejected", Assert.Single(listing!.Items).Status);
        Assert.Equal(0, listing.Generation);
        Assert.Null(listing.ActiveRevision);
    }

    [Fact]
    public async Task A_stale_scan_cannot_authorize_the_same_bytes()
    {
        var scanner = new MutableScanner();
        await using var server = new Server(_path);
        await using var guarded = server.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("SkillServer:SkillGuard:Mode", "Normal");
            builder.ConfigureTestServices(services => services.AddSingleton<ISkillScanner>(scanner));
        });
        using var client = guarded.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", SkillServerFixture.TestApiKey);
        var reviewed = await Preview(client, Package());
        foreach (var verdict in new SkillVerdict?[] { SkillVerdict.Malicious, null, SkillVerdict.Suspicious })
        {
            scanner.Current = verdict;
            Assert.Equal(HttpStatusCode.Conflict, await Publish(client, reviewed));
            var fresh = await Review(client, reviewed.Revision);
            Assert.Equal(verdict == SkillVerdict.Suspicious, fresh.CanPublish);
            if (fresh.CanPublish)
            {
                Assert.NotEmpty(fresh.Warnings);
                Assert.Equal(HttpStatusCode.OK, await Publish(client, fresh));
            }
        }
        scanner.Current = SkillVerdict.Benign;
        var next = await Preview(client, Package("""{"name":"example","version":"2"}""", "updated"));
        Assert.Equal(HttpStatusCode.OK, await Publish(client, next));
        scanner.Current = SkillVerdict.Suspicious;
        using var rollback = await client.PostAsJsonAsync(Root + "rollback", new { generation = 2 }, Token);
        Assert.Equal(HttpStatusCode.Conflict, rollback.StatusCode);
        Assert.Equal(next.Revision, (await client.GetFromJsonAsync<RevisionList>(Route, Token))!.ActiveRevision);
    }

    private sealed class MutableScanner : ISkillScanner
    {
        public SkillVerdict? Current { get; set; } = SkillVerdict.Benign;

        public SkillVerdict Scan(string markdown, IReadOnlyList<SkillResource>? resources = null) =>
            Current ?? throw new InvalidOperationException("Unavailable");
    }
}
