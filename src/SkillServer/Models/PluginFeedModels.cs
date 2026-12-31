// -----------------------------------------------------------------------
// <copyright file="PluginFeedModels.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json.Serialization;

namespace SkillServer.Models;

public sealed record RfcPluginGroup(
    string PluginId, long Generation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Revision,
    IReadOnlyList<string> Names);

public sealed record NativePluginIndex(IReadOnlyList<NativePlugin> Plugins)
{
    public string Kind => "plugin-index";
}

public sealed record NativePlugin(
    string PluginId, long Generation,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Revision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Version,
    IReadOnlyList<NativePluginSkill> Skills);

public sealed record NativePluginSkill(
    string Name, string OriginalName, string Description, string Url, string Digest)
{
    public string Type => SkillTypes.Archive;
}
