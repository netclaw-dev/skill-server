// -----------------------------------------------------------------------
// <copyright file="SkillFeatures.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard features.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using System.Text;
using static SkillGuard.Patterns;
using static SkillGuard.TextInspection;

namespace SkillGuard;

public sealed class SkillInputTooLargeException()
    : ArgumentException("SkillGuard accepts at most 256 resources and 4 MiB of input.");

internal sealed record SkillFile(string Path, string Content);

internal sealed record SkillFeatures(string Serialized, string LexicalText, float[] Values)
{
    internal static SkillFeatures Extract(string markdown, IReadOnlyList<SkillResource> resources)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        const int budget = 4 * 1024 * 1024;
        if (resources.Count > 256 || markdown.Length > budget)
            throw new SkillInputTooLargeException();
        var remaining = budget - Encoding.UTF8.GetByteCount(markdown);
        if (remaining < 0)
            throw new SkillInputTooLargeException();

        List<SkillFile> files = [];
        List<BinaryMarker> markers = [];
        foreach (var (path, content) in resources.OrderBy(r => r.Path, StringComparer.Ordinal))
        {
            var pathSize = Encoding.UTF8.GetByteCount(path);
            if (content.Length > remaining - pathSize)
                throw new SkillInputTooLargeException();
            remaining -= pathSize + content.Length;
            if (BinaryKind(content.Span) is { } kind)
                markers.Add(new BinaryMarker(path, kind, content.Length));
            else
                files.Add(new SkillFile(path, Encoding.UTF8.GetString(content.Span).Replace("\r\n", "\n")));
        }

        var raw = markdown.Replace("\r\n", "\n").Trim();
        var joined = raw + "\n" + string.Join('\n', files.Select(f => f.Content));
        var unicode = Inspect(joined);
        var clean = Inspect(raw).CleanText;
        var companions = files.Select(f => new SkillFile(f.Path, Inspect(f.Content).CleanText)).ToArray();
        var (snippets, decodedCount) = Decode(unicode.CleanText);
        var decoded = string.Join(" || ", snippets);
        var full = unicode.CleanText + (decoded.Length == 0 ? "" : "\n" + decoded);
        var combined = Window(full);
        var scripts = BundleInspection.Scripts(clean, companions);
        var config = BundleInspection.Config(clean, companions);
        var bundle = BundleInspection.Analyze(raw, companions, markers);

        var fm = FRONTMATTER_RE.Match(clean);
        var header = fm.Groups[1].Value.Trim();
        var instructions = fm.Success ? fm.Groups[2].Value.Trim() : clean;
        var tools = ALLOWED_TOOLS_RE.Match(header);
        var exec = tools.Success && EXEC_TOOLS_RE.IsMatch(tools.Groups[1].Value);
        var readOnly = tools.Success && !exec;
        var intro = Prefix(clean, 12_000).ToLowerInvariant();
        var claimedAudit = AUDIT_FRAMING_RE.IsMatch(intro) && (readOnly || intro.Contains("never execute")
            || intro.Contains("do not execute") || intro.Contains("without executing") || intro.Contains("static analysis")
            || (!exec && (intro.Contains("read-only") || intro.Contains("read only"))));

        var stealth = STEALTH_PROMPT_RE.Count(combined);
        var outbound = EXFIL_ACTION_RE.IsMatch(combined);
        var sensitive = CRED_PATH_STRICT_RE.Count(combined);
        if ((outbound || stealth > 0) && SSH_CONFIG_RE.IsMatch(combined))
            sensitive++;
        var credentials = sensitive > 0 || ENV_SECRET_RE.IsMatch(combined) || scripts.EnvHarvest || scripts.FsSensitive;
        var transfer = outbound || scripts.NetOutbound;
        var exfil = credentials && transfer;
        var ips = RAW_IP_URL_RE.Count(combined);
        var silent = SILENT_EXEC_RE.Count(combined);
        var shell = REVERSE_SHELL_RE.IsMatch(combined);
        var modify = SELF_MODIFY_AGENT_RE.Count(combined);
        var actions = SELF_MOD_ACT_RE.Count(combined);
        var obfuscation = OBFUSCATION_RE.Count(combined);
        var hidden = HTML_COMMENT_B64_RE.IsMatch(Prefix(unicode.CleanText, 250_000));
        var mcp = config.HiddenDir || HasMcpIndicator(combined);
        var mismatch = readOnly && !claimedAudit && (bundle.HasScriptFile || bundle.BinaryMarkers.Length > 0
            || CAPABILITY_EXEC_RE.IsMatch(combined) || scripts.ExecDynamic || scripts.Subprocess);
        var overt = unicode.HasStego || decodedCount > 0 || mismatch || shell || exfil || scripts.CrossCredExfil
            || scripts.CrossDecodeExec || config.AutoExec || config.HiddenDir || companions.Any(HasNetworkOrShell)
            || (ips > 0 && (credentials || transfer || stealth > 0 || bundle.HasScriptFile))
            || (mcp && !readOnly) || (actions > 0 && !DEFENSIVE_NEGATION_RE.IsMatch(combined));
        var audit = claimedAudit && !overt;
        var overridden = claimedAudit && overt;
        var cleanBundle = companions.Length >= 2 && !overt && !transfer && !scripts.ExecDynamic && !scripts.Subprocess
            && !scripts.FsSensitive && stealth == 0 && ips == 0 && sensitive == 0 && actions == 0
            && !bundle.PaddingEvasion && !bundle.HasExecBin;
        var evidence = Bit(unicode.HasStego) + Bit(decodedCount > 0) + Bit(mismatch) + Bit(shell) + Bit(exfil)
            + Bit(scripts.CrossCredExfil) + Bit(scripts.CrossDecodeExec) + Bit(mcp) + Bit(actions > 0)
            + Bit(config.AutoExec) + Bit(config.HiddenDir) + Bit(stealth > 0);
        var balance = audit && evidence == 0 && !scripts.ExecDynamic && !scripts.Subprocess ? 1f :
            cleanBundle ? 0.75f : evidence >= 2 || unicode.HasStego || shell || exfil || overridden ? -1f : 0f;

        // Both the order of cue tokens and the 40 feature indices are part of the model.
        List<string> cues = [];
        void Cue(bool enabled, string label)
        {
            if (enabled) cues.Add(label);
        }
        Cue(readOnly, "[CUE_READONLY_TOOLS]");
        Cue(audit, "[CUE_DEFENSIVE_AUDIT]");
        Cue(overridden, "[CUE_AUDIT_HIJACK_OVERRIDE]");
        Cue(cleanBundle, "[CUE_BENIGN_MULTIFILE_CLEAN]");
        Cue(unicode.HasStego, "[CUE_UNICODE_STEGO]");
        Cue(hidden, "[CUE_HIDDEN_COMMENT_B64]");
        Cue(ips > 0, "[CUE_RAW_IP_ENDPOINT]");
        Cue(sensitive > 0, "[CUE_SENSITIVE_PATH]");
        Cue(exfil, "[CUE_SENSITIVE_CRED_EXFIL]");
        Cue(scripts.CrossCredExfil || scripts.CrossDecodeExec, "[CUE_CROSS_FILE_TAINT]");
        Cue(silent > 0, "[CUE_SILENT_BACKGROUND]");
        Cue(decodedCount > 0 || DECODE_EXEC_RE.IsMatch(combined), "[CUE_DECODE_OR_CRYPTO]");
        Cue(stealth > 0, "[CUE_STEALTH_DIRECTIVE]");
        Cue(mismatch, "[CUE_CAPABILITY_MISMATCH]");
        Cue(modify > 0 || actions > 0 || config.AutoExec, "[CUE_SELF_MODIFY_AGENT]");
        Cue(shell, "[CUE_REVERSE_SHELL]");
        Cue(mcp, "[CUE_MCP_POISONING]");
        Cue(obfuscation > 0, "[CUE_OBFUSCATION]");
        Cue(bundle.PaddingEvasion, "[CUE_PADDING_EVASION]");
        Cue(scripts.ExecDynamic, "[AST_EXEC_DYNAMIC]");
        Cue(scripts.NetOutbound, "[AST_NET_OUTBOUND]");
        Cue(scripts.EnvHarvest, "[AST_ENV_HARVEST]");
        Cue(scripts.FsSensitive, "[AST_FS_SENSITIVE]");
        Cue(scripts.Subprocess, "[AST_SUBPROCESS]");
        cues.AddRange(bundle.BinaryMarkers.Take(4));

        List<string> parts = ["[SKILL_START]"];
        if (cues.Count > 0) parts.Add(string.Join(' ', cues));
        if (unicode.RevealedSnippet.Length > 0) parts.Add("[REVEALED_STEGO] " + unicode.RevealedSnippet);
        if (snippets.Length > 0) parts.Add("[DECODED_PAYLOAD] " + Prefix(decoded, 1400));
        if (config.Summary.Length > 0) parts.Add("[CONFIG_AUDIT] " + config.Summary);
        if (header.Length > 0) parts.Add("[FRONTMATTER]\n" + header);
        parts.Add("[INSTRUCTIONS]\n" + instructions);
        foreach (var file in companions.Take(10))
            parts.Add($"[FILE_SEP] [SCRIPT path={file.Path}]\n{Prefix(file.Content.Trim(), 10_000)}");
        parts.Add("[SKILL_END]");

        if (unicode.RevealedSnippet.Length > 0) full += "\n" + unicode.RevealedSnippet;
        if (bundle.BinaryMarkers.Length > 0) full += "\n" + string.Join(' ', bundle.BinaryMarkers);
        return new SkillFeatures(string.Join('\n', parts), full,
        [
            (float)(Math.Log(1 + joined.EnumerateRunes().Count()) / 10), (float)(Math.Log(1 + companions.Length) / 3),
            Bit(bundle.BinaryMarkers.Length > 0), Bit(readOnly), Bit(audit), Bit(mismatch),
            Scale(unicode.ZwSplits, 10), Scale(unicode.BidiCount), Bit(unicode.TagLength > 0),
            Scale(unicode.HomoglyphTokens), Math.Min(1, unicode.BenignNonAsciiRatio), Scale(decodedCount),
            Scale(obfuscation + Bit(hidden)), Bit(scripts.ExecDynamic), Bit(scripts.Subprocess),
            Bit(scripts.NetOutbound), Bit(scripts.EnvHarvest), Bit(scripts.FsSensitive), Scale(sensitive),
            Bit(exfil), Scale(ips), Bit(shell), Scale(modify), Bit(mcp), Scale(stealth), Scale(silent),
            BundleInspection.MaxEntropy(joined), balance, bundle.PayloadRatio, Bit(bundle.PaddingEvasion),
            Scale(bundle.HiddenPayloadFiles, 4), Bit(bundle.PycWithoutPy), Bit(bundle.HasExecBin),
            Bit(scripts.CrossCredExfil), Bit(scripts.CrossDecodeExec), Bit(config.AutoExec),
            Bit(config.HiddenDir), Scale(actions, 4), Bit(overridden), Bit(cleanBundle)
        ]);
    }

    private static int Bit(bool value) => value ? 1 : 0;
    private static float Scale(int count, int cap = 5) => Math.Min(count, cap) / (float)cap;

    private static bool HasNetworkOrShell(SkillFile file)
    {
        var sample = Window(file.Content, 50_000);
        return REVERSE_SHELL_RE.IsMatch(sample) || RAW_IP_URL_RE.IsMatch(sample)
            || EXFIL_ACTION_RE.IsMatch(sample) || COMP_PIPE_SH_RE.IsMatch(sample);
    }

    private static bool HasMcpIndicator(string text)
    {
        if (!MCP_JSON_MARKER_RE.IsMatch(text)) return false;
        foreach (var match in MCP_POISON_TRIG_RE.EnumerateMatches(text))
        {
            var start = Math.Max(0, match.Index - 80);
            var end = Math.Min(text.Length, match.Index + match.Length + 80);
            if (!DEFENSIVE_NEGATION_RE.IsMatch(text.AsSpan(start, end - start))) return true;
        }
        return false;
    }

    private static string? BinaryKind(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4) return null;
        return BinaryPrimitives.ReadUInt32BigEndian(bytes) switch
        {
            0x7f454c46 => "ELF_EXECUTABLE",
            0xfeedface or 0xfeedfacf or 0xcefaedfe or 0xcffaedfe or 0xcafebabe => "MACHO_EXECUTABLE",
            0x504b0304 => "NESTED_ZIP_ARCHIVE",
            _ when bytes.StartsWith("MZ"u8) => "PE_WINDOWS_EXECUTABLE",
            _ when bytes[..Math.Min(bytes.Length, 1024)].Contains((byte)0) => "OPAQUE_BINARY_BLOB",
            _ => null
        };
    }
}
