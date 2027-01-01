# SkillServer Project Context

## Purpose

SkillServer is a self-hosted skill registry for AI agents, enabling organizations to host proprietary skills behind their firewall. It implements industry-standard discovery protocols for interoperability.

## Standards Implemented

| Standard | Endpoint | Purpose |
|----------|----------|---------|
| AgentSkills.io | SKILL.md format | Skill definition format |
| Cloudflare RFC v0.2.0 | `/.well-known/agent-skills/index.json` | Discovery protocol |

## Planned Native Extensions

| Extension | Endpoint | Purpose |
|-----------|----------|---------|
| NetClaw native manifest | `/manifest.json` | Rich paginated sync feed for skills and sub-agents |

## Architecture

```
┌─────────────────────────────────────────────────────────────┐
│                        SkillServer                          │
├─────────────────────────────────────────────────────────────┤
│  Minimal APIs (Endpoints.cs)                                │
│    ├── Discovery: RFC index                                 │
│    ├── Skills: CRUD operations                              │
│    └── Blobs: Content-addressable storage                   │
├─────────────────────────────────────────────────────────────┤
│  Services                                                   │
│    ├── SkillUploadService - Upload handling, validation     │
│    ├── IndexGenerator - reads rows, URLs; index via library │
│    └── BlobStorage - Content-addressable file storage       │
├─────────────────────────────────────────────────────────────┤
│  Data                                                       │
│    ├── SQLite (metadata, versions, file refs)               │
│    └── File system (sha256-addressed blobs)                 │
└─────────────────────────────────────────────────────────────┘
```

## Projects

| Project | Purpose | Packable |
|---------|---------|----------|
| `src/SkillServer` | ASP.NET Core server | No (container) |
| `src/Netclaw.SkillClient` | .NET client library | Yes (NuGet) |
| `src/SkillGuard.NET` | In-process SkillGuard Fast upload assessment | Yes (NuGet `SkillGuard`) |
| `src/Netclaw.AgentPlugins` | Local plugin inspection | Yes (NuGet) |
| `src/Netclaw.SkillDistribution` | Pure per-skill archive building and Cloudflare v0.2 index writing shared by Skill Server and in-process consumers. No SQLite or web host | Yes (NuGet) |
| `src/Netclaw.SkillServer.Cli` | Publishing and management | Yes (tool) |
| `src/SkillServer.AppHost` | Aspire local dev host | No |
| `tests/SkillServer.Tests` | Unit tests | No |
| `tests/SkillServer.Integration.Tests` | Integration tests | No |

## Tech Stack

- **.NET 11 and C# 15** for the server, Aspire AppHost and test projects
- **.NET 10** for the CLI, HTTP client, plugin reader and SkillGuard library
- **ASP.NET Core Minimal APIs** - HTTP layer
- **SQLite + Dapper** - Metadata storage (AOT-compatible)
- **System.Text.Json** - Serialization (source-generated, AOT-ready)
- **Content-addressable storage** - Blob deduplication via SHA-256

## Design Constraints

1. **API key authentication** - SHA-256 hashed keys, write-only protection, reads stay open
2. **AOT-ready** - No reflection-based serialization
3. **Offline deployment** - SQLite and native ONNX Runtime libraries accompany the executable. Enabled scanning requires the pinned SkillGuard model files
4. **Multi-arch containers** - linux-x64, linux-arm64

## Ownership

- **Owner:** Petabridge, LLC
- **License:** Apache-2.0
- **Primary contributors:** Petabridge team (~80% of commits)
- **External contributions:** Welcome, follow contribution guidelines

## Current State (v0.1.0)

- Full CRUD for skills with versioning
- RFC discovery endpoint
- Content-addressable blob storage
- 52 tests passing (45 unit + 7 integration)
- Multi-arch container publishing
- NuGet client library

## Future Roadmap

- Rate limiting
- Audit logging
- Webhook notifications
- Native manifest for richer NetClaw sync
- Sub-agent definition publishing and sync
