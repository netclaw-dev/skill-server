# Netclaw.SkillDistribution

Build the bytes a skill registry distributes, from a .NET 10 or later application. The library needs no database, web host, network or running Skill Server. Skill Server uses this same code for its standalone skill archives.

## Build a per-skill archive

```csharp
using Netclaw.SkillDistribution;

byte[] zip = SkillArchive.BuildZip(skillMarkdownBytes,
[
    new SkillArchiveFile("guide.md", guideBytes, UnixMode: null),
    new SkillArchiveFile("scripts/run.sh", scriptBytes, UnixMode: 0x1ED)
]);
```

The ZIP stores `SKILL.md` first, then companions in ordinal path order. Entries are uncompressed with a fixed 1980 timestamp and regular-file Unix attributes. Permission bits default to 0644 and are masked to the low nine bits. The same inputs always produce the same bytes.

Companion paths are validated at the boundary. A path must be relative and slash-separated, with no empty, `.` or `..` segments, backslashes, colons or control characters. `SKILL.md` is reserved, and duplicates are rejected without regard to case. A bare file beside `SKILL.md`, such as `guide.md`, is allowed.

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
