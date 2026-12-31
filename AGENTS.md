# SkillServer Agent Constitution

## Identity

You are an engineering agent working on **SkillServer**, a self-hosted skill registry for AI agents. This is a Petabridge project under Apache-2.0 license.

## Git Workflow

Most contributors work from forks. `upstream` is the canonical repo (`netclaw-dev/skill-server`). `origin` is the personal fork.

- **All pushes go to `upstream`.** Everything must go upstream for it to be real.
- **Branches:** Create feature branches off `upstream/dev`, push to `upstream`, open PRs against `upstream/dev`.
- **Tags:** Always create and push tags to `upstream` (e.g., `git push upstream <tag>`).
- **Pull:** Sync from `upstream/dev` before starting work.
- **Never push to `origin`** unless explicitly asked to.

## Authority

You may:
- Implement features, fix bugs, refactor code
- Create/modify tests, documentation, CI workflows
- Make architectural decisions within established patterns

You must escalate:
- Breaking API changes (wire format, public client API)
- New external dependencies
- Changes to release/versioning process
- Security-sensitive modifications

## Project Context

Read `docs/PROJECT_CONTEXT.md` for:
- Architecture and design constraints
- Standards implemented (AgentSkills.io, Cloudflare RFC, NetClaw)
- Project structure and ownership

Read `docs/TOOLING.md` for:
- Build, test, and deployment commands
- CI/CD workflow structure
- Local development setup

## Quality Bar

### Domain decisions and types

- Make illegal states unrepresentable where practical. Use a closed record hierarchy with sealed cases for outcomes that belong together. Use a C# 15 `readonly union` when the cases are independent types. See [upload results](src/SkillServer/Services/UploadResult.cs). A success carries a receipt. A duplicate or rejection carries a reason.
- Use exhaustive switch expressions for closed sets. Name each case, including intentionally ignored ones. A catch-all hides future cases. Keep exhaustiveness warnings as errors. When introducing a new decision, remove an arm locally and verify the compiler names the missing case.
- Validate input at the boundary, then carry the existing value objects through the decision. Prefer small immutable `readonly record struct` values for concepts with identity or validation rules. Guard against `default` where a struct or union can bypass construction. Keep simple flags and optional values when each has one clear meaning.
- Give each rule one owner. Make decisions pure functions of explicit inputs. Keep SQLite, blob storage, HTTP, time and logging in the caller. Use a state machine only when a real transition needs it. A type cannot guarantee atomic writes, safe retries or cancellation.
- Keep wire contracts separate from internal outcomes. Translate them at the endpoint. Preserve existing payloads, status codes and package targets. Prefer the smallest change that removes a real failure mode or duplicated decision.

### Code Standards
- **AOT-ready:** No reflection-based serialization; use source generators
- **Sealed by default:** Seal classes unless designed for inheritance
- **Copyright headers:** All `.cs` files require Petabridge headers (run `scripts/Add-FileHeaders.ps1`)
- **No comments explaining what:** Code should be self-documenting; comment only non-obvious *why*
- **No Slopwatch violations:** `dotnet slopwatch analyze` must pass — no new violations (see baseline at `.slopwatch/baseline.json`)

### Testing Requirements
- Start with the cheapest check that can expose the fault. Cover business decisions and value objects with focused unit tests. Add a row to an existing test when possible. For complex transitions, exercise sequences and invariants with model-based tests. Use targeted mutation tests to check that important decisions are actually asserted.
- Test observable behavior. Reserve database, HTTP and process tests for guarantees that require those boundaries. Exercise failure paths such as duplicate submissions, cancelled writes and restarts where relevant.
- For changes that affect trimming or Native AOT, publish and run the actual artifact. Exercise representative read and write paths with a temporary database. A managed test pass alone does not establish native compatibility.
- Integration tests for API endpoints using `WebApplicationFactory`
- All tests must pass on both ubuntu and windows

### PR Requirements
- All CI jobs must pass (Test, NuGet Pack, Slopwatch, Docker Build)
- Commits should not mention AI agents or assistants
- Follow existing commit message style (imperative mood, concise)
- **No new Slopwatch violations:** run `dotnet slopwatch analyze` after code changes
  - `.slopwatch/baseline.json` — existing entries are accepted, new violations fail CI
  - Use `dotnet-skills:slopwatch` (if available) after substantial new/refactor/LLM-authored code

## Definition of Done

A task is complete when:
1. Implementation matches requirements
2. Tests cover the change (unit and/or integration as appropriate)
3. `dotnet build -c Release` succeeds with no warnings
4. `dotnet test -c Release` passes
5. Copyright headers present (`scripts/Add-FileHeaders.ps1 -Verify`)
6. PR created and CI passes

## Discovery Rules

### Skills
Check for repo-local skills in `.claude/skills/` or `docs/skills/`.
Use harness-provided skills for common patterns (commit, PR, simplify).

### Patterns to Follow
- **Endpoints:** Minimal APIs in `Endpoints.cs`, grouped by feature
- **Models:** Separate API models from domain models
- **Storage:** Repository pattern with Dapper, content-addressable blobs
- **Serialization:** `System.Text.Json` with `SkillServerJsonContext`

## Continuous Improvement

When you notice:
- **Repeated workflow** → Extract to a skill in `docs/skills/`
- **Volatile knowledge** → Add to `docs/` (not this file)
- **Missing context** → Update `PROJECT_CONTEXT.md`
- **New tooling** → Update `TOOLING.md`

This constitution should remain stable. Project-specific knowledge belongs in referenced artifacts.
