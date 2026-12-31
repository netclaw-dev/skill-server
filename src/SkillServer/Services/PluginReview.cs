// -----------------------------------------------------------------------
// <copyright file="PluginReview.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Netclaw.AgentPlugins;

namespace SkillServer.Services;

internal sealed record PreviewRequest(string Revision, Dictionary<string, string>? Aliases = null);
internal sealed record PublicationRequest(string Revision, [property: JsonRequired] long Generation, string ReviewToken,
    Dictionary<string, string>? Aliases = null);
internal sealed record DeclineRequest(string Revision, [property: JsonRequired] long Generation);
internal sealed record GenerationRequest([property: JsonRequired] long Generation);
internal sealed record PublicationState(string PluginId, long Generation, string? ActiveRevision, bool Paused);
internal sealed record RevisionList(string PluginId, long Generation, string? ActiveRevision, bool Paused, RevisionSummary[] Items);
internal sealed record RevisionSummary(string Digest, string? Version, string Status, long? SubmitterKeyId,
    string? ReportedCommit, string? SourceId, string? ResolvedCommit, string CheckedAt);
internal sealed record PublicationEvent(long Generation, string Action, string Actor, string OccurredAt,
    string? PreviousRevision, string? ActiveRevision, string? Candidate, string Mode, string? Review);
internal sealed record MemberChange(string Name, string Change, string OriginalName, string Digest,
    string? Verdict, string? BlockReason);
internal sealed record ReferenceChange(string Path, string Change);
internal sealed record PluginPreview(string PluginId, string Revision, string? Version, long Generation,
    string? ActiveRevision, long CheckId, long? SubmitterKeyId, string? ReportedCommit, string? SourceId,
    string? ResolvedCommit, string Mode, MemberChange[] Changes, ReferenceChange[] References,
    string[] Warnings, string[] Blocks, string ReviewToken = "")
{
    public bool CanPublish => Blocks.Length == 0;

    // The token binds the operator's preview to the recomputed decision. It is never a credential.
    internal PluginPreview Bind() => this with
    {
        ReviewToken = Digest(JsonSerializer.SerializeToUtf8Bytes(this, PluginAdminContext.Default.PluginPreview))
    };

    internal static string Digest(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    internal static ReferenceChange[] CompareReferences(PluginInspection? previous, PluginInspection proposed)
    {
        static Dictionary<string, string> References(PluginInspection? inventory) =>
            inventory?.Files.Where(f => f.Kind == PluginFileKind.Reference)
                .ToDictionary(f => f.Path, f => f.Sha256, StringComparer.Ordinal) ?? [];
        var before = References(previous);
        var after = References(proposed);
        return before.Keys.Union(after.Keys).Order(StringComparer.Ordinal)
            .Where(path => before.GetValueOrDefault(path) != after.GetValueOrDefault(path))
            .Select(path => new ReferenceChange(path, !before.ContainsKey(path) ? "added" :
                !after.ContainsKey(path) ? "removed" : "changed")).ToArray();
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PreviewRequest))]
[JsonSerializable(typeof(PublicationRequest))]
[JsonSerializable(typeof(GenerationRequest))]
[JsonSerializable(typeof(DeclineRequest))]
[JsonSerializable(typeof(PluginPreview))]
[JsonSerializable(typeof(PublicationState))]
[JsonSerializable(typeof(RevisionList))]
[JsonSerializable(typeof(PublicationEvent[]))]
internal partial class PluginAdminContext : JsonSerializerContext;
