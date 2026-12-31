# Public GitHub plugin subscriptions

Configure a registry ID and its expected manifest name under `SkillServer:PluginBindings`. Set up an operator key before startup. Every subscription request requires that registered Bearer credential, including reads on a server with open legacy writes. Send it only in the Authorization header over a trusted connection. GitHub requests are anonymous. Use [local submission](plugin-cli.md) for private or offline sources.

## Configure and check

For a binding named `team-tools`, send `PUT /api/v1/plugin-sources/team-tools` with JSON such as

```json
{
  "repository": "example/tools",
  "branch": "main",
  "path": "plugins/team",
  "intervalMinutes": 60,
  "autoPublish": false
}
```

- Choose exactly one of `branch`, `tag` or `commit` (40 hex digits). A tag stays pinned to its first resolved commit, even if the first download fails. A moved tag returns 409. Select another tag or an explicit commit.
- Omit `path` for the repository root. Use a case-sensitive relative directory without a trailing slash. The registry ID pins the repository, directory and manifest name. A different source needs a new ID.
- PUT replaces the settings and enables checks. Omit `intervalMinutes` for manual checks only. An interval of 1–525600 minutes schedules the first check one interval later. The worker checks due sources on startup and every 30 seconds. Each completed check sets the next attempt, honoring GitHub backoff across restarts.
- Publication defaults to manual. Set `autoPublish` to true only for a trusted source. Both triggers use the same policy. Only a newly staged pending candidate without review flags can enter automatic publication. The publisher applies its own publication checks. Files that the packager excludes from the plugin root require manual review. Prefer a dedicated plugin directory. Earlier manual drafts, rejected revisions and previously approved revisions stay out of the automatic queue. If an automatic check stops after staging, a retry needs the same source commit, policy epoch, publication generation and clean review.

| Request under `/api/v1/plugin-sources` | Result |
| --- | --- |
| GET | Array of subscription statuses |
| PUT `/{pluginId}` | Updated status |
| POST `/{pluginId}/sync` | Check immediately and return status |
| POST `/{pluginId}/disable` | Stop checks and retain the release |
| POST `/{pluginId}/resume` | Clear a rollback pause and advance the generation and policy epoch together |

POST requests need no body. After rollback, checks can still stage changes. Resume leaves disabled checks and the publication setting unchanged. It never publishes an existing draft.

Status includes settings, `sourceId`, `enabled`, `epoch`, `generation`, `paused`, `activeReleaseId`, `activeRevision`, `lastCheck`, `lastResult`, `lastSuccessfulCommit`, `lastDigest`, `pendingDigest`, `lastError`, `nextCheck` and `retryAfter`. The pending digest reflects the current decision on the last successful snapshot. A failed check preserves the previous good commit and digest. Refresh status after a 409 conflict or a lost response. Wait until `retryAfter` following a 429.

## Acquisition and verification

The server uses HTTPS to `api.github.com` and `codeload.github.com` with no redirects and a 60-second acquisition timeout. It rejects links, special files, unsafe paths and unexpected archive roots. Limits apply across the repository, including files outside the selected directory. Allow up to 16 MiB downloaded ZIP, 4096 entries, 4 MiB per file and 32 MiB expanded. The shared packager builds a deterministic plugin ZIP of at most 16 MiB. Staging records the server source ID and full commit separately from the deliverable. Rechecking an unchanged commit skips packaging.

For the Linux x64 Native AOT smoke check, the local server ran with an empty `PATH` and a temporary SQLite database. [dotnet-skills at 5c554e8](https://github.com/Aaronontheweb/dotnet-skills/tree/5c554e80c87a002f7d28c0caaa404e018504847b) staged 36 skills, 26 references and one manifest as `sha256:045cc197be07477dde814b5f48c0126d17168bece4bb9f0d07d7ba956be89b34`. [Commit 9662aa6](https://github.com/Aaronontheweb/dotnet-skills/tree/9662aa69b4b758f3092cc3998019f21d67c05306) contained a `CLAUDE.md` symlink and failed the whole check. No plugin code ran.

## Operation

Use one server process per database. The server applies migrations 008 and 009 at startup.
Automatic publication checks the source, policy epoch, pause state, pending digest and
active generation again in the same transaction that makes the release visible.
A policy edit cannot grant approval to previously staged work.
