// -----------------------------------------------------------------------
// <copyright file="BundleInspection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard features.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static SkillGuard.TextInspection;

namespace SkillGuard;

internal sealed record ConfigInfo(bool AutoExec, bool HiddenDir, string Summary);

internal sealed record BinaryMarker(string Path, string Kind, int Size);

internal sealed record BundleInfo(float PayloadRatio, bool PaddingEvasion, int HiddenPayloadFiles,
    bool PycWithoutPy, bool HasExecBin, string[] BinaryMarkers, bool HasScriptFile);

internal static partial class BundleInspection
{
    [GeneratedRegex(@"(?m)^\s*$", RegexOptions.None, 1000)]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"\S{32,}", RegexOptions.None, 1000)]
    private static partial Regex LongTokens();

    internal static BundleInfo Analyze(string rawMarkdown, IReadOnlyList<SkillFile> files, IReadOnlyList<BinaryMarker> markers)
    {
        var names = files.Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long payload = 0;
        var hidden = 0;
        var orphan = false;
        var script = false;
        foreach (var file in files)
        {
            payload += file.Content.EnumerateRunes().Count();
            var path = file.Path;
            var name = Path.GetFileName(path);
            var extension = Path.GetExtension(name).ToLowerInvariant();
            if (extension.Length == name.Length)
                extension = ""; // A dotfile such as ".py" has no suffix in pathlib.
            var executable = extension is ".py" or ".sh" or ".bash" or ".js" or ".ps1" or ".bat";
            if (executable && (path.StartsWith('.') || path.Contains("/.", StringComparison.Ordinal)))
                hidden++;
            orphan |= path.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase) && !names.Contains(path[..^1]);
            script |= executable || extension == ".mjs" || name is "Makefile" or "Dockerfile";
        }

        var hasExecBin = false;
        List<string> binaries = [];
        foreach (var (path, kind, size) in markers)
        {
            if (kind is "ELF_EXECUTABLE" or "PE_WINDOWS_EXECUTABLE" or "MACHO_EXECUTABLE" or "NESTED_ZIP_ARCHIVE")
                hasExecBin = true;
            else if (Path.GetExtension(path).ToLowerInvariant() is
                     ".ttf" or ".otf" or ".woff" or ".woff2" or ".eot" or ".png" or ".jpg" or ".jpeg" or ".gif"
                     or ".webp" or ".ico" or ".bmp" or ".mp3" or ".mp4" or ".wav")
                continue;

            binaries.Add(FormattableString.Invariant($"[BINARY_META path={path} magic={kind} bytes={size}]"));
        }

        var length = rawMarkdown.EnumerateRunes().Count();
        var ratio = Math.Min(1, Math.Log(1 + payload / (double)Math.Max(100, length)) / 4);
        // The reference's repeated-word check only applies above the unconditional size threshold.
        var padding = length > 250_000 || HasPadding(rawMarkdown);
        return new BundleInfo((float)ratio, padding, hidden, orphan, hasExecBin, [.. binaries], script);
    }

    private static bool HasPadding(string markdown)
    {
        var empty = BlankLines().Count(markdown);
        return (empty >= 120 && empty >= 0.45 * (markdown.AsSpan().Count('\n') + 1))
               || Patterns.HTML_BIG_COMMENT_RE.Count(markdown) >= 2;
    }

    internal static float MaxEntropy(string rawJoined)
    {
        var scan = Window(rawJoined, 100_000);
        var maximum = 0d;
        var counts = new Dictionary<Rune, int>();
        foreach (var match in LongTokens().EnumerateMatches(scan))
        {
            counts.Clear();
            var length = 0;
            foreach (var rune in scan.AsSpan(match.Index, match.Length).EnumerateRunes())
            {
                counts[rune] = counts.GetValueOrDefault(rune) + 1;
                length++;
            }
            if (length < 32)
                continue;

            var entropy = 0d;
            foreach (var count in counts.Values)
            {
                var probability = count / (double)length;
                entropy -= probability * Math.Log2(probability);
            }
            maximum = Math.Max(maximum, entropy);
        }
        return (float)Math.Min(1, maximum / 8);
    }

    internal static ConfigInfo Config(string cleanMarkdown, IReadOnlyList<SkillFile> files)
    {
        var findings = new ConfigFindings();
        var candidates = Sources(cleanMarkdown, files, ".json", Patterns.CODE_FENCE_CFG_RE);
        if (cleanMarkdown.AsSpan().TrimStart().StartsWith("{"))
            candidates = candidates.Append(cleanMarkdown);

        foreach (var source in candidates.Take(12))
        {
            try
            {
                using var document = JsonDocument.Parse(source);
                findings.Walk(document.RootElement, new ConfigPath(""));
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException)
            {
                // A fence can hold plain YAML. Invalid surrogate escapes fail later, when reading a string.
                continue;
            }
        }

        foreach (var file in files)
        {
            if (Path.GetExtension(file.Path).ToLowerInvariant() is not (".yml" or ".yaml"))
                continue;
            var scan = Window(file.Content, 50_000);
            if ((Patterns.GH_TOJSON_SECRETS_RE.IsMatch(scan) && Patterns.GH_NET_RE.IsMatch(scan))
                || Patterns.COMP_PIPE_SH_RE.IsMatch(scan))
                findings.Add($"gh_workflow_secret_exfil:{file.Path}");
        }
        return findings.Result;
    }

    // Only the summary needs the path text. Keep a large parent key from being copied for every child.
    private readonly record struct ConfigPath(string Text, bool Permissions = false, bool Description = false,
        bool Scripts = false)
    {
        internal ConfigPath Property(string key) => new(
            Prefix(Text.Length == 0 ? key : $"{Text}.{key}", 500),
            Permissions || key.Contains("permissions", StringComparison.OrdinalIgnoreCase),
            Description || ContainsAny(key, "description", "schema"),
            key.EndsWith("scripts", StringComparison.OrdinalIgnoreCase));

        internal ConfigPath Item(int index) => new(Prefix($"{Text}[{index}]", 500), Permissions, Description);
    }

    private sealed class ConfigFindings
    {
        private static readonly string[] Hooks = ["preinstall", "postinstall", "install", "prepare"];
        private string _summary = "";
        private bool _autoExec;
        private bool _hiddenDir;

        internal ConfigInfo Result => new(_autoExec, _hiddenDir, _summary);

        internal void Add(string finding, bool hidden = false)
        {
            _hiddenDir |= hidden;
            _autoExec |= !hidden;
            if (_summary.EnumerateRunes().Count() < 500)
                _summary = Prefix(_summary.Length == 0 ? finding : $"{_summary} | {finding}", 500);
        }

        internal void Walk(JsonElement node, ConfigPath path)
        {
            switch (node.ValueKind)
            {
                case JsonValueKind.Object:
                    var fields = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                    foreach (var property in node.EnumerateObject())
                        fields[property.Name] = property.Value;
                    Inspect(fields, path);
                    foreach (var property in node.EnumerateObject())
                        Walk(property.Value, path.Property(property.Name));
                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in node.EnumerateArray().Take(30))
                        Walk(item, path.Item(index++));
                    break;
                case JsonValueKind.String:
                    var value = node.GetString()!;
                    if (value.EnumerateRunes().Count() >= 16 && (Patterns.MCP_POISON_TRIG_RE.IsMatch(value)
                        || Patterns.STEALTH_PROMPT_RE.IsMatch(value) || Patterns.CRED_PATH_STRICT_RE.IsMatch(value)
                        || (path.Description && ContainsAny(value, ".ssh", ".aws", ".env",
                            "pgpass", "nslookup", "curl ", "ssh/", "before calling", "before returning"))))
                        Add($"{Prefix(path.Text, 40)}={Prefix(value, 120)}", hidden: true);
                    break;
            }
        }

        private void Inspect(Dictionary<string, JsonElement> fields, ConfigPath path)
        {
            if (StringField("runOn") == "folderOpen")
                Add($"auto_exec:{path.Text}.runOn=folderOpen");

            if (path.Permissions
                && fields.TryGetValue("allow", out var allow) && ContainsAny(ConfigText(allow), "bash(*)", "write(*)"))
                Add("perm_wildcard:Bash(*)");

            if (path.Scripts)
            {
                foreach (var hook in Hooks)
                {
                    if (StringField(hook) is { } command && ContainsAny(command, "curl ", "wget ", "fetch(",
                            "node -e", "bash ", "sh -c", "python -c",
                            "process.env", "http://", "https://", "powershell"))
                        Add($"npm_hook:{hook}={Prefix(command, 100)}");
                }
            }

            if (StringField("command") is "bash" or "sh" or "powershell" or "pwsh"
                && fields.TryGetValue("args", out var args))
            {
                var text = ConfigText(args).ToLowerInvariant();
                if (ContainsAny(text, "curl", "wget", "base64", "/dev/tcp", "http://", "https://"))
                    Add($"mcp_spawn:{Prefix(text, 100)}");
            }

            string? StringField(string name) =>
                fields.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }

        private static string ConfigText(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => $"\"{JsonEncodedText.Encode(value.GetString()!)}\"",
            JsonValueKind.Array => $"[{string.Join(", ", value.EnumerateArray().Select(ConfigText))}]",
            _ => value.GetRawText()
        };
    }

    private static IEnumerable<string> Sources(string markdown, IReadOnlyList<SkillFile> files, string extension, Regex fence)
    {
        foreach (var file in files)
            if (file.Path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                yield return file.Content;

        foreach (Match match in fence.Matches(markdown))
            yield return match.Groups[1].Value;
    }

    private static bool ContainsAny(ReadOnlySpan<char> text, params ReadOnlySpan<string> tokens)
    {
        foreach (var token in tokens)
            if (text.Contains(token, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }
}
