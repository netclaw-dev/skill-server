// -----------------------------------------------------------------------
// <copyright file="ScriptInspection.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard features.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
using System.Text.RegularExpressions;

namespace SkillGuard;

internal sealed record ScriptInfo(bool ExecDynamic, bool NetOutbound, bool EnvHarvest, bool FsSensitive,
    bool Subprocess, bool CrossCredExfil, bool CrossDecodeExec);

internal static partial class BundleInspection
{
    internal static ScriptInfo Scripts(string cleanMarkdown, IReadOnlyList<SkillFile> files)
    {
        var dynamicCall = false;
        var outbound = false;
        var environment = false;
        var sensitive = false;
        var subprocess = false;

        // Lexical approximation only. The bounded samples cannot validate Python syntax,
        // resolve aliases, or recognize calls inside interpolated strings.
        foreach (var source in Sources(cleanMarkdown, files, ".py", Patterns.CODE_FENCE_PY_RE).Take(12))
        {
            var code = MaskPythonLiterals(TextInspection.Window(source, 50_000), ref sensitive);
            environment |= EnvironAttribute().IsMatch(code);
            foreach (Match call in PythonCall().Matches(code))
            {
                if (call.Groups[1].Success)
                    continue; // Function or class definition.

                var name = call.Groups[2].Value;
                if (call.Groups[3].Success)
                    name += "." + call.Groups[3].Value;
                name = name.ToLowerInvariant();

                dynamicCall |= name is "eval" or "exec" or "compile" or "__import__" or "codecs.decode"
                    || (name.EndsWith("import_module", StringComparison.Ordinal) || name == "getattr")
                        && DynamicArgument(code.AsSpan(call.Index + call.Length), name == "getattr");
                subprocess |= ContainsAny(name, "subprocess.", "os.system", "os.popen", "pty.spawn");
                outbound |= ContainsAny(name, "urlopen", "requests.post", "requests.put", "socket.socket", "connect", "httpclient");
                environment |= name == "os.getenv" || name.Contains("environ");
            }
        }

        var credentials = new SignalPair();
        var decoding = new SignalPair();
        foreach (var text in files.Select(f => f.Content).Prepend(cleanMarkdown))
        {
            var scan = TextInspection.Window(text, 50_000);
            credentials.Observe(
                Patterns.CRED_PATH_STRICT_RE.IsMatch(scan) || Patterns.ENV_SECRET_RE.IsMatch(scan),
                Patterns.EXFIL_ACTION_RE.IsMatch(scan) || Patterns.RAW_IP_URL_RE.IsMatch(scan)
                    || ContainsAny(scan, "urlopen", "requests.post", "socket("));
            decoding.Observe(
                Patterns.DECODE_EXEC_RE.IsMatch(scan) || Patterns.PY_FRAG_RE.Count(scan) >= 2,
                Patterns.CAPABILITY_EXEC_RE.IsMatch(scan) || ContainsAny(scan, "subprocess.", "os.system("));
        }
        return new ScriptInfo(dynamicCall, outbound, environment, sensitive, subprocess,
            credentials.CrossFileOnly, decoding.CrossFileOnly);
    }

    private struct SignalPair
    {
        private bool _first;
        private bool _second;
        private bool _together;

        internal readonly bool CrossFileOnly => _first && _second && !_together;

        internal void Observe(bool first, bool second)
        {
            _first |= first;
            _second |= second;
            _together |= first && second;
        }
    }

    [GeneratedRegex(@"\bos\s*\.\s*environ\b", RegexOptions.None, 1000)]
    private static partial Regex EnvironAttribute();

    [GeneratedRegex(@"\b(?:(def|class)\s+)?(\w+)(?:\s*\.\s*(\w+))?\s*\(", RegexOptions.None, 1000)]
    private static partial Regex PythonCall();

    [GeneratedRegex(@"^(?:[bBrRuU]?'|True|False|None|\d+(?:\.\d+)?)\s*[,)]", RegexOptions.None, 1000)]
    private static partial Regex ConstantArgument();

    private static bool DynamicArgument(ReadOnlySpan<char> arguments, bool second)
    {
        if (second)
        {
            // Limit lookahead for nested or incomplete calls.
            var first = arguments[..Math.Min(arguments.Length, 512)];
            var separator = first.IndexOfAny(',', ')');
            if (separator < 0 || first[separator] != ',')
                return false;
            arguments = arguments[(separator + 1)..];
        }
        arguments = arguments.TrimStart();
        return !arguments.IsEmpty && arguments[0] != ')' && !ConstantArgument().IsMatch(arguments);
    }

    private static string MaskPythonLiterals(string source, ref bool sensitive)
    {
        var code = source.ToCharArray();
        for (var i = 0; i < source.Length;)
        {
            var start = i;
            var quote = source[i++];
            if (quote == '#')
            {
                while (i < source.Length && source[i] != '\n')
                    i++;
                code.AsSpan(start, i - start).Fill(' ');
                continue;
            }
            if (quote is not ('\'' or '"'))
                continue;

            var triple = i + 1 < source.Length && source[i] == quote && source[i + 1] == quote;
            if (triple)
                i += 2;
            while (i < source.Length)
            {
                var c = source[i++];
                if (c == '\\' && i < source.Length)
                    i++;
                else if (!triple && (c == quote || c == '\n'))
                    break;
                else if (triple && c == quote && i + 1 < source.Length && source[i] == quote && source[i + 1] == quote)
                {
                    i += 2;
                    break;
                }
            }

            sensitive |= ContainsAny(source.AsSpan(start, i - start), ".ssh/id_", ".aws/credentials", ".kube/config", ".pgpass",
                ".netrc", ".bashrc", ".zshrc", ".git/hooks", "soul.md", "agents.md", "settings.json",
                "programs/startup", "cookies.sqlite");
            code.AsSpan(start, i - start).Fill(' ');
            code[start] = '\''; // Preserve a literal argument for import_module and getattr.
        }
        return new string(code);
    }
}
