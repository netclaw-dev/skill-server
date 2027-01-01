// -----------------------------------------------------------------------
// <copyright file="ArtifactDigest.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace Netclaw.SkillDistribution;

/// <summary>SHA-256 digests in the canonical <c>sha256:{64 lowercase hex}</c> form.</summary>
public static class ArtifactDigest
{
    private const string Prefix = "sha256:";

    /// <summary>Digest the exact bytes a client will download.</summary>
    public static string Compute(ReadOnlySpan<byte> served) => Prefix + ComputeHex(served);

    public static string ComputeHex(ReadOnlySpan<byte> served) => Convert.ToHexStringLower(SHA256.HashData(served));

    /// <summary>Accepts a bare or prefixed digest in any case and returns the canonical form.</summary>
    public static bool TryNormalize(string? value, [NotNullWhen(true)] out string? digest)
    {
        digest = null;
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var hex = value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? value[Prefix.Length..] : value;
        if (hex.Length != 64 || !hex.All(char.IsAsciiHexDigit))
            return false;

        digest = Prefix + hex.ToLowerInvariant();
        return true;
    }
}
