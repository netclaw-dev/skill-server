// -----------------------------------------------------------------------
// <copyright file="SkillArchiveResource.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.SkillDistribution;
using SkillServer.Models;

namespace SkillServer.Services;

internal readonly record struct SkillArchiveResource(ResourcePath Path, byte[] Content, int? UnixMode)
{
    internal static byte[] BuildZip(byte[] skillMarkdown, IEnumerable<SkillArchiveResource> resources)
        => SkillArchive.BuildZip(skillMarkdown,
            resources.Select(r => new SkillArchiveFile(r.Path.Value, r.Content, r.UnixMode)).ToList());
}
