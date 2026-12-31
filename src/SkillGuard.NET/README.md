# SkillGuard.NET

This library is part of Skill Server. NuGet packaging is disabled. The project copies its pinned model to
the application's `skillguard/` directory. No download, Python process or API key is needed.

```csharp
using SkillGuard;

using var scanner = new SkillGuardScanner();
var verdict = scanner.Scan(markdown, [new SkillResource("references/guide.md", guideBytes)]);
```

Reuse the scanner. The caller owns the policy. An exception means the submission could not be assessed.
Scanning does not execute the submitted code or fetch its links.

## Scope

The encoder follows the upstream v3 Fast input contract, with 40 static features, a 2,048-element lexical
sketch and up to 12 windows of 512 tokens. Long submissions are sampled. File contents contribute jointly,
so a verdict applies to the submission as a whole. Binary files contribute metadata. The scanner does not
unpack nested archives. Bounded lexical analysis approximates Python syntax features and can produce
different intermediate values from the upstream syntax tree.

## Updating the model

The three files in `Model/` come from [SkillGuard Fast](https://huggingface.co/watchdogsrox/SkillGuard/tree/f9c4c629c0c89ad0f381a23d979db15055709355/fast).
They are versioned together as binary files to preserve their bytes on Windows and Linux. The scanner
verifies lengths and SHA-256 digests before loading them. To update the model, review the upstream license
and [checksums](https://huggingface.co/watchdogsrox/SkillGuard/blob/f9c4c629c0c89ad0f381a23d979db15055709355/checksums.sha256),
update all three files and the constants in `SkillGuardModel.cs`, and compare inference with the corresponding
reference implementation. Recheck a native publish and an offline upload. Model changes can alter which
uploads are accepted even if policy settings stay the same.

See [third-party notices](THIRD-PARTY-NOTICES.md) and [server configuration](../../README.md#skillguard-upload-scanning).
