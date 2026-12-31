# Submit one plugin for review

Use `skillserver plugin` on an authorized local checkout. A submission stages a revision for an operator to review. It never requests approval or publication. Keep using `publish` and `publish-all` for individual skills.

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

## Credential-free CI

Run the same local checks inside the authorized checkout. Keep the job's Git credential separate from the plugin tree. Restrict access to its logs and artifacts.

```sh
set -eu
skillserver plugin inspect ./plugin --output json
skillserver plugin package ./plugin ./candidate.zip --output json
skillserver plugin submit dotnet-skills ./candidate.zip --dry-run --output json
```

Leave live submission to an operator until the destination can enforce a separate revocable submission credential without approval, source policy or key-management rights. Never store a CI credential in CLI settings or give the job an administrator key. For internal releases, restrict the feed, artifact routes and raw blob access before publishing. Private source control alone does not restrict distribution.
