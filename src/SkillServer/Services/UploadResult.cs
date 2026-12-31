// -----------------------------------------------------------------------
// <copyright file="UploadResult.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using SkillGuard;
using SkillServer.Models;

namespace SkillServer.Services;

public closed record UploadResult;

public sealed record Uploaded : UploadResult
{
    public SkillName Name { get; }
    public SkillVersionString Version { get; }
    public Sha256Digest Digest { get; }
    public SkillVerdict? Verdict { get; }

    public Uploaded(SkillName name, SkillVersionString version, Sha256Digest digest, SkillVerdict? verdict = null)
    {
        // The default value of a struct bypasses its validating factory.
        ArgumentNullException.ThrowIfNull(name.Value, nameof(name));
        ArgumentNullException.ThrowIfNull(version.Value, nameof(version));
        ArgumentNullException.ThrowIfNull(digest.Value, nameof(digest));
        Name = name;
        Version = version;
        Digest = digest;
        Verdict = verdict;
    }
}

public sealed record DuplicateVersion(string Reason) : UploadResult;

public sealed record UploadRejected(string Reason) : UploadResult;

public closed record UploadScanFailure : UploadResult;

public sealed record UploadBlocked(SkillVerdict Verdict) : UploadScanFailure;

public sealed record UploadTooLarge : UploadScanFailure;

public sealed record ScanUnavailable : UploadScanFailure;
