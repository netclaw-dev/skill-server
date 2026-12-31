// -----------------------------------------------------------------------
// <copyright file="ClientForwardCompatTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Text;
using Netclaw.SkillClient;
using Xunit;

namespace SkillServer.Integration.Tests;

/// <summary>
/// Forward-compatibility hardening for the native manifest client (issue #93):
/// a client built against today's schema must tolerate unknown resource kinds,
/// unknown artifact types, and unrecognized fields that a newer server may emit,
/// rather than failing to parse them.
/// </summary>
public sealed class ClientForwardCompatTests
{
    private sealed class CannedJsonHandler(string json, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }

    private static SkillServerClient CreateClient(string json)
    {
        var httpClient = new HttpClient(new CannedJsonHandler(json))
        {
            BaseAddress = new Uri("http://localhost/")
        };
        return new SkillServerClient(httpClient);
    }

    [Fact]
    public async Task Reads_explicit_index_and_rejects_other_origins_or_schema_versions()
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = new CannedJsonHandler("""
            {"$schema":"https://schemas.agentskills.io/discovery/0.2.0/schema.json","skills":[]}
            """);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://registry.test/") };
        using var client = new SkillServerClient(http);

        Assert.Empty((await client.GetRfcIndexAtAsync(new("https://registry.test/packs/demo/index.json"), ct)).Skills);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetRfcIndexAtAsync(new("https://elsewhere.test/index.json"), ct));
        Assert.Equal(1, handler.Requests);

        using var legacy = CreateClient("""{"skills":[]}""");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            legacy.GetRfcIndexAtAsync(new("http://localhost/index.json"), ct));
    }

    [Fact]
    public async Task GetManifest_WithUnknownLinkAndTopLevelField_IsTolerated()
    {
        const string json = """
            {
              "$schema": "https://netclaw.dev/manifest/v1",
              "apiVersion": "v1",
              "futureTopLevelField": { "anything": [1, 2, 3] },
              "versions": {
                "v1": {
                  "self": { "href": "/manifest.json" },
                  "skills": { "href": "/skills/v1/index.json" },
                  "subagents": { "href": "/subagents/v1/index.json" },
                  "skillSearch": { "href": "/api/v1/skills" },
                  "subagentSearch": { "href": "/api/v1/subagents" },
                  "futureCollection": { "href": "/api/v1/future/index.json" }
                }
              }
            }
            """;

        using var client = CreateClient(json);
        var ct = TestContext.Current.CancellationToken;

        var manifest = await client.GetManifestAsync(ct);

        Assert.NotNull(manifest);
        Assert.Equal("/skills/v1/index.json", manifest.Versions["v1"].Skills.Href);
        Assert.Equal("/subagents/v1/index.json", manifest.Versions["v1"].SubAgents.Href);
        Assert.Null(await client.GetNativePluginIndexAsync(ct));
    }

    [Fact]
    public async Task IncompletePluginInventoryIsNotAWithdrawal()
    {
        var ct = TestContext.Current.CancellationToken;
        using var native = CreateClient("""
            {"kind":"plugin-index","plugins":[{"pluginId":"demo","generation":2,"version":null,"skills":[]}]}
            """);
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() =>
            native.GetNativePluginIndexAsync(new NativeManifestLink { Href = "/plugins" }, ct));

        using var broken = CreateClient("""
            {"skills":[],"pluginGroups":[{"pluginId":"demo","generation":2,"names":["example"],
              "revision":"sha256:1111111111111111111111111111111111111111111111111111111111111111"}]}
            """);
        await Assert.ThrowsAsync<InvalidDataException>(() => broken.GetRfcIndexAsync(ct));
        using var legacy = CreateClient("""{"skills":[]}""");
        Assert.Null((await legacy.GetRfcIndexAsync(ct))!.PluginGroups);
    }

    [Theory]
    [InlineData("https://elsewhere.test/plugin.zip")]
    [InlineData("//elsewhere.test/plugin.zip")]
    [InlineData("https://registry.test:8080/plugin.zip")]
    [InlineData("http://registry.test/plugin.zip")]
    [InlineData("https://user@registry.test/plugin.zip")]
    [InlineData("/plugins/%2e%2e/private")]
    public async Task AuthenticatedFeedClientRejectsUnsafeLinksBeforeSending(string url)
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = new CannedJsonHandler("{}");
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://registry.test/") };
        http.DefaultRequestHeaders.Authorization = new("Bearer", "fixture");
        using var client = new SkillServerClient(http);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetNativePluginIndexAsync(new NativeManifestLink { Href = url }, ct));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.DownloadVerifiedArtifactBytesAsync(url, new string('0', 64), ct));
        Assert.Equal(0, handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.PartialContent)]
    public async Task RejectsRedirectsAndPartialFeeds(HttpStatusCode status)
    {
        var handler = new CannedJsonHandler("""{"skills":[]}""", status);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://registry.test/") };
        using var client = new SkillServerClient(http);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetRfcIndexAsync(TestContext.Current.CancellationToken));
        Assert.Equal(status, error.StatusCode);
    }

    [Fact]
    public async Task RespectsSmallerClientDownloadLimit()
    {
        using var http = new HttpClient(new CannedJsonHandler("""{"skills":[]}"""))
        {
            BaseAddress = new Uri("https://registry.test/"),
            MaxResponseContentBufferSize = 8
        };
        using var client = new SkillServerClient(http);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetRfcIndexAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpRequestError.ConfigurationLimitExceeded, error.HttpRequestError);
    }

    [Fact]
    public async Task GetNativeSkillPage_WithUnknownKindAndExtraFields_IsTolerated()
    {
        const string json = """
            {
              "kind": "future-skill-page-kind",
              "range": "0-1",
              "unexpectedCollectionField": ["ignore", "me"],
              "items": [
                {
                  "name": "example-skill",
                  "latestVersion": "1.0.0",
                  "versionRange": { "min": "1.0.0", "max": "1.0.0", "count": 1 },
                  "href": "/skills/v1/example-skill/index.json",
                  "futureItemField": "ignored"
                }
              ],
              "links": { "self": { "href": "/skills/v1/pages/0.json" } }
            }
            """;

        using var client = CreateClient(json);
        var ct = TestContext.Current.CancellationToken;

        var page = await client.GetNativeSkillPageAsync("skills/v1/pages/0.json", ct);

        Assert.NotNull(page);
        // Unknown kind values round-trip as opaque strings instead of failing.
        Assert.Equal("future-skill-page-kind", page.Kind);
        var item = Assert.Single(page.Items);
        Assert.Equal("example-skill", item.Name);
        Assert.Equal("/skills/v1/example-skill/index.json", item.Href);
    }

    [Fact]
    public async Task GetNativeSkillVersion_WithUnknownArtifactType_IsTolerated()
    {
        const string json = """
            {
              "kind": "skill-version",
              "artifact": {
                "name": "example-skill",
                "version": "1.0.0",
                "type": "oci-image",
                "description": "A future artifact type older clients do not understand.",
                "url": "/api/v1/skills/example-skill/1.0.0/artifact.oci",
                "digest": "sha256:1111111111111111111111111111111111111111111111111111111111111111",
                "futureArtifactField": 42
              },
              "routesToSubagent": null,
              "links": { "self": { "href": "/skills/v1/example-skill/versions/1.0.0.json" } }
            }
            """;

        using var client = CreateClient(json);
        var ct = TestContext.Current.CancellationToken;

        var detail = await client.GetNativeSkillVersionByHrefAsync(
            "skills/v1/example-skill/versions/1.0.0.json", ct);

        Assert.NotNull(detail);
        // An unrecognized artifact type is surfaced verbatim so a caller can skip
        // it, rather than causing deserialization to throw.
        Assert.Equal("oci-image", detail.Artifact.Type);
        Assert.Null(detail.RoutesToSubagent);
    }

    [Fact]
    public async Task ResolveVersionAsync_WithNoCompatibleVersion_ThrowsNotSupportedException()
    {
        const string json = """
            {
              "$schema": "https://netclaw.dev/manifest/v1",
              "apiVersion": "v2",
              "versions": {
                "v2": {
                  "self": { "href": "/manifest.json" },
                  "skills": { "href": "/skills/v2/index.json" },
                  "subagents": { "href": "/subagents/v2/index.json" },
                  "skillSearch": { "href": "/api/v2/skills" },
                  "subagentSearch": { "href": "/api/v2/subagents" }
                }
              }
            }
            """;

        using var client = CreateClient(json);
        var ct = TestContext.Current.CancellationToken;

        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => client.ResolveVersionAsync(ct));
        Assert.Contains("v2", ex.Message);
        Assert.Contains("v1", ex.Message);
    }
}
