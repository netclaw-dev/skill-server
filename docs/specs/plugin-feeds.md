# Published plugin feeds

A plugin has one identity per registry (`pluginId`) and one current publication
state (`generation`). A generation changes on every activation, rollback or
withdrawal. A rollback can restore an older source digest. An alias change
can produce different member bytes from the same source. Use the generation
to detect both cases.

## Native inventory

Follow `versions.v1.plugins.href` from [the manifest](native-manifest.md).
`GET /plugins/v1/index.json` returns one complete snapshot. This example shows
an unversioned plugin and a withdrawn plugin. Digests are illustrative.

```json
{
  "kind": "plugin-index",
  "plugins": [
    {
      "pluginId": "demo.tools",
      "generation": 4,
      "revision": "sha256:1111111111111111111111111111111111111111111111111111111111111111",
      "version": null,
      "skills": [{
        "name": "internal-review",
        "originalName": "review",
        "description": "Review a change.",
        "url": "https://registry.example/plugins/v1/releases/7/internal-review/archive.zip",
        "digest": "sha256:2222222222222222222222222222222222222222222222222222222222222222",
        "type": "archive"
      }]
    },
    {"pluginId":"retired", "generation":2, "revision":null, "version":null, "skills":[]}
  ]
}
```

`revision` identifies the original source ZIP. `version` is an optional opaque
label. A skill retains its declared `originalName` for audit. Install by the
published `name`, which also appears in the root `SKILL.md`. Each URL returns
a single skill ZIP with its relative resources, even for a one-file skill.
Verify the exact ZIP against the member `digest`. The server retains these
release-specific URLs across updates, rollbacks and withdrawals. Only
published members can be downloaded. The feed never serves source ZIPs,
staging reports or pending revisions.

## RFC discovery

`GET /.well-known/agent-skills/index.json` reads standalone skills, resources
and plugin members in one SQLite snapshot. The same example appears as follows.

```json
{
  "$schema": "https://schemas.agentskills.io/discovery/0.2.0/schema.json",
  "skills": [{
    "name": "internal-review",
    "description": "Review a change.",
    "type": "archive",
    "url": "https://registry.example/plugins/v1/releases/7/internal-review/archive.zip",
    "digest": "sha256:2222222222222222222222222222222222222222222222222222222222222222",
    "pluginId": "demo.tools",
    "generation": 4,
    "pluginRevision": "sha256:1111111111111111111111111111111111111111111111111111111111111111"
  }],
  "pluginGroups": [
    {
      "pluginId": "demo.tools",
      "generation": 4,
      "revision": "sha256:1111111111111111111111111111111111111111111111111111111111111111",
      "names": ["internal-review"]
    },
    {"pluginId":"retired", "generation":2, "revision":null, "names":[]}
  ]
}
```

Standalone entries omit all three plugin fields. With no plugins the server
omits `pluginGroups`. Standard clients can ignore the extensions and install
each skill independently. That provides no group activation guarantee.

## Client reads

`SkillServerClient.GetNativePluginIndexAsync(ct)` follows the negotiated
link and returns null for a legacy manifest. An overload accepts the link
directly. `DownloadNativePluginSkillAsync(member, destination, ct)` verifies
the bytes and leaves extraction and installation to the caller.
`GetRfcIndexAsync(ct)` exposes `PluginGroups` and checks each advertised
member against its group.

1. Pick one inventory per sync. With the RFC feed alone, match each group's
   exact published names, ID, generation and revision to its members. With
   native discovery, use the plugin collection alongside standalone skills.
   When consuming both views, skip the matching RFC plugin entries. If their
   markers disagree, fetch a fresh snapshot before proceeding.
2. Stage each member once. Verify every digest before use. Re-read the same
   inventory before activation. If the generation, revision or member set
   changed, discard that attempt and retry from the new snapshot. Never
   activate an older generation over a newer local one.
3. Replace the managed group together. Remove obsolete names only from that
   group's prior installation. A withdrawal requires an explicit null
   revision and an empty inventory at the new generation. Keep the generation
   after withdrawal so a stale response cannot undo it.
4. Keep the current installation on a missing group, missing plugin link,
   legacy feed without groups, incomplete page, duplicate name, failed
   download or digest mismatch. Absence alone never authorizes a prune.

Configure `SkillServer:BaseUrl` to match the client-facing registry origin.
The SDK accepts same-origin HTTP(S) links and requires HTTP 200. Its own
handlers disable redirects. When injecting an `HttpClient`, set
`AllowAutoRedirect = false` on its handler before use. The SDK also rejects
a changed final request URI. Feed documents are limited to 16 MiB each and
verified downloads to 64 MiB each, including bodies without a declared length.
