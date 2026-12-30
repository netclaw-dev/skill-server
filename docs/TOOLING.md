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

# Pack the client, plugin reader and CLI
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

Keep the publish directory together. The server needs the SQLite native library, migrations and web assets. Check `curl -fsS http://127.0.0.1:5080/health` in another terminal. For upload and restart checks, set `SKILLSERVER__APIKEY` to a temporary value before startup and reuse the same data directory on the second run. The normal container build remains managed.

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
| Docker Build | ubuntu | Validate container builds |

### Publish NuGet (`publish_nuget.yml`)
Triggers: Tags

Publishes `Netclaw.SkillClient` to NuGet.org.

### Publish Container (`publish_container.yml`)
Triggers: Tags

| Job | Purpose |
|-----|---------|
| build-x64 | Build linux-x64 image |
| build-arm64 | Build linux-arm64 image |
| create-manifest | Multi-arch manifest to GHCR |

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
