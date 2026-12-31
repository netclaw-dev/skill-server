// -----------------------------------------------------------------------
// <copyright file="SkillGuardModel.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;

namespace SkillGuard;

/// <summary>Bundled assets for the Fast v3 model. Verify bytes before passing them to a parser or native runtime.</summary>
internal static class SkillGuardModel
{
    internal static readonly Asset Manifest = new("manifest.json", 1587,
        "82163603a0072013a44ade7f63445b756bfddae4771b9c524787b2c2c394c4ea");
    internal static readonly Asset Tokenizer = new("skillguard_bpe_12k_v3.json", 840687,
        "388ae75943d741c37b9be0ed3c51da770d1185e6e275295981939a4aeb7cdffc");
    internal static readonly Asset Weights = new("skillguard_int8.onnx", 10627270,
        "7e0be8eb86668d1f6acc6b18df7a643404900d4f97c04fe1d2bf81301fea5d48");

    internal sealed record Asset(string Name, int Size, string Sha256)
    {
        internal byte[] Load(string directory)
        {
            using var stream = File.OpenRead(Path.Combine(directory, Name));
            if (stream.Length != Size)
                throw new InvalidDataException($"Unexpected SkillGuard Fast asset length for {Name}.");
            var bytes = new byte[Size];
            stream.ReadExactly(bytes);
            if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != Sha256)
                throw new InvalidDataException($"Unexpected SkillGuard Fast asset checksum for {Name}.");
            return bytes;
        }
    }
}
