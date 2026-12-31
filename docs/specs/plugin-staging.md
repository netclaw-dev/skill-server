# Private plugin staging

An operator can submit a complete plugin for later review. This endpoint only stages bytes. It cannot approve, reject, reopen, publish or download a candidate. Existing skill and sub-agent APIs keep their current behavior.

## Operator setup

1. Start with a trusted registry key store. On a new installation, supply `SKILLSERVER__APIKEY` through the deployment's secret configuration before first startup. The server seeds it only if there are no keys. A server that starts without keys denies staging even when legacy writes are open. Verify the existing key store before enabling staging on a previously open installation.
2. Bind each registry ID to the exact expected manifest name using `SkillServer:PluginBindings:<pluginId>`. For example, merge this section into the server settings and restart.

```json
{
  "SkillServer": {
    "PluginBindings": {
      "dotnet-skills": "dotnet-skills"
    }
  }
}
```

The equivalent environment variable is `SkillServer__PluginBindings__dotnet-skills`. Use a deployment mechanism that supports hyphens in variable names. Omit the mapping to disable that ID. IDs contain 1–64 lowercase ASCII letters or digits with internal dots or hyphens. Repeated dots or repeated hyphens are invalid. Invalid settings stop startup.

The source identity for manual staging is the registry ID and its bound manifest name. The first successful submission pins that pair in storage. Changing the configured name cannot transfer history or approval. Restore the binding or explicitly configure a fresh ID for a different source. The server cannot verify repository origin from a ZIP.

All valid registry keys currently carry operator authority. Use an individually assigned key over HTTPS for manual submissions. Do not put general registry credentials in an unattended CI job. See the [registry trust model](security.md).

## Submit

Send `POST /api/v1/plugins/{pluginId}/revisions` with `Authorization: Bearer <operator-key>`, `Content-Type: application/zip` and the ZIP as the entire request body. Optional `X-Plugin-Commit` accepts one hexadecimal Git ID (7–64 characters). It is an informational claim. The server records the authenticated key ID independently.

Use a reproducible ZIP up to 16 MiB, rooted at the plugin directory. The server runs [Netclaw.AgentPlugins](../../src/Netclaw.AgentPlugins/README.md) on every submission. Include the selected manifest and only valid skills and supported Markdown companions. An invalid skill, an excluded file or zero usable skills rejects the whole upload. Review diagnostics remain with the candidate. No per-skill versions are added.

A new revision returns HTTP 201. An exact replay returns HTTP 200. For example, a clean draft has this shape.

```json
{
  "pluginId": "dotnet-skills",
  "revision": "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
  "digest": "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
  "status": "pending",
  "requiresReview": false
}
```

- The server hashes the exact ZIP bytes. Even ZIP metadata or a changed reference can produce another revision. Retry a lost response with the same bytes. Each successful upload records the key ID, time and optional reported commit.
- `pending` always awaits a human decision. `requiresReview` flags reader warnings or another pending digest with the same label at the time of the request. Replaying either draft recomputes that flag.
- Versions are optional opaque labels. Unversioned revisions are independent. A rejected draft releases its label. In this staging schema, an `approved` revision reserves its non-null label exclusively. Approval does not publish anything.
- Replays preserve `rejected` and `approved` decisions with `requiresReview: false`. A changed policy or report prevents reusing approval. There is no decision writer in this API.

Errors use `{ "error": "...", "message": "..." }`.

| HTTP | Meaning |
| --- | --- |
| 400 | Invalid ID, commit, ZIP, manifest or inventory |
| 401 | Missing bearer credentials or unsupported scheme |
| 403 | Invalid or expired key, or authentication absent at startup |
| 404 | No binding for that ID |
| 409 | Identity mismatch, claimed label or stale approval |
| 413 | ZIP exceeds 16 MiB, including streamed bodies |
| 415 | Expected application/zip |

## Where a revision came from

HTTP submissions always record the authenticated operator. A reported commit remains a claim even if it matches a full commit ID. The same staging operation also accepts an internal server check with a stable source ID and a full resolved Git commit. The first such check pins the source ID for that plugin. Changing to a different source requires a fresh registration.

The two paths inspect the same ZIP and share a revision when the plugin ID and bytes match. Each check keeps its own provenance. Only the upload path is exposed here. Fetching a repository and scheduling checks are separate work in [#171](https://github.com/netclaw-dev/skill-server/issues/171) and [#172](https://github.com/netclaw-dev/skill-server/issues/172).

Different plugins can stage the same declared skill name. Public names are checked at publication, outside this private store. No aliases are applied to the submitted archive.

## Persistence

Migration `007_plugin_staging.sql` adds private revision and check tables to `skills.db`. One SQLite transaction stores the original ZIP, digest, label, policy version, full inspection report and first check. The report includes format, manifest metadata, skill inventory, file digests and diagnostics. A failed write leaves no partial revision. Protect the database and backups as unpublished content and plan disk space for each distinct ZIP. No automatic retention policy applies.

Staging creates no public blob, skill, sub-agent, resource, search record or feed entry. A file already public stays public independently. Sharing that file cannot disclose the private archive or its inventory.
