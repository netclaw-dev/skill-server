# Netclaw.SkillDistribution

Build the archives and Cloudflare Agent Skills v0.2 index a skill registry distributes, from a .NET 10 or later application. The library needs no database, web host, network or running Skill Server. Skill Server uses this same code for its standalone skill archives.

## Build a per-skill archive

```csharp
using Netclaw.SkillDistribution;

byte[] zip = SkillArchive.BuildZip(skillMarkdownBytes,
[
    new SkillArchiveFile("guide.md", guideBytes, UnixMode: null),
    new SkillArchiveFile("scripts/run.sh", scriptBytes, UnixMode: 0x1ED)
]);
```

The ZIP stores `SKILL.md` first, then companions in ordinal path order. Entries are uncompressed with a fixed 1980 timestamp and regular-file Unix attributes. Permission bits default to 0644 and are masked to the low nine bits. The same inputs produce the same bytes on the same platform. .NET records the host platform in each ZIP header, so Windows and Unix bytes, and therefore digests, differ. Compare digests only between builds that ran on the same platform, or extract and compare entries.

`BuildZip` writes the paths it is given and does not validate them. That keeps archives Skill Server already persisted reproducible, including paths that differ only by case. The caller owns path policy. `PluginSkillSource.Project` builds new archives, and it rejects any path or collision the plugin reader would reject: case-insensitive duplicates, a name used as both file and directory, Windows device names such as `CON.md`, and unsafe characters. A bare file beside `SKILL.md`, such as `guide.md`, is allowed.

## Project a skill out of a plugin ZIP

```csharp
var inspection = PluginReader.InspectZip(pluginZip);
using var source = PluginSkillSource.Open(pluginZip, inspection);
foreach (var skill in inspection.Skills)
{
    ProjectedSkill projected = source.Project(skill, skill.Name);
    // projected.Archive, projected.ArchiveDigest (lowercase SHA-256 hex), projected.Markdown
}
```

`Project` reads each file from the original ZIP and checks it against the inspection. Passing a different published name rewrites only the front matter `name` value and leaves the rest of the original bytes, including nested metadata, untouched. Scanning, approval and naming policy stay with the host.

## Write the discovery index

```csharp
var index = CloudflareIndex.Write(
[
    new IndexedSkill("alpha", CloudflareSkillTypes.Archive, "First skill", "1.0.0",
        ServedFile.FromBytes("https://skills.example/alpha/archive.zip", projected.Archive))
]);
// index is the compact UTF-8 JSON for /.well-known/agent-skills/index.json
```

`ServedFile.FromBytes` digests the exact bytes a client downloads. `ServedFile.Create` accepts a digest the host already verified, such as a content-addressed blob, and rejects anything but `sha256:` plus 64 hex characters. The host chooses every URL and must supply a nonempty one. The library writes it as given, so URLs built from resource paths that contain spaces stay valid. The library never reads storage or the network.

Entries sort by ordinal name. Resources and plugin skill names keep the order you supply. `pluginGroups` is omitted without plugins, and a plugin revision of `null` is still written. Resource paths and Unix modes are written exactly as the host stores them, so an index keeps describing artifacts persisted under earlier rules. Only an empty path is rejected, and the host owns path policy. Identical input always yields identical bytes.
