#### 0.5.1 December 31st 2026 ####

**Use SkillGuard.NET in your own application**
- Run `dotnet add package SkillGuard` in a .NET 10 or later project to screen skills and their companion files locally. The package includes the SkillGuard Fast model, tokenizer, manifest and license notices. No Python installation, model download or running server is required.
- See the [SkillGuard.NET guide](https://github.com/netclaw-dev/skill-server/blob/0.5.1/src/SkillGuard.NET/README.md) for a C# example, benchmark results and limitations. Skill Server's scanning policy is unchanged and remains off by default.

#### 0.5.0 December 31st 2026 ####

**Publish and recover whole plugins**
- Inspect, package and submit a local Agent Plugin or Codex plugin with the CLI. Review the exact revision, permission warnings, names and changed references before publication. Roll back to a previously approved revision even when the source is offline.
- Subscribe to public GitHub repositories and check for changes on demand or on a schedule. Automatic publication is a separate opt-in and pauses after rollback. For private repositories, submit a local checkout with the CLI.
- Resolve name collisions with explicit aliases. Existing clients continue to download individual skills through the discovery feed. Clients that support plugin groups can activate a complete revision together.

**Scan uploads locally**
- SkillGuard is bundled and off by default. Normal mode blocks malicious results and warns on suspicious ones. Strict mode blocks both. Both modes refuse publication when scanning fails.

**Build and upgrade**
- Use the new Netclaw.AgentPlugins library to inspect and package a directory or ZIP without executing plugin code. The reader, client and CLI target .NET 10. The server ships as a .NET 11 Native AOT container for Linux x64 and ARM64.
- The CLI now honors an explicit version for a skill without an embedded version. The gallery adds sub-agent version navigation.
- Back up the data directory before upgrading from 0.4.1. Start one server against the existing volume to apply the plugin tables. Configure an operator key and plugin bindings before using plugin management. Published downloads remain public.

#### 0.5.0-beta.2 December 31st 2026 ####

**Plugin publication and recovery**
- Inspect, package and submit a local plugin. Review its exact digest, aliases, permissions, references and scan results before publication. Restore a prior release without network access (#182, #183, #169).
- Discover approved plugin members in the native and RFC feeds. Use explicit aliases to resolve name conflicts. Each member has an immutable download URL and digest. Existing clients can still download individual skills (#170).
- Configure public GitHub sources and check them from the CLI or on a schedule. Publication defaults to manual review. Automatic publication requires explicit opt-in and pauses after rollback (#171, #172).

**Local scanning**
- Enable the bundled SkillGuard model for skill and sub-agent uploads and plugin publication. Off remains the default. Normal blocks malicious content and warns on suspicious results. Strict blocks both. Enabled modes refuse an unavailable scan (#190).

#### 0.5.0-beta.1 December 30th 2026 ####

**Plugin inspection**
- Introduce `Netclaw.AgentPlugins` for .NET 10 and later. Inspect portable Agent Plugins and Codex plugins from a local folder or ZIP. Review skills, Markdown references, file digests and diagnostics without executing plugin code (#176).
- Reject duplicate skill identities and unquoted YAML null descriptions. Preserve quoted literals and count only the YAML content toward the front matter limit.

**Server and CLI**
- Move Skill Server and its Aspire AppHost to .NET 11. Keep the client, CLI and plugin reader on .NET 10 (#177).
- Support Native AOT publishing, preserve API key cancellation and include multipart uploads in the OpenAPI document (#178).
- Honor explicit CLI versions for skills without a version field and improve sub-agent version navigation in the gallery (#163, #151).

#### 0.4.1 July 22nd 2026 ####

**Bug Fixes**
- Fix CLI `versions` command crashing with a 404 when a skill has no published versions — now returns gracefully (#143)
- Fix Docker quick-start compose configuration so it runs as non-root against a writable `/data` volume (#141)

#### 0.4.0 July 14th 2026 ####

**What's New**

This release adds a fully interactive gallery UI, first-class sub-agent support, and native manifest endpoints for destination-agnostic skill sync.

**New Features**
- Add interactive gallery UI with client-side search, skill version history navigation, and a resource browser for viewing SKILL.md and resource files
- Add first-class sub-agent support — storage endpoints, CLI commands (`publish-subagent`, `list-subagents`, `delete-subagent`, `download-subagent`, `lint subagent`), and batch publishing
- Add native manifest endpoints (`/manifest.json` and linked documents) for RFC-compatible skill and sub-agent sync
- Add deterministic `archive.zip` downloads for resourceful skills
- Add API versioning and native manifest client support in `Netclaw.SkillClient`
- Add copy button to code blocks in the gallery

**Improvements**
- Improve skill search relevance with exact and prefix name matching prioritized over description-only matches
- Preserve executable permission bits (Unix mode) for skill resources in downloaded archives

**Security**
- Resolve CVE-2026-49451 / GHSA-v5pm-xwqc-g5wc by pinning `Microsoft.OpenApi` to 2.7.5 (#104)
- Resolve GHSA-hv8m-jj95-wg3x (MessagePack/StreamJsonRpc LZ4 decompression DoS) by upgrading MessagePack to 3.1.8



#### 0.3.1 May 15th 2026 ####

**New Features**
- Add `lint` command to CLI — validates local skills against the AgentSkills.io spec without requiring a server connection (#68)

**Bug Fixes**
- Fix unbound variable error in `install-skillserver.sh` — resolves installation failures on strict Bash environments (#60)

#### 0.3.0 May 5th 2026 ####

**New Features**
- Add `skillserver` CLI tool for publishing and managing skills from the command line (#56)
  - Commands: `publish`, `publish-all`, `delete`, `list`, `versions`, `verify`, `config`, `api-key`
  - Distributed as a .NET global tool (`dotnet tool install -g Netclaw.SkillServer.Cli`) and standalone trimmed binaries for linux-x64, linux-arm64, osx-arm64, and win-x64
  - Install scripts for Linux/macOS (`install-skillserver.sh`) and Windows (`install-skillserver.ps1`)
- Add `UploadSkillWithResourcesAsync` and `UploadSkillIfNotExistsAsync` to `Netclaw.SkillClient` for idempotent publishing with resource file support (#56)

**Improvements**
- Consolidate `publish_nuget.yml` and `publish_container.yml` into a unified `release.yml` workflow — NuGet packages, CLI binaries, and container images build in parallel with a single coordinated publish stage (#56)
- Add CLI publish dry-run, trim warning checks, and install script linting to PR validation (#56)

**Dependency Updates**
- Bump YamlDotNet from 17.0.1 to 17.1.0 (#55)

#### 0.2.1 April 29th 2026 ####

**New Features**
- Add resource file upload support to `POST /skills` — skills can now include arbitrary resource files (e.g. `references/guide.md`, `scripts/setup.sh`) per the AgentSkills.io spec (#52)

**Improvements**
- Resource upload endpoint now supports any subdirectory per the AgentSkills.io spec — previously restricted to `references/` only; all subdirectories are now accessible with path traversal protection (#53)
- Fix stream leak on validation failure in resource upload path (#53)

#### 0.2.0 April 27th 2026 ####

**Improvements**
- Add lightweight database migration system — schema changes are now applied automatically via numbered SQL migration files on server startup (#44)
- Enable FTS5 Porter stemmer for skill search — stemmed queries like "closing" now match skills containing "close deal", improving search relevance (#43)

#### 0.1.2 April 27th 2026 ####

**Improvements**
- Return 409 Conflict for duplicate skill version uploads instead of 400 Bad Request (#41)
  - Follows NuGet pattern — enables idempotent publish pipelines via `--skip-duplicate` semantics

#### 0.1.1 April 24th 2026 ####

**Bug Fixes**
- Fix /health endpoint NotSupportedException from source-generated JSON serializer (#39)

**CI/CD**
- Add --skip-duplicate to NuGet push commands to prevent duplicate package errors (#36)

**Dependency Updates**
- Bump YamlDotNet from 16.3.0 to 17.0.1 (#38)

#### 0.1.0 April 23rd 2026 ####

Initial release of SkillServer and Netclaw.SkillClient.

**SkillServer**
- Self-hosted skill registry for AI agent skills
- AgentSkills.io SKILL.md standard support
- Cloudflare Agent Skills Discovery RFC v0.2.0 compliance
- FTS5 full-text search across skill content
- Content-addressable blob storage (SHA-256)
- API key authentication for write operations with SHA-256 hashing
- SQLite-backed metadata with Dapper
- SDK container support with linux-x64 and linux-arm64 images
- Batch update checking endpoint

**Netclaw.SkillClient**
- Typed .NET client library for SkillServer
- AOT-compatible with source generators
- Full-text search, version resolution, and batch update checking
