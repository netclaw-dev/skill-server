// -----------------------------------------------------------------------
// <copyright file="PluginFeedModels.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
namespace Netclaw.SkillClient;

public sealed record RfcPluginGroup
{
    public required string PluginId { get; init; }
    public required long Generation { get; init; }
    public required string? Revision { get; init; }
    public required IReadOnlyList<string> Names { get; init; }
}

public sealed record NativePluginIndex
{
    public required string Kind { get; init; }
    public required IReadOnlyList<NativePlugin> Plugins { get; init; }
}

public sealed record NativePlugin
{
    public required string PluginId { get; init; }
    public required long Generation { get; init; }
    public required string? Revision { get; init; }
    public required string? Version { get; init; }
    public required IReadOnlyList<NativePluginSkill> Skills { get; init; }
}

public sealed record NativePluginSkill
{
    public required string Name { get; init; }
    public required string OriginalName { get; init; }
    public required string Description { get; init; }
    public required string Url { get; init; }
    public required string Digest { get; init; }
    public required string Type { get; init; }
}
