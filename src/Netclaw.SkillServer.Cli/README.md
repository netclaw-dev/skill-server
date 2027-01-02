# skillserver CLI

Command-line tool for publishing and managing skills on a [SkillServer](https://github.com/netclaw-dev/skill-server) instance.

## Installation

### .NET Global Tool

```bash
dotnet tool install --global Netclaw.SkillServer.Cli
```

### Standalone Binary (Linux/macOS)

```bash
curl -fsSL https://raw.githubusercontent.com/netclaw-dev/skill-server/dev/scripts/install-skillserver.sh | bash
```

### Standalone Binary (Windows)

```powershell
iwr -useb https://raw.githubusercontent.com/netclaw-dev/skill-server/dev/scripts/install-skillserver.ps1 | iex
```

Standalone binaries are self-contained and trimmed -- no .NET runtime required.

## Configuration

Configure your server URL and API key:

```bash
skillserver config init
```

Alternatively, supply `SKILLSERVER_URL` and `SKILLSERVER_API_KEY` through a trusted environment. Environment values override `~/.skillserver/config.json`. Commands outside the plugin group also accept command-line overrides with the highest priority. Keep credentials out of command lines.

## Commands

### Install skills into a project

Run the command from the project directory. In a Git checkout, the CLI uses the
nearest repository root.

```bash
skillserver install https://example.com/.well-known/agent-skills/index.json
skillserver install https://example.com/packs/team/ --agent claude-code
```

Pass an exact Cloudflare v0.2 index URL or a base URL with a trailing slash.
For a base URL, the CLI appends `.well-known/agent-skills/index.json` once.
Use HTTPS for the public feed and its artifacts on the same origin. For local
development, the CLI also accepts loopback HTTP. The command reads no publisher
credentials and follows no redirects.

The default targets Codex at `.agents/skills` and Claude Code at `.claude/skills`.
Repeat `--agent` to choose targets explicitly. The CLI validates the digest and
the identity of each skill. It copies Markdown and regular companion files from
ZIP or tar.gz archives. It refuses links, unsafe paths and agent extensions in
archives. The CLI does not execute skill content during installation.

One feed owns the install in each project. The CLI writes the exact index URL,
agents, artifact digests, optional versions and file hashes to
`.skillserver/feed.json`. For a shared install, check in that receipt and the
installed skill files together. Keep `.skillserver/feed.lock` and
`.skillserver/stage-*` out of version control. The lock file can stay on disk
after the command releases the lock. It holds no install state.

### Read a private feed

Private reads are opt-in. An operator supplies a matched pair through a trusted
environment, never a URL, config file or command line. Inject
`SKILLSERVER_FEED_TOKEN` from a trusted store such as a secret manager or CI
secret, not by typing it into the shell. The CLI reports a missing or invalid
token itself.

```bash
export SKILLSERVER_FEED_URL=https://example.com/packs/team/
# SKILLSERVER_FEED_TOKEN is supplied externally, never typed or echoed here.
skillserver install https://example.com/packs/team/
skillserver update --check
skillserver update
```

- `SKILLSERVER_FEED_URL` is the trusted feed base URL with a trailing slash, or
  its exact `.well-known/agent-skills/index.json` URL. A private feed requires
  HTTPS. Plain HTTP works only for a literal loopback IP address such as
  `127.0.0.1` or `[::1]`, for local tests. `localhost` and other host names are
  rejected. Loopback HTTP requests bypass any configured proxy. HTTPS requests
  use the normal proxy settings. Public feeds keep the existing `install` rules.
- A root feed (`https://example.com/`) means origin-wide scope: the token goes
  with every `GET` on that origin. Use it only when the whole origin is one
  feed. When paid packs share a host, give each pack a dedicated,
  nonoverlapping path prefix such as `/packs/team/`, and never nest one inside
  another.
- `SKILLSERVER_FEED_TOKEN` is sent as `Authorization: Bearer` on `GET` requests
  for that feed's index and artifacts only. It is separate from
  `SKILLSERVER_API_KEY`, which `install` and `update` never read. The token is
  not stored in the receipt or printed.
- The feed in `install`, or the source in the receipt for `update`, must equal
  the configured feed. A mismatch fails before any request, so the token never
  reaches another feed, including one on the same host. Unset both variables to
  read a public feed.
- Index and artifact links must stay inside the feed directory: the same scheme,
  host, port and path prefix as the feed URL, so the token never leaves it.
  The CLI rejects sibling paths, `.` and `..` segments, percent escapes, empty
  segments and redirects. Artifact file names that need percent escapes
  do not work in a private feed.
- Setting only one variable is an error. With neither set, `install` and
  `update` read feeds anonymously as before. An update of a private feed without
  the variables fails with the server's 401 or 403 response.
- A denied `update --check` or `update` leaves installed files and the receipt
  unchanged. `update --check` never writes files.

There is one feed per project, so one pair of variables covers a project.

For a different feed or agent selection, use a different project. If a target
directory already exists, the command reports a conflict and leaves it intact.

### Update an installed feed

```bash
skillserver update --check
skillserver update
skillserver update --include-new
```

The command reads the source and agent targets from the project receipt.
`--check` fetches the index and compares file hashes without downloading artifacts
or writing files. `update` verifies and stages changes before it replaces any
installed copies. A failed download or digest check leaves the previous files
and receipt in place.

The command reports new feed members. Pass `--include-new` to install them.
Entries that disappear from the feed stay on disk. An edited or missing managed
copy, or an existing directory for a new skill, stops the update with a
conflict. The CLI reports the affected skill and agent. An interrupted or
failed update never fetches from a different source.

Run updates when you choose. Use only feeds you trust to supply instructions
and companion files for your agents. The receipt tracks the artifact bytes and
local file content. File permissions follow the local defaults.

### Plugin inspection and packaging

```bash
skillserver plugin inspect ./plugin --output json
skillserver plugin package ./plugin ./candidate.zip
skillserver plugin inspect ./candidate.zip
```

These commands run offline. Choose a new ZIP path outside the plugin directory. The CLI uses the same deterministic writer as the `Netclaw.AgentPlugins` library. See the [plugin guide](https://github.com/netclaw-dev/skill-server/blob/dev/docs/plugin-cli.md) for exclusions, checks and submission for review.

### Plugin administration

Use a registered operator key for all server operations, including reads. Plugin commands reject URL and key overrides. Submit a ZIP or have Skill Server check a public GitHub source.

```bash
skillserver plugin submit dotnet-skills ./candidate.zip
skillserver plugin subscribe dotnet-skills team/tools --branch main --path plugins/dotnet
skillserver plugin sync dotnet-skills
skillserver plugin status
skillserver plugin list dotnet-skills
```

Save `plugin preview <plugin-id> <sha256:digest> --output json` to a private file. Review the changes and warnings before using `plugin publish <plugin-id> <reviewed-preview.json>`. See the [operator guide](https://github.com/netclaw-dev/skill-server/blob/dev/docs/plugin-cli.md#review-one-exact-revision) for aliases, conflicts and rollback. Run `skillserver plugin --help` for all commands.

### Submit a skill pack

A publisher submits an existing plugin ZIP (up to 1 MiB) to one numbered skill pack and later reads its state.

```bash
export SKILLSERVER_PUBLISHER_URL=https://example.com
# SKILLSERVER_PUBLISHER_TOKEN is supplied externally, never typed or echoed here.
skillserver publisher submit 7 12 ./candidate.zip
skillserver publisher status 7 12 3f2504e0-4f89-41d3-9a0c-0305e82c3301 --output json
```

- The origin is a bare HTTPS origin, or HTTP on a literal loopback IP for local tests. The token is sent only as a Bearer header and is separate from `SKILLSERVER_URL`, `SKILLSERVER_API_KEY` and the private feed variables. Command-line overrides are rejected, and redirects are refused.
- `submit` streams one `POST /api/publishers/{publisher-id}/skill-packs/{pack-number}/submissions` with `application/zip`. Publisher ID and pack number are positive whole numbers. The server reads the plugin version and checks the registered name and SHA-256. HTTP 201 means created. HTTP 200 means the same content was already submitted and returns the same submission ID.
- `status` reads `.../submissions/{submission-id}` and prints the server's state name. It must come from the same submission ID. The state is shown as reported and never interpreted.
- Neither command approves, emails or grants reads. The CLI never retries: run `submit` again with the same file if needed. HTTP 409 means the version has different content, 413 an oversized ZIP, 415 a wrong media type and 422 an invalid pack. Error output contains fixed text only, never a server response.

### Publishing

```bash
# Publish a single skill (reads name/version from SKILL.md frontmatter)
skillserver publish ./my-skill

# Supply a publication version even if SKILL.md has none. This overrides an embedded version.
skillserver publish ./my-skill --version 2.0.0-rc.1

# Re-publish (idempotent -- skips if version exists)
skillserver publish ./my-skill

# Force re-publish (delete + re-upload)
skillserver publish ./my-skill --force

# Batch publish all skills in a directory
skillserver publish-all ./skills

# Dry run
skillserver publish-all ./skills --dry-run

# Validate a sub-agent markdown file
skillserver lint subagent ./agents/support-agent.md

# Publish a sub-agent (version is a SkillServer packaging value)
skillserver publish-subagent ./agents/support-agent.md --version 1.0.0

# Re-publish a sub-agent if the version already exists
skillserver publish-subagent ./agents/support-agent.md --version 1.0.0 --force

# Dry run without uploading
skillserver publish-subagent ./agents/support-agent.md --version 1.0.0 --dry-run

# Download and verify a sub-agent to a caller-chosen path
skillserver download-subagent support-agent 1.0.0 ./staging/support-agent.md
```

### Listing and Search

```bash
# List all skills
skillserver list

# Search
skillserver list --search akka

# List versions of a skill
skillserver versions my-skill

# JSON output
skillserver list --output json

# List all sub-agents
skillserver list-subagents

# Sub-agents as JSON
skillserver list-subagents --output json
```

### Verification

```bash
# Verify local files match the published version
skillserver verify ./my-skill
skillserver verify ./my-skill --version 2.0.0-rc.1
```

### Sub-Agent Files

Sub-agent files are single markdown files with YAML frontmatter and a prompt body.

```markdown
---
name: support-agent
description: Diagnose support issues and identify missing evidence.
modelRole: Main
timeoutSeconds: 120
visibility: internal
emitStructuredFindings: true
---

You are a support diagnostician.
```

The CLI validates the same required fields and value ranges as the server. The publication version is supplied with `--version` because local NetClaw sub-agent files do not require version metadata.

### Sync Primitives

The CLI and client library keep artifact sync destination-agnostic. SkillServer publishes verified `agent-md` artifacts; adapters for NetClaw, OpenCode, or other clients choose their own managed destination and format conversion policy. `download-subagent` writes only to the path you provide, verifies the manifest digest before moving the staged file into place, and refuses to overwrite existing files unless `--force` is set. Generic sync tooling should download and verify artifacts first, then hand the staged bytes to a target-specific adapter rather than hard-coding local application paths into the protocol.

### Deleting

```bash
# Delete a version (with confirmation prompt)
skillserver delete my-skill 1.0.0

# Skip confirmation
skillserver delete my-skill 1.0.0 --yes

# Delete a sub-agent version (with confirmation prompt)
skillserver delete-subagent support-agent 1.0.0

# Skip confirmation
skillserver delete-subagent support-agent 1.0.0 --yes
```

### API Key Management

```bash
skillserver api-key create --label "CI Pipeline"
skillserver api-key list
skillserver api-key delete 7
```

## Global Options

| Option | Description |
|--------|-------------|
| `--server-url <url>` | SkillServer URL (overrides config/env) |
| `--api-key <key>` | API key (overrides config/env) |
| `--output <text\|json>` | Output format (default: text) |
| `--verbose, -v` | Show HTTP request/response details |
| `--help, -h` | Show help |
| `--version` | Show version |

## Exit Codes

| Code | Meaning |
|------|---------|
| 0 | Success |
| 1 | Error |
| 2 | Partial failure (batch operations) |

## License

Apache-2.0 - Copyright 2025 [Petabridge, LLC](https://petabridge.com)
