// -----------------------------------------------------------------------
// <copyright file="VerifiedArtifactClient.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;

namespace Netclaw.SkillClient;

public sealed partial class SkillServerClient
{
    public Task<VerifiedArtifactDownload> DownloadNativeSkillArtifactAsync(
        NativeSkillArtifact artifact,
        Stream destination,
        CancellationToken ct = default)
    {
        return DownloadVerifiedArtifactAsync(artifact.Url, artifact.Digest, destination, ct);
    }

    public Task<VerifiedArtifactDownload> DownloadNativeSubAgentArtifactAsync(
        NativeSubAgentVersionDetail subAgentVersion,
        Stream destination,
        CancellationToken ct = default)
    {
        return DownloadVerifiedArtifactAsync(subAgentVersion.Url, subAgentVersion.Digest, destination, ct);
    }

    public async Task<byte[]> DownloadVerifiedArtifactBytesAsync(
        string url,
        string expectedDigest,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedDigest);
        var expectedHex = NormalizeSha256Digest(expectedDigest);
        if (expectedHex.Length != 64 || !expectedHex.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("Expected a SHA-256 artifact digest.");

        var bytes = await ReadBoundedAsync(url, 64 * 1024 * 1024, ct);
        if (bytes.Length == 0 || Convert.ToHexStringLower(SHA256.HashData(bytes)) != expectedHex)
            throw new InvalidDataException("Downloaded artifact digest mismatch or empty artifact.");
        return bytes;
    }

    public async Task<VerifiedArtifactDownload> DownloadVerifiedArtifactAsync(
        string url,
        string expectedDigest,
        Stream destination,
        CancellationToken ct = default)
    {
        if (!destination.CanWrite)
            throw new ArgumentException("Destination stream must be writable.", nameof(destination));

        var bytes = await DownloadVerifiedArtifactBytesAsync(url, expectedDigest, ct);
        await destination.WriteAsync(bytes, ct);
        return new VerifiedArtifactDownload
        {
            Url = url,
            Digest = $"sha256:{NormalizeSha256Digest(expectedDigest)}",
            SizeBytes = bytes.Length
        };
    }

    private static string NormalizeSha256Digest(string digest)
    {
        return digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            ? digest[7..].ToLowerInvariant()
            : digest.ToLowerInvariant();
    }

    private static string FormatSha256Digest(byte[] hashBytes) => $"sha256:{Convert.ToHexStringLower(hashBytes)}";
}
