# SkillServer Tooling

## Development Tools

| Tool | Installation | Purpose |
|------|--------------|---------|
| .NET 11 SDK matching [global.json](../global.json) | [dotnet.microsoft.com](https://dotnet.microsoft.com) | Build, test, publish |
| Incrementalist | `dotnet tool restore` | Release notes from commits |

## Build Commands

```bash
# Restore tools (required first time)
dotnet tool restore

# Build
dotnet build -c Release

# Test
dotnet test -c Release

# Pack the client, plugin reader, skill distribution library and CLI
dotnet pack -c Release -o ./bin/nuget

# Build container locally
dotnet publish src/SkillServer/SkillServer.csproj -c Release /t:PublishContainer

# Run locally
dotnet run --project src/SkillServer

# Run with Aspire (local dev)
dotnet run --project src/SkillServer.AppHost
```

## Native AOT on Linux x64

Native publishing is opt-in. Install Clang and the zlib development headers, then run from the repository root.

```bash
dotnet publish src/SkillServer/SkillServer.csproj -c Release -r linux-x64 -p:PublishAot=true -o ./bin/native
cd ./bin/native
SkillServer__DataPath="$(mktemp -d)" ./SkillServer --urls http://127.0.0.1:5080
```

Keep the publish directory together. The server needs the SQLite native library, migrations and web assets. Check `curl -fsS http://127.0.0.1:5080/health` in another terminal. For upload and restart checks, set `SKILLSERVER__APIKEY` to a temporary value before startup and reuse the same data directory on the second run. The tag workflow builds Native AOT containers on Linux runners matching each architecture. To reproduce it with a running Docker daemon, run `bash scripts/build-native-container.sh x64` or `bash scripts/build-native-container.sh arm64` from the repository root on the matching Linux machine. The script runs the image locally and checks startup, SQLite and the native process. Direct SDK container publishing without these options remains managed.

## Scripts

| Script | Purpose |
|--------|---------|
| `build.ps1` | Generate release notes via Incrementalist |
| `scripts/Add-FileHeaders.ps1` | Add Petabridge copyright headers |
| `scripts/Add-FileHeaders.ps1 -Verify` | CI: Check all files have headers |
| `scripts/Add-FileHeaders.ps1 -WhatIf` | Preview which files need headers |
| `scripts/bumpVersion.ps1` | Bump version in Directory.Build.props |
| `scripts/getReleaseNotes.ps1` | Extract latest release notes |

## CI/CD (GitHub Actions)

### PR Validation (`pr_validation.yml`)
Triggers: Push to dev/main, PRs

| Job | Runs On | Purpose |
|-----|---------|---------|
| Test | ubuntu + windows | Build and test |
| NuGet Pack | ubuntu | Pack the client, plugin reader and CLI, upload artifacts |
| Docker Build | Ubuntu x64 and ARM64 | Require both Native AOT image checks |

### Release (`release.yml`)

Each tag builds the NuGet packages (`SkillGuard`, `Netclaw.AgentPlugins`, `Netclaw.SkillClient` and `Netclaw.SkillServer.Cli`), standalone CLI binaries and Linux x64 and ARM64 container images. After the builds pass, the workflow publishes the packages and symbols, assembles the image manifest and creates a GitHub release. Prerelease tags leave `latest` unchanged.

GitHub releases are immutable. Ubuntu cross-publishes the self-contained
`osx-arm64` CLI so the Mac archive and its checksum ship at the usual installer
URL even when Mac runners are busy. PR validation and release builds check the
Mach-O architecture. Release checks all four download checksums before publishing.

### Apple Silicon verification (`macos-smoke.yml`)

After a successful Release run, this independent, read-only workflow downloads
the published Mac archive, verifies its checksum and runs `--version` and
`--help` on Apple Silicon. A queued or failed check leaves publication complete.
Retry this check alone from Actions, or run it against a published tag with
`gh workflow run macos-smoke.yml -f tag=0.5.0-beta.1`. A confirmed runtime
failure requires a new patch or prerelease because existing assets are locked.

## Container Registry

- **Registry:** `ghcr.io`
- **Image:** `ghcr.io/{owner}/skillserver`
- **Tags:** `latest`, `{version}`, `{version}-x64`, `{version}-arm64`

## Local Development

### Docker Compose
```bash
# Run pre-built image
docker compose -f docker/docker-compose.yml up -d

# Access at http://localhost:8080
```

### Environment Variables
| Variable | Default | Purpose |
|----------|---------|---------|
| `SKILLSERVER__DATAPATH` | `./data` | SQLite + blob storage path |
| `SKILLSERVER__BASEURL` | `http://localhost:8080` | Base URL for absolute links |
| `SKILLSERVER__APIKEY` | *(none)* | Initial API key (seeded on first run if no keys exist) |

## IDE Configuration

- **ReSharper/Rider:** `SkillServer.slnx.DotSettings` - File header template
- File headers auto-inserted on new file creation in JetBrains IDEs
