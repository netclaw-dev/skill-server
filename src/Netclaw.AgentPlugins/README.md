# Netclaw.AgentPlugins

Inspect the skills in a plugin from a .NET 10 or later application. The library reads a local directory or an in-memory ZIP. It has no dependency on a running SkillServer, Git, a database or the network.

```csharp
using Netclaw.AgentPlugins;

var preview = PluginReader.InspectDirectory("./plugin");
foreach (var skill in preview.Skills)
    Console.WriteLine($"{skill.Name} ({skill.Path})");

// A receiving service inspects the actual upload independently.
var received = PluginReader.InspectZip(uploadBytes);
if (received.RequiresReview)
{
    foreach (var issue in received.Diagnostics)
        Console.WriteLine($"{issue.Kind} {issue.Category} {issue.Path} {issue.Message}");
}
```

## Inputs

- Give the directory reader a stable, isolated local tree of regular files. It skips the root `.git` entry. A repository may contain unrelated files or links. Stage only the intended plugin files without following links.
- Bound incoming requests to `PluginReader.MaxArchiveBytes` **before** buffering. Pass the original ZIP bytes directly. The reader checks ZIP32 stored and deflated entries without extracting them. Put the manifest at the archive root, with no enclosing directory.
- A root `plugin.json` selects the portable Agent Plugins format. The reader recognizes the 1.0.0 and 1.1.0 schema identifiers locally. Only when that file is absent does the reader use `.codex-plugin/plugin.json`. Codex can add a skill directory alongside `skills/`. An invalid selected manifest stops inspection.

The limits are 16 MiB per ZIP, 32 MiB expanded, 4 MiB per file, 256 KiB for the manifest, 4,096 entries and 256 skills. Paths allow up to 32 components and 512 characters. YAML front matter allows up to 16,384 characters with nesting bounded at depth 12.

## Reading a report

`Files` lists original paths, sizes, SHA-256 digests and classifications. Use only `Skill` and `Reference` entries for skills and companion Markdown. Manifest and excluded files remain visible for review. The optional plugin version comes from the manifest. The registry assigns its own identity and revision.

Malformed skill metadata withholds that skill and its companions while retaining valid siblings. Portable names must match the containing directory. Codex preserves an unambiguous declared name and flags a mismatch.

Group diagnostics by `Category`. Use `Kind` to distinguish a review finding from an invalid skill. Both kinds set `RequiresReview`.

| Category | Example |
| --- | --- |
| Permission | `allowed-tools` requests pre-approved tools. |
| Behavior | Hooks, model selection or subagent routing need review. |
| Compatibility | A directory mismatch, the unrecognized `invocable` field or a malformed `user-invocable` value. |
| General | Excluded files or unsupported manifest components. |

An explicit, unquoted `user-invocable: false` is visibility metadata. Count these with `received.Skills.Count(s => s.UserInvocable == false)`. Valid booleans alone produce no warning. An absent or malformed value gives `null`, with a diagnostic for malformed values. Other settings in the same skill still produce their own findings.

Unsafe paths, links, inconsistent ZIP records, duplicate skill identities and invalid manifests throw `InvalidDataException`. Reject that candidate as a whole. Never publish from a failed inspection.

The reader never runs plugin code or enables tools. Treat all content, including metadata and Markdown, as untrusted. A clean inventory cannot certify safe behavior. The host authorizes the submitter, verifies the exact content being released and decides whether to publish.

## Checking portability

For a strict front matter check on a trusted checkout, run [the Agent Skills reference validator](https://agentskills.io/specification#validation) on each skill directory, for example `skills-ref validate ./skills/example`. It can reject client extensions such as `user-invocable` that this reader preserves. The library has no dependency on that tool. The validator does not check the plugin manifest, ZIP, or the permissions a downstream client grants.
