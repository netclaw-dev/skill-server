// -----------------------------------------------------------------------
// <copyright file="GitHubSnapshot.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using ICSharpCode.SharpZipLib.Checksum;
using Netclaw.AgentPlugins;

namespace SkillServer.Services;

internal sealed record SnapshotPackage(byte[] Archive, string? Review);

internal sealed class GitHubSnapshot(HttpClient client, TimeProvider clock) : IDisposable
{
    internal static GitHubSnapshot Create(TimeProvider clock) => new(new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }), clock);

    public void Dispose() => client.Dispose();

    internal async Task<PluginOrigin.ServerSync> ResolveAsync(PluginSource source, CancellationToken ct)
    {
        if (source.Commit is { } pin)
            return new(source.SourceId, pin);

        var git = $"https://api.github.com/repos/{source.Repository}/git";
        var reference = source.Branch is { } branch ? $"heads/{branch}" : $"tags/{source.Tag}";
        var url = $"{git}/ref/{reference}";
        for (var depth = 0; depth < 5; depth++)
        {
            var data = await DownloadAsync(url, 256 * 1024, ct);
            try
            {
                using var response = JsonDocument.Parse(data, new JsonDocumentOptions { AllowDuplicateProperties = false });
                var root = response.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    depth == 0 && (!root.TryGetProperty("ref", out var name) || name.ToString() != $"refs/{reference}") ||
                    !root.TryGetProperty("object", out var target) || target.ValueKind != JsonValueKind.Object ||
                    !target.TryGetProperty("type", out var type) || !target.TryGetProperty("sha", out var sha) ||
                    sha.ValueKind != JsonValueKind.String || sha.GetString() is not { } id || !PluginSourceRequest.IsCommit(id))
                    break;
                if (type.ToString() == "commit")
                    return new(source.SourceId, id);
                if (source.Tag is null || type.ToString() != "tag")
                    break;
                url = $"{git}/tags/{id}";
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // JsonDocument can defer invalid Unicode escapes until a string is read.
                throw new SourceException(502, "GitHub returned an invalid ref response.");
            }
        }
        throw new SourceException(502, "GitHub did not resolve the configured ref to a commit.");
    }

    internal async Task<SnapshotPackage> PackageAsync(PluginSource source, PluginOrigin.ServerSync origin, CancellationToken ct)
    {
        var url = $"https://codeload.github.com/{source.Repository}/zip/{origin.ResolvedCommit}";
        var data = await DownloadAsync(url, PluginReader.MaxArchiveBytes, ct);
        var wrapper = $"{source.Repository.Split('/')[1]}-{origin.ResolvedCommit}";
        return Package(data, wrapper, source.Path, ct);
    }

    private async Task<byte[]> DownloadAsync(string url, int limit, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("SkillServer/1.0");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var headers = response.Headers;
        if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden || !response.IsSuccessStatusCode && headers.RetryAfter is not null)
        {
            var now = clock.GetUtcNow();
            var retry = headers.RetryAfter?.Date ?? now.Add(headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(1));
            if (headers.TryGetValues("X-RateLimit-Reset", out var resets) &&
                long.TryParse(resets.FirstOrDefault(), CultureInfo.InvariantCulture, out var reset) &&
                reset > retry.ToUnixTimeSeconds() && reset <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                retry = DateTimeOffset.FromUnixTimeSeconds(reset);
            throw new SourceException(429, "GitHub refused the request. Check public access and retry after backoff.", retry);
        }
        if (response.StatusCode != HttpStatusCode.OK)
            throw new SourceException(502, $"GitHub returned HTTP {(int)response.StatusCode}. Check repository and ref.");
        await response.Content.LoadIntoBufferAsync(limit, ct);
        return await response.Content.ReadAsByteArrayAsync(ct);
    }

    internal static SnapshotPackage Package(byte[] data, string wrapper, string root, CancellationToken ct)
    {
        // Reject ZIP64 and excessive directory counts before ZipArchive materializes the entries.
        var end = data.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        if (data.Length > PluginReader.MaxArchiveBytes || end < 0 || data.Length - end < 22 ||
            BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(end + 10)) is 0 or > 4096)
            throw new InvalidDataException("Invalid or oversized GitHub ZIP.");

        using var zip = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read,
            leaveOpen: false, entryNameEncoding: new UTF8Encoding(false, true));
        if (zip.Comment.Length != 0 && !zip.Comment.Equals(wrapper[^40..], StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected GitHub archive commit.");
        var prefix = root.Length == 0 ? "" : root + "/";
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? archiveRoot = null;
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var remaining = 32 * 1024 * 1024;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.FullName;
            var directory = name.EndsWith('/');
            var type = (entry.ExternalAttributes >> 16) & 0xf000;
            const FileAttributes special = FileAttributes.Device | FileAttributes.ReparsePoint;
            if (entry.IsEncrypted || ((FileAttributes)entry.ExternalAttributes & special) != 0 ||
                type != 0 && type != (directory ? 0x4000 : 0x8000))
                throw new SourceException(422, "GitHub ZIP contains a link, special file or encrypted entry. Use a regular-file tree.");

            var pathName = directory ? name[..^1] : name;
            if (!name.StartsWith(wrapper + "/", StringComparison.OrdinalIgnoreCase) ||
                !PluginSourceRequest.IsSafePath(pathName) || !paths.Add(pathName))
                throw new SourceException(422, "Unexpected GitHub wrapper, unsafe path or duplicate ZIP entry.");
            archiveRoot ??= name[..(wrapper.Length + 1)];
            if (!name.StartsWith(archiveRoot, StringComparison.Ordinal))
                throw new SourceException(422, "GitHub ZIP has multiple root directories.");
            if (paths.Count > 4096 || entry.Length > 4 * 1024 * 1024 || entry.Length > remaining || directory && entry.Length != 0)
                throw new SourceException(422, "GitHub ZIP exceeds the file count or expanded size limits.");
            if (directory)
                continue;

            remaining -= (int)entry.Length;
            var path = name[archiveRoot.Length..];
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            using var stream = entry.Open();
            var contents = new byte[(int)entry.Length];
            stream.ReadExactly(contents);
            var crc = new Crc32();
            crc.Update(contents);
            if (stream.ReadByte() != -1 || crc.Value != entry.Crc32)
                throw new InvalidDataException("Corrupt GitHub ZIP entry.");
            files.Add(path[prefix.Length..], contents);
        }
        if (files.Count == 0)
            throw new SourceException(422, "Plugin directory missing or empty. Check path and case.");
        var inspection = PluginReader.InspectFiles(files);
        var archive = PluginPackage.Create(files, inspection);
        // Exclusions leave no trace in the resulting ZIP. Keep this signal at the source boundary.
        var excluded = inspection.Files.Where(f => f.Kind == PluginFileKind.Excluded).ToArray();
        var warning = excluded.Length == 0 ? null :
            $"Excluded {excluded.Length} source file(s) during packaging. Check the source before approval. " +
            string.Join(", ", excluded.Take(10).Select(f => f.Path));
        return new SnapshotPackage(archive, warning);
    }
}
