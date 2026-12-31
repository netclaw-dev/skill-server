# Submit, review and publish a plugin

Use `skillserver plugin` to submit a local checkout or have Skill Server check a public GitHub repository. A local submission stages a revision for review. It never requests approval or publication. Keep using `publish` and `publish-all` for individual skills.

## Inspect and package offline

Point the CLI at the directory containing `plugin.json` or `.codex-plugin/plugin.json`. A root `plugin.json` takes precedence. Use an isolated, stable tree of regular files. The [reader](../src/Netclaw.AgentPlugins/README.md) skips the root `.git` entry, but other files count toward inspection limits even if excluded.

```sh
skillserver plugin inspect ./plugin --output json
skillserver plugin package ./plugin ./candidate.zip --output json
skillserver plugin inspect ./candidate.zip
skillserver plugin submit dotnet-skills ./candidate.zip --dry-run --output json
```

For a local build, replace `skillserver` with `dotnet src/Netclaw.SkillServer.Cli/bin/Release/net10.0/skillserver.dll` after `dotnet build src/Netclaw.SkillServer.Cli -c Release`.

- These commands need no URL or key. Use a new output path outside the source directory. Packaging refuses to overwrite a file.
- Review the manifest name, optional version, skills, references, exclusions, warnings and errors. A skill needs no version. Any invalid skill or zero usable skills blocks packaging and submission. Review warnings stay visible.
- Packaging copies the selected manifest, valid `SKILL.md` files and supported Markdown companions byte for byte. A companion may sit beside a skill or in a subdirectory such as `references/`. Excluded files stay local. An existing ZIP with excluded files fails inspection.
- Skills under `.git`, `.github`, `.env` or `.env.*` directories block packaging, including when a Codex manifest selects an extra skill root.
- The CLI uses [Netclaw.AgentPlugins](../src/Netclaw.AgentPlugins/README.md#create-a-reproducible-zip) to produce the same bytes as an equivalent in-memory snapshot. It stores uncompressed files in ordinal path order with UTF-8 names, a fixed 1980 timestamp and mode 0644. The complete ZIP must fit in 16 MiB. Packaging checks the source against the inspection and verifies the final ZIP inventory and hashes. Keep secrets out of the manifest and Markdown. Review the entire ZIP before sending it.

## Submit manually

An operator must configure server authentication and bind a registry ID to the expected manifest name. Use the assigned ID, for example `dotnet-skills`. It can contain up to 64 lowercase ASCII letters or digits with internal dots or hyphens. Repeated dots or repeated hyphens are invalid. The CLI accepts an optional informational Git commit of 7 to 64 hex characters.

Check the trusted destination first. The CLI reads `SKILLSERVER_URL` and `SKILLSERVER_API_KEY` from the operator environment, falling back to existing CLI settings for each value. Use HTTPS or HTTP on loopback. Plugin commands reject `--server-url` and `--api-key` overrides. Submission does not follow redirects or write settings. Keep credentials out of command lines, URLs and source files.

With those variables supplied by your trusted operator environment, submit the reviewed ZIP and retry the same bytes if needed.

```sh
skillserver plugin submit dotnet-skills ./candidate.zip --commit 0123456789abcdef0123456789abcdef01234567 --output json
skillserver plugin submit dotnet-skills ./candidate.zip --output json
```

You can also use `skillserver plugin submit dotnet-skills ./plugin` to package in memory and submit immediately. Each live command sends one Bearer-authenticated POST to `/api/v1/plugins/{pluginId}/revisions` with a raw `application/zip` body and optional `X-Plugin-Commit` header.

HTTP 201 creates a candidate. HTTP 200 returns an existing revision. The CLI verifies the returned ID and checks both `revision` and `digest` against `sha256:` plus the lowercase SHA-256 of the exact ZIP. Read `status` (`pending`, `rejected` or `approved`) and `requiresReview` from the receipt. Even an approved revision does not establish download availability.

Errors exit nonzero. With `--output json`, read `errors` in the single stdout document. HTTP 404 can mean an unknown ID or a server without the plugin route. Check server support and registration. The CLI never falls back to publishing skills. Check authentication and permissions for 401 or 403, the candidate and binding for 400 or 409, and size or media type for 413 or 415.

## Check a public GitHub source

Every server command here, including reads, needs a registered operator key even when legacy writes are open. Use the trusted configuration above. The CLI sends the key only in the Bearer header and refuses redirects. Keep private repositories on the local submission path.

```sh
skillserver plugin subscribe dotnet-skills team/tools --branch main --path plugins/dotnet
skillserver plugin sync dotnet-skills
skillserver plugin status --output json
```

Replace `team/tools` with a public GitHub owner and repository. Supply **one** of `--branch`, `--tag` or `--commit` (40 hex digits). Omit `--path` for a plugin at the repository root. Skill Server fetches the snapshot. Check `status` for all subscriptions, including the last resolved commit, pending and active revisions, errors and next check.

Repeat `subscribe` with the complete desired settings to change policy. Checking and publication are independent.

| Additional subscribe options | Checks | Publication of eligible revisions |
| --- | --- | --- |
| None | On demand | Manual |
| `--interval-minutes 60` | Hourly and on demand | Manual |
| `--auto-publish` | On demand | Automatic |
| `--interval-minutes 60 --auto-publish` | Hourly and on demand | Automatic |

Reserve automatic publication for trusted sources. Review warnings and conflicts still need attention. `skillserver plugin disable dotnet-skills` stops checks and leaves the active release available.

## Review one exact revision

Run `skillserver plugin list dotnet-skills`. Compare the current release and candidates, including version and origin. An upload's commit is a claim. A server check records a resolved commit. Copy the full candidate digest from `items` into `revision` below.

```sh
revision=sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef
review=$(mktemp)
skillserver plugin preview dotnet-skills "$revision" --output json > "$review"
cat "$review"
```

Keep this file private. It includes the review token and unpublished data. Check the plugin ID, revision, generation, changes, original and effective names, reference changes, scan verdicts, block reasons and warnings. If `canPublish` is false, resolve the problem and preview again. A successful preview alone never changes the feed.

Omit alias options to **keep** the current mapping. To replace it, repeat `--alias original=name` for each desired mapping. To remove all aliases, use `--clear-aliases`. For example, to resolve a name collision, preview the new mapping and review the new output before proceeding.

```sh
skillserver plugin preview dotnet-skills "$revision" --alias review=team-review --output json > "$review"
cat "$review"
```

After approval, publish the file you reviewed without editing it.

```sh
skillserver plugin publish dotnet-skills "$review"
skillserver plugin history dotnet-skills
```

The CLI adds `requestedAliases` to the saved preview. Null keeps the server's mapping, an empty object clears it, and a nonempty object replaces it. Publish sends the exact revision, generation, review token and alias choice in one request. It never fetches a fresh preview or advances the generation on your behalf.

## Decline, roll back or withdraw

Use the current `generation` from `plugin list` for each decision. These are separate alternatives. Replace the example generation with the one you checked.

| Intent | Command |
| --- | --- |
| Decline a candidate and keep the current feed | `skillserver plugin decline dotnet-skills "$revision" --generation 7` |
| Restore an earlier local release and pause automatic publication | `skillserver plugin rollback dotnet-skills --generation 7` |
| Lift the publication pause after review | `skillserver plugin resume dotnet-skills` |
| Remove the active plugin from the feed | `skillserver plugin withdraw dotnet-skills --generation 7` |

Checks can still stage candidates during a publication pause. Withdrawal cannot recall copies already downloaded.

Administrative commands print indented JSON as plain text by default. With `--output json`, stdout contains one JSON document. Failures return a nonzero exit code with `errors` and an HTTP `status` when available. On **409** check `list`, `history` and `status` for changes or conflicts. Resolve the conflict, run preview again and review the new result. After an interrupted write, check the server state before deciding whether to retry.

## Credential-free CI

Run the same local checks inside the authorized checkout. Keep the job's Git credential separate from the plugin tree. Restrict access to its logs and artifacts.

```sh
set -eu
skillserver plugin inspect ./plugin --output json
skillserver plugin package ./plugin ./candidate.zip --output json
skillserver plugin submit dotnet-skills ./candidate.zip --dry-run --output json
```

Leave live submission to an operator until the destination can enforce a separate revocable submission credential without approval, source policy or key-management rights. Never store a CI credential in CLI settings or give the job an administrator key. For internal releases, restrict the feed, artifact routes and raw blob access before publishing. Private source control alone does not restrict distribution.
