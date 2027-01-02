// -----------------------------------------------------------------------
// <copyright file="PublisherCommandTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Netclaw.SkillServer.Cli.Commands;
using Netclaw.SkillServer.Cli.Publishing;
using Xunit;

namespace Netclaw.SkillServer.Cli.Tests;

public sealed partial class ProgramDispatchTests
{
    private const string PublisherToken = "synthetic-publisher-token";
    private const string SubmissionGuid = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const string SubmissionsPath = "/api/publishers/7/skill-packs/12/submissions";
    private static readonly byte[] ZipBytes = [0x50, 0x4B, 0x03, 0x04, 1, 2, 3, 4];

    private sealed record Captured(HttpMethod Method, string Uri, string Authorization, string? ContentType, long? ContentLength, byte[] Body);

    private sealed class FakeTransport(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Captured> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content == null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
            Requests.Add(new Captured(request.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString() ?? "",
                request.Content?.Headers.ContentType?.MediaType, request.Content?.Headers.ContentLength, body));
            return respond(request);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static PublisherAccess Access => PublisherAccess.Parse("https://publisher.example", PublisherToken);

    private string WriteArchive(byte[]? bytes = null)
    {
        var path = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.zip");
        File.WriteAllBytes(path, bytes ?? ZipBytes);
        return path;
    }

    private static Task<PublisherReport> RunPublisherAsync(string[] args, FakeTransport transport, CancellationToken ct) =>
        PublisherCommand.RunAsync(CliArgsParser.Parse(["publisher", .. args]), new SkillPackClient(Access, transport), ct);

    [Fact]
    public async Task Publisher_submit_streams_the_zip_and_reports_created_then_identical()
    {
        var ct = TestContext.Current.CancellationToken;
        var archive = WriteArchive();
        var createdTransport = new FakeTransport(_ => Json(HttpStatusCode.Created, $$"""{"submissionId":"{{SubmissionGuid}}","extra":"ignored"}"""));
        var identicalTransport = new FakeTransport(_ => Json(HttpStatusCode.OK, $$"""{"submissionId":"{{SubmissionGuid}}","extra":"ignored"}"""));

        var created = await RunPublisherAsync(["submit", "7", "12", archive], createdTransport, ct);
        var identical = await RunPublisherAsync(["submit", "7", "12", archive], identicalTransport, ct);

        Assert.Empty(created.Errors);
        Assert.Empty(identical.Errors);
        Assert.True(created.Created);
        Assert.False(identical.Created);
        Assert.Equal(SubmissionGuid, created.SubmissionId);
        Assert.Equal(SubmissionGuid, identical.SubmissionId);
        Assert.All(createdTransport.Requests.Concat(identicalTransport.Requests), request =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://publisher.example" + SubmissionsPath, request.Uri);
            Assert.Equal($"Bearer {PublisherToken}", request.Authorization);
            Assert.Equal("application/zip", request.ContentType);
            Assert.Equal(ZipBytes.Length, request.ContentLength);
            Assert.Equal(ZipBytes, request.Body);
        });
    }

    [Theory]
    [InlineData("submit", 401, "publisher token")]
    [InlineData("submit", 409, "different content")]
    [InlineData("submit", 422, "invalid")]
    [InlineData("submit", 500, "HTTP 500")]
    [InlineData("status", 404, "Unknown publisher")]
    [InlineData("status", 409, "HTTP 409")]
    public async Task Publisher_reports_fixed_text_per_failure_class_without_echoing_the_body(string command, int status, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = new FakeTransport(_ => Json((HttpStatusCode)status, $$"""{"submissionId":"{{SubmissionGuid}}","status":"pending","message":"{{PublisherToken}}"}"""));
        string[] args = command == "submit" ? ["submit", "7", "12", WriteArchive()] : ["status", "7", "12", SubmissionGuid];

        var report = await RunPublisherAsync(args, transport, ct);

        Assert.Single(transport.Requests);
        Assert.Null(report.Created);
        var error = Assert.Single(report.Errors);
        Assert.Contains(expected, error);
        Assert.DoesNotContain(PublisherToken, error);
        Assert.Null(report.Status);
    }

    [Fact]
    public async Task Publisher_refuses_a_real_redirect_without_following_it_or_resending_the_token()
    {
        var ct = TestContext.Current.CancellationToken;
        var archive = WriteArchive();
        await using var server = CreateServer();
        var seen = new List<string>();
        server.Run(context =>
        {
            seen.Add(context.Request.Path);
            context.Response.StatusCode = 307;
            context.Response.Headers.Location = "/elsewhere";
            return Task.CompletedTask;
        });
        await server.StartAsync(ct);
        var access = PublisherAccess.Parse(server.Urls.Single(), PublisherToken);

        var report = await PublisherCommand.RunAsync(CliArgsParser.Parse(["publisher", "submit", "7", "12", archive]),
            new SkillPackClient(access, access.CreateHandler()), ct);

        Assert.Equal([SubmissionsPath], seen);
        Assert.Contains("redirect", Assert.Single(report.Errors));
    }

    [Fact]
    public async Task Publisher_reports_an_interrupted_response_body_as_a_server_problem_not_an_archive_problem()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = new FakeTransport(_ =>
        {
            var pipe = new System.IO.Pipelines.Pipe();
            pipe.Writer.Complete(new IOException("synthetic interruption"));
            var content = new StreamContent(pipe.Reader.AsStream());
            content.Headers.ContentType = new("application/json");
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = content };
        });

        var report = await RunPublisherAsync(["submit", "7", "12", WriteArchive()], transport, ct);

        Assert.Null(report.SubmissionId);
        Assert.Equal("The server response was interrupted.", Assert.Single(report.Errors));
    }

    [Theory]
    [InlineData("""{"submissionId":"not-a-guid"}""")]
    [InlineData("""{"submissionId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"submissionId":"{3f2504e0-4f89-41d3-9a0c-0305e82c3301}"}""")]
    [InlineData("""{}""")]
    [InlineData("not json")]
    public async Task Publisher_submit_rejects_a_receipt_without_a_valid_submission_id(string body)
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = new FakeTransport(_ => Json(HttpStatusCode.Created, body));

        var report = await RunPublisherAsync(["submit", "7", "12", WriteArchive()], transport, ct);

        Assert.Null(report.SubmissionId);
        Assert.Single(report.Errors);
    }

    [Fact]
    public async Task Publisher_status_reads_the_named_state_of_one_submission()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = new FakeTransport(_ => Json(HttpStatusCode.OK, $$"""{"submissionId":"{{SubmissionGuid.ToUpperInvariant()}}","status":"pending_review"}"""));

        var report = await RunPublisherAsync(["status", "7", "12", SubmissionGuid.ToUpperInvariant()], transport, ct);

        Assert.Empty(report.Errors);
        Assert.Equal("pending_review", report.Status);
        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"https://publisher.example{SubmissionsPath}/{SubmissionGuid}", request.Uri);
        Assert.Equal($"Bearer {PublisherToken}", request.Authorization);
    }

    [Theory]
    [InlineData("""{"submissionId":"11111111-1111-4111-8111-111111111111","status":"pending"}""")]
    [InlineData("""{"submissionId":"3f2504e0-4f89-41d3-9a0c-0305e82c3301","status":""}""")]
    [InlineData("""{"submissionId":"3f2504e0-4f89-41d3-9a0c-0305e82c3301","status":"two words"}""")]
    [InlineData("""{"submissionId":"3f2504e0-4f89-41d3-9a0c-0305e82c3301","status":"\u001b[31mred"}""")]
    [InlineData("""{"submissionId":"3f2504e0-4f89-41d3-9a0c-0305e82c3301","status":"abcdefghijklmnopqrstuvwxyz0123456"}""")]
    [InlineData("""{"submissionId":"3f2504e0-4f89-41d3-9a0c-0305e82c3301"}""")]
    public async Task Publisher_status_rejects_a_foreign_id_or_an_unbounded_state(string body)
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = new FakeTransport(_ => Json(HttpStatusCode.OK, body));

        var report = await RunPublisherAsync(["status", "7", "12", SubmissionGuid], transport, ct);

        Assert.Null(report.Status);
        Assert.Single(report.Errors);
    }

    [Theory]
    [InlineData("0", "12", SubmissionGuid)]
    [InlineData("7", "-1", SubmissionGuid)]
    [InlineData("07", "12", SubmissionGuid)]
    [InlineData("7/../1", "12", SubmissionGuid)]
    [InlineData("7", "1234567890123456789", SubmissionGuid)]
    [InlineData("7", "12", "not-a-guid")]
    [InlineData("7", "12", "00000000-0000-0000-0000-000000000000")]
    [InlineData("7", "12", "../3f2504e0-4f89-41d3-9a0c-0305e82c3301")]
    public async Task Publisher_status_builds_no_request_from_an_invalid_identifier(string publisher, string pack, string submission)
    {
        var ct = TestContext.Current.CancellationToken;
        await AssertRejectedWithoutRequestAsync(["status", publisher, pack, submission], ct);
    }

    private static async Task AssertRejectedWithoutRequestAsync(string[] args, CancellationToken ct)
    {
        var transport = new FakeTransport(_ => throw new InvalidOperationException("No request expected."));

        var report = await RunPublisherAsync(args, transport, ct);

        Assert.Empty(transport.Requests);
        Assert.Single(report.Errors);
    }

    [Fact]
    public async Task Publisher_submit_sends_nothing_for_an_unsuitable_archive_or_option()
    {
        var ct = TestContext.Current.CancellationToken;
        var invalid = new[]
        {
            WriteArchive([]),
            WriteArchive([1, 2, 3, 4, 5]),
            WriteArchive([.. ZipBytes, .. new byte[SkillPackClient.MaxArchiveBytes]]),
            _tempDir,
            Path.Combine(_tempDir, "missing.zip"),
            "",
            "  "
        };
        foreach (var archive in invalid)
            await AssertRejectedWithoutRequestAsync(["submit", "7", "12", archive], ct);

        var valid = WriteArchive();
        foreach (var extra in new[] { new[] { "--api-key", "x" }, ["--server-url", "https://other.example"], ["--dry-run"], ["--bogus"], ["--verbose"], ["--skip", "x"], ["--skip", "1"], ["--output", "json", "--output", "text"], ["--agent", "codex"], ["--version", "1"] })
            await AssertRejectedWithoutRequestAsync(["submit", "7", "12", valid, .. extra], ct);

        var limit = WriteArchive([.. ZipBytes, .. new byte[SkillPackClient.MaxArchiveBytes - ZipBytes.Length]]);
        var accepted = new FakeTransport(_ => Json(HttpStatusCode.Created, $$"""{"submissionId":"{{SubmissionGuid}}"}"""));
        Assert.Empty((await RunPublisherAsync(["submit", "7", "12", limit], accepted, ct)).Errors);
    }

    private sealed class StalledTransport(bool stallBody) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _received = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Received => _received.Task;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!stallBody)
            {
                _received.SetResult();
                await new TaskCompletionSource().Task.WaitAsync(ct);
            }
            var content = new StreamContent(new System.IO.Pipelines.Pipe().Reader.AsStream());
            content.Headers.ContentType = new("application/json");
            _received.SetResult();
            return new HttpResponseMessage(HttpStatusCode.Created) { Content = content };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publisher_deadline_covers_headers_and_body(bool stallBody)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var transport = new StalledTransport(stallBody);
        var run = PublisherCommand.RunAsync(CliArgsParser.Parse(["publisher", "submit", "7", "12", WriteArchive()]),
            new SkillPackClient(Access, transport), deadline.Token);

        await transport.Received.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await deadline.CancelAsync();

        var report = await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal("The request timed out or was canceled.", Assert.Single(report.Errors));
    }

    [Fact]
    public async Task Publisher_round_trips_over_loopback_with_its_own_credentials_and_leaks_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var archive = WriteArchive();
        await using var server = CreateServer();
        var seen = new List<string>();
        server.Run(async context =>
        {
            var request = context.Request;
            seen.Add($"{request.Method} {request.Path} {request.Headers.Authorization}");
            context.Response.ContentType = "application/json";
            if (request.Method == "POST")
            {
                using var body = new MemoryStream();
                await request.Body.CopyToAsync(body, context.RequestAborted);
                Assert.Equal(ZipBytes, body.ToArray());
                context.Response.StatusCode = 201;
                await context.Response.WriteAsync($$"""{"submissionId":"{{SubmissionGuid}}"}""", context.RequestAborted);
            }
            else
                await context.Response.WriteAsync($$"""{"submissionId":"{{SubmissionGuid}}","status":"pending"}""", context.RequestAborted);
        });
        await server.StartAsync(ct);
        var origin = server.Urls.Single();

        var missing = await RunCliAsync(["publisher", "status", "7", "12", SubmissionGuid], ct, origin, Key, publisherUrl: origin);
        var submit = await RunCliAsync(["publisher", "submit", "7", "12", archive, "--output", "json"], ct, "https://unused.test", Key,
            publisherUrl: origin, publisherToken: PublisherToken);
        var status = await RunCliAsync(["publisher", "status", "7", "12", SubmissionGuid], ct, publisherUrl: origin, publisherToken: PublisherToken);

        Assert.Equal(1, missing.ExitCode);
        Assert.Equal(0, submit.ExitCode);
        using var json = JsonDocument.Parse(submit.StdOut);
        Assert.Equal(SubmissionGuid, json.RootElement.GetProperty("submissionId").GetString());
        Assert.True(json.RootElement.GetProperty("created").GetBoolean());
        Assert.Empty(json.RootElement.GetProperty("errors").EnumerateArray());
        Assert.Equal(0, status.ExitCode);
        Assert.Contains("pending", status.StdOut);
        Assert.Equal([$"POST {SubmissionsPath} Bearer {PublisherToken}", $"GET {SubmissionsPath}/{SubmissionGuid} Bearer {PublisherToken}"], seen);
        foreach (var result in new[] { missing, submit, status })
            Assert.DoesNotContain(PublisherToken, result.StdOut + result.StdErr);
        Assert.DoesNotContain(Key, missing.StdOut + missing.StdErr + submit.StdOut + submit.StdErr);
    }
}

public sealed class PublisherAccessTests
{
    private const string PublisherToken = "synthetic-publisher-token";

    [Theory]
    [InlineData("https://publisher.example", true)]
    [InlineData("https://publisher.example/", true)]
    [InlineData("https://publisher.example:8443", true)]
    [InlineData("http://127.0.0.1:5000", true)]
    [InlineData("http://[::1]:5000/", true)]
    [InlineData("http://publisher.example", false)]
    [InlineData("http://localhost:5000", false)]
    [InlineData("http://10.0.0.5", false)]
    [InlineData("https://publisher.example/base/", false)]
    [InlineData("https://user@publisher.example", false)]
    [InlineData("https://publisher.example?x=1", false)]
    [InlineData("https://publisher.example#x", false)]
    [InlineData("ftp://publisher.example", false)]
    [InlineData("publisher.example", false)]
    public void Publisher_origin_allows_only_a_bare_trusted_origin(string origin, bool valid)
    {
        if (valid)
            Assert.Equal(origin.TrimEnd('/') + "/", PublisherAccess.Parse(origin, PublisherToken).Origin.AbsoluteUri);
        else
            Assert.Throws<InvalidDataException>(() => PublisherAccess.Parse(origin, PublisherToken));
    }

    [Theory]
    [InlineData(null, PublisherToken)]
    [InlineData("https://publisher.example", null)]
    [InlineData("https://publisher.example", "two words")]
    [InlineData("https://publisher.example", "café")]
    public void Publisher_access_needs_both_values_and_a_printable_token(string? origin, string? token)
    {
        var error = Assert.Throws<InvalidDataException>(() => PublisherAccess.Parse(origin, token));
        Assert.DoesNotContain(token ?? "-", error.Message.Replace("SKILLSERVER_PUBLISHER_TOKEN", ""));
    }
}
