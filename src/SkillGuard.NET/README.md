# SkillGuard.NET

SkillGuard.NET screens an agent skill and its companion files before you install or publish them.
It runs [SkillGuard Fast](https://huggingface.co/watchdogsrox/SkillGuard/tree/f9c4c629c0c89ad0f381a23d979db15055709355/fast)
on the CPU with ONNX Runtime. C# handles preprocessing and inference locally. The scanner doesn't
execute the skill, follow its links or send its contents to a remote service.

## Install

Add [SkillGuard](https://www.nuget.org/packages/SkillGuard) to a .NET 10 or later project.

```sh
dotnet add package SkillGuard
```

The package includes the model and requires no running Skill Server. Petabridge maintains this
C# implementation of [416rehman's SkillGuard](https://github.com/416rehman/SkillGuard) using the
Fast checkpoint from [watchdogsrox](https://huggingface.co/watchdogsrox/SkillGuard).

## Scan a skill

Run this example from a directory containing `SKILL.md` and `references/guide.md`.

```csharp
using System;
using System.IO;
using SkillGuard;

using var scanner = new SkillGuardScanner();
var markdown = File.ReadAllText("SKILL.md");
var guide = new SkillResource("references/guide.md", File.ReadAllBytes("references/guide.md"));
SkillVerdict verdict = scanner.Scan(markdown, [guide]);
Console.WriteLine(verdict);
```

For a single file, call `scanner.Scan(markdown)`. Reuse the scanner across submissions and dispose
it when finished. The verdict covers the whole submission. Your application decides what to accept,
review or reject for `Benign`, `Suspicious` and `Malicious`. A failed scan leaves the submission
unassessed. A benign verdict alone cannot establish that a skill is safe.

[Skill Server's upload policy](https://github.com/netclaw-dev/skill-server/blob/dev/README.md#skillguard-upload-scanning)
defaults to Off. Normal blocks malicious uploads and warns on suspicious ones. Strict blocks both.
Both enabled modes refuse unscored uploads.

## What the benchmark measured

We scored Markdown as inert text in the [original evaluation](https://github.com/netclaw-dev/skill-server/pull/190).
A flag means the model returned `Suspicious` or `Malicious`. The model returned no suspicious verdicts
on the ATR sample.

| Evaluation | Input label | Flagged | Total |
| --- | --- | ---: | ---: |
| [ATR skill benchmark](https://huggingface.co/datasets/Agent-Threat-Rule/atr-skill-benchmark/blob/7219b10d2ac077e3db8c87d43d653a67935cdb5d/README.md) | Malicious | 30 | 32 |
| ATR skill benchmark | Benign | 0 | 466 |
| [ClawHub Security Signals sample](https://huggingface.co/datasets/OpenClaw/clawhub-security-signals/tree/69dcbd323c155312fb000ec89ea0b1efdf6a5757) | Registry flagged as malicious | 9 | 24 |
| ClawHub Security Signals sample | Registry labeled clean | 8 | 500 |

On ATR the model caught **93.75%** of the malicious entries and missed two. The sample contains
only 32 malicious entries. Training overlap is unknown, and zero false positives in 466 examples
doesn't guarantee the same result on your feed.

ClawHub uses automated labels that can reflect companion files. We scored only the Markdown and
sampled by label, so these counts measure agreement with the registry. They cannot tell you what
fraction of flags in a live feed will be correct.

In a separate implementation check, the Linux x64 Native AOT build matched the
[pinned Python reference](https://github.com/416rehman/SkillGuard/tree/b1fc65723c18e7b2b9ef56d4b7feb29a28559cd8)
on all 1,210 verdicts. Two documents produced different intermediate features because the C# encoder
approximates Python syntax with lexical analysis. Both implementations can make the same mistake.

## Deployment and limits

- Building or publishing the application copies the [Fast INT8 model, tokenizer and manifest](https://huggingface.co/watchdogsrox/SkillGuard/blob/f9c4c629c0c89ad0f381a23d979db15055709355/fast/manifest.json)
  into `skillguard/` under `AppContext.BaseDirectory`. Keep these files and the native ONNX Runtime
  library with the application. No Python installation, API key or first-run model download is required.
- On Linux and macOS, set `ORT_DISABLE_TELEMETRY=1` before starting the process to disable ONNX Runtime
  telemetry. The Skill Server container already sets it.
- A submission can include up to 256 resources. Markdown, UTF-8 resource paths and resource contents
  share a 4 MiB limit.
- The v3 encoder uses 40 static features, a 2,048-element lexical sketch and up to 12 windows of
  512 tokens. It samples long submissions. Binary files contribute metadata. Nested archives stay packed.

## Updating the model

The pinned checkpoint is `SkillGuardModelV12-Fast-INT8`. The scanner checks the length and SHA-256
digest of each file before loading it. Review the upstream license and
[checksums](https://huggingface.co/watchdogsrox/SkillGuard/blob/f9c4c629c0c89ad0f381a23d979db15055709355/checksums.sha256),
update the three files in `Model/` together with the constants in `SkillGuardModel.cs`, and compare
verdicts against the matching reference implementation. Repeat the Native AOT and offline upload
checks. A model update can change which uploads a policy accepts.

See [third-party notices](https://github.com/netclaw-dev/skill-server/blob/dev/src/SkillGuard.NET/THIRD-PARTY-NOTICES.md)
for model and preprocessing credits and licensing.
