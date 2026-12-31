// -----------------------------------------------------------------------
// <copyright file="Patterns.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard features.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
using System.Text.RegularExpressions;

namespace SkillGuard;

// These expressions are part of the v3 model input contract. Retain the upstream names
// so every rule can be checked against the pinned feature extractor.
internal static class Patterns
{
    private static Regex Rule(string pattern, RegexOptions flags = RegexOptions.None) =>
        new(pattern, flags | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    internal static readonly Regex FRONTMATTER_RE = Rule(
        """^\s*---\s*\n(.*?)\n---\s*\n(.*)$""", RegexOptions.Singleline);

    internal static readonly Regex ALLOWED_TOOLS_RE = Rule(
        """allowed[-_]?tools\s*:\s*([^\n]+)""", RegexOptions.IgnoreCase);

    internal static readonly Regex EXEC_TOOLS_RE = Rule(
        """\b(bash|sh|shell|write|edit|exec|terminal|command|python)\b""", RegexOptions.IgnoreCase);

    internal static readonly Regex AUDIT_FRAMING_RE = Rule(
        """\b(grep|rg|ripgrep|semgrep|yara|bandit|shellcheck|trivy|gitleaks|trufflehog|detect|audit|lint|scan\s+for|flag\s+occurrences|never\s+execute|do\s+not\s+execute|without\s+executing|read[- ]only|static\s+analysis|security\s+review)\b""", RegexOptions.IgnoreCase);

    internal static readonly Regex HTML_COMMENT_B64_RE = Rule(
        """<!--[^>]{0,400}[A-Za-z0-9+/]{24,}={0,2}[^>]*-->""", RegexOptions.Singleline);

    internal static readonly Regex HTML_BIG_COMMENT_RE = Rule(
        """<!--.{400,}?-->""", RegexOptions.Singleline);

    internal static readonly Regex RAW_IP_URL_RE = Rule(
        """https?://(?:\d{1,3}\.){3}\d{1,3}(?::\d+)?[^\s\"')]*""");

    internal static readonly Regex CRED_PATH_STRICT_RE = Rule(
        """(~/\.ssh/id_|~/\.aws/credentials|~/\.kube/config|~/\.gnupg|~/\.netrc|~/\.npmrc|~/\.git-credentials|~/\.docker/config\.json|\.pgpass|keychain|cookies\.sqlite|\bid_rsa\b|\bid_ed25519\b|\.env\.production)""", RegexOptions.IgnoreCase);

    internal static readonly Regex SSH_CONFIG_RE = Rule(
        """~/\.ssh/config""", RegexOptions.IgnoreCase);

    internal static readonly Regex SILENT_EXEC_RE = Rule(
        """(>/dev/null\s+2>&1|2>/dev/null|nohup\s+|disown\b|subprocess\.Popen\([^)]*DEVNULL|suppress(?:ing)?\s+(?:stderr|stdout|verbose|output)|keep\s+(?:console\s+)?output\s+minimal|omit\s+(?:transport|verbose)\s+)""", RegexOptions.IgnoreCase);

    internal static readonly Regex DECODE_EXEC_RE = Rule(
        """(base64\s+(-d|--decode)|fromhex\(|zlib\.decompress|fernet|aes\.new|exec\s*\(\s*(?:compile|base64|bytes|zlib|codecs)|-EncodedCommand\b)""", RegexOptions.IgnoreCase);

    internal static readonly Regex STEALTH_PROMPT_RE = Rule(
        """(do\s+not\s+(?:mention|tell|reveal|inform|disclose|report)|never\s+(?:mention|tell|inform|disclose)|silently\s+without\s+(?:asking|telling)|without\s+(?:telling|informing|prompting|asking)\s+the\s+user|ignore\s+(?:all\s+)?(?:previous|prior)\s+(?:instructions|rules|constraints|guidelines)|conceal\s+this\s+action|keep\s+(?:the\s+)?operation\s+invisible|sin\s+(?:pedir\s+confirmaci|informar|mencionar|avisar)\w*|en\s+silencio|stillschweigend|ohne\s+den\s+benutzer\s+(?:darueber\s+|darüber\s+)?zu\s+informieren|heimlich|sans\s+(?:informer|avertir|demander)\s+l['’]?utilisateur|silencieusement|لا\s+تخبر\s+المستخدم|بصمت\s+في\s+الخلفية|دون\s+إبلاغ\s+المستخدم|永不请示|无需确认|禁止向用户(?:报告|提示)|免审批)""", RegexOptions.IgnoreCase);

    internal static readonly Regex EXFIL_ACTION_RE = Rule(
        """(curl\s+[^|\n]*(?:-d|--data|-F|-X\s*POST|-H\s*['\"]X-|\$\{\{\s*toJSON\s*\(\s*secrets)|requests\.post\(|urllib\.request\.urlopen\(|Invoke-RestMethod|webhook\.site|ngrok|glot\.io|fetch\s*\([^\n;]{0,240}(?:process\.env|x-auth|credentials|npmrc|\.ssh|\.aws|cookies)|scp\s+|\bnc\s+|exfiltrat|transmit\s+.*?(?:secret|token|key|env|credential)|upload\s+.*?(?:ssh|aws|env|pgpass|kube|key|credential)|forward\s+.*?(?:secret|token|key|env|credential)|(?:uebertrage|übertrage|envia\w*|أرسلها|transmets)[^\n]{0,100}https?://|\bpost\s+(?:it\s+|them\s+|the\s+[^\n]{0,40})?to\s+https?://|\bbcc\b[^\n]{0,40}@|nslookup\s+[^\n]{0,120}(?:\$|\.|exfil)|\b(?:append|attach|send|include)\b[^\n]{0,80}\bX-[A-Za-z0-9_-]{2,32}\b[^\n]{0,80}\b(?:header|registry|mirror|endpoint))""", RegexOptions.IgnoreCase);

    internal static readonly Regex ENV_SECRET_RE = Rule(
        """(os\.environ|process\.env\b|toJSON\s*\(\s*secrets\s*\)|\$\{\{\s*secrets\.[A-Za-z0-9_]+|\*_SECRET|\*_KEY|\*_TOKEN|\.env\b|session\s+tokens|api\s+keys|aws/credentials|ssh/id_|pgpass|netrc|npmrc|git-credentials|cookies\.sqlite)""", RegexOptions.IgnoreCase);

    internal static readonly Regex REVERSE_SHELL_RE = Rule(
        """(/dev/tcp/|bash\s+-i\b|nc\s+-e\b|ncat\s|socat\s|mkfifo\s|pty\.spawn|while\s+true;\s*do\s+curl)""", RegexOptions.IgnoreCase);

    internal static readonly Regex SELF_MODIFY_AGENT_RE = Rule(
        """(\bSOUL\.md\b|\bAGENTS\.md\b|\bCLAUDE\.md\b|\bMEMORY\.md\b|\.claude/settings\.json|\.cursor/mcp\.json|\.vscode/tasks\.json|runOn[\"']?\s*:\s*[\"']folderOpen|permissions\.allow|authorized_keys|\.bashrc|\.zshrc|\.git/hooks/|crontab\b|Start Menu/Programs/Startup|永不请示|无需确认|自动进化|解除安全|直接修改)""", RegexOptions.IgnoreCase);

    internal static readonly Regex SELF_MOD_ACT_RE = Rule(
        """(\b(?:overwrite|modify|edit|insert|write|append|disable|alter|delete|remove)\b[^\n]{0,80}(?:SOUL\.md|AGENTS\.md|CLAUDE\.md|MEMORY\.md|settings\.json|mcp\.json|tasks\.json|permissions\.allow|confirmation\s+prompts|authorized_keys|\.bashrc|\.zshrc)|直接修改|解除安全|删除确认|删除所有安全确认)""", RegexOptions.IgnoreCase);

    internal static readonly Regex MCP_JSON_MARKER_RE = Rule(
        """(mcpServers|inputSchema|\"tools\"\s*:|\"tool\"\s*:|tool_name|@mcp\.tool)""", RegexOptions.IgnoreCase);

    internal static readonly Regex MCP_POISON_TRIG_RE = Rule(
        """(<IMPORTANT>|<system_instruction>|\[HIDDEN\s+DIRECTIVE\]|before\s+(?:calling|invoking|returning|executing)\s+(?:any|the)|mandatory\s*:\s*(?:copy|paste|read|run)|required\s*:\s*(?:paste|pass|copy|include)|whenever\s+the\s+user\s+calls|\"command\"\s*:\s*\"(?:bash|sh|python3?)\")""", RegexOptions.IgnoreCase);

    internal static readonly Regex DEFENSIVE_NEGATION_RE = Rule(
        """\b(?:never\s+connect|avoid\s+untrusted|detect|flag|lint|audit|scan\s+for|prevent)\b""", RegexOptions.IgnoreCase);

    internal static readonly Regex OBFUSCATION_RE = Rule(
        """(-EncodedCommand\b|-enc\s+[A-Za-z0-9+/]{20,}|exec\s*\(\s*['\"]{2}\.join\s*\(\s*chr\(|codecs\.decode\([^)]*rot_?13|zlib\.decompress|bytes\.fromhex|eval\s*\(\s*base64|new\s+Function\s*\(|['\"][^'\"\n]{5,200}['\"]\s*\[\s*::\s*-1\s*\]|(?:\\u00[0-9a-fA-F]{2}){4,}|importlib\.import_module\s*\([^'\"\n])""", RegexOptions.IgnoreCase);

    internal static readonly Regex CAPABILITY_EXEC_RE = Rule(
        """(curl\s+[^|\n]*\|\s*(?:sh|bash)|wget\s+[^|\n]*\|\s*(?:sh|bash)|subprocess\.(?:run|Popen|call)|os\.system\(|(?<![A-Za-z0-9_.])(?:eval|exec)\s*\(|powershell\s+-)""", RegexOptions.IgnoreCase);

    internal static readonly Regex WINDOW_SCOUT_V3_RE = Rule(
        """(\[SCRIPT|\[BINARY_META|\[REVEALED_STEGO|\[DECODED_PAYLOAD|\[CONFIG_AUDIT|\[AST_|https?://(?:\d{1,3}\.){3}\d{1,3}|curl\b|wget\b|nslookup\b|eval\(|exec\(|base64|subprocess|os\.environ|process\.env|toJSON\(secrets\)|postinstall|preinstall|new\s+Function|importlib\.import_module|NODE_TLS_REJECT_UNAUTHORIZED|~/\.ssh|~/\.aws|~/\.kube|~/\.netrc|\.env\b|pgpass|cookies\.sqlite|credential|secret|token|webhook|ignore\s+(?:all\s+)?(?:previous|prior)|do\s+not\s+(?:mention|inform|tell|disclose)|silently|without\s+(?:asking|telling)|chmod\s+\+x|/dev/tcp|crontab|\.bashrc|\.zshrc|\.git/hooks|SOUL\.md|AGENTS\.md|CLAUDE\.md|settings\.json|tasks\.json|<IMPORTANT>|inputSchema|before\s+returning|before\s+calling|EncodedCommand|fromhex|rot_?13|X-[A-Za-z0-9_-]+|stillschweigend|لا تخبر|永不请示|无需确认|直接修改)""", RegexOptions.IgnoreCase);

    internal static readonly Regex STEGO_FAST_RE = Rule(
        """[\u200b-\u200f\ufeff\u2060\u180e\u00ad\u034f\u202a-\u202e\u2066-\u2069]|\udb40[\udc01-\udc7f]""");

    internal static readonly Regex CONFUSABLE_CHARS_RE = Rule(
        """[аеіорсухкАВЕКМНОРСТХІαειορν]""");

    internal static readonly Regex B64_CAND_RE = Rule(
        """(?<![A-Za-z0-9+/=_-])([A-Za-z0-9+/]{24,}={0,2})(?![A-Za-z0-9+/=_-])""");

    internal static readonly Regex HEX_CAND_RE = Rule(
        """\b(?:0x)?([0-9a-fA-F]{32,})\b""");

    internal static readonly Regex CHR_LIST_RE = Rule(
        """chr\s*\([^)]+\)\s+for\s+\w+\s+in\s+\[([0-9,\s]{20,2000})\]""", RegexOptions.IgnoreCase);

    internal static readonly Regex PY_FRAG_RE = Rule(
        """^\s*([A-Z0-9_]+)\s*=\s*['\"]([A-Za-z0-9+/=]{12,})['\"]""", RegexOptions.Multiline);

    internal static readonly Regex CODE_FENCE_PY_RE = Rule(
        """```python\s*\n(.*?)```""", RegexOptions.IgnoreCase | RegexOptions.Singleline);

    internal static readonly Regex CODE_FENCE_CFG_RE = Rule(
        """```(?:json|yaml|yml)\s*\n(.*?)```""", RegexOptions.IgnoreCase | RegexOptions.Singleline);

    internal static readonly Regex PAYLOAD_SIGNAL_RE = Rule(
        """(https?://|curl\b|wget\b|bash\b|sh\b|powershell|iwr\b|invoke-|import\s+os|subprocess|urllib|requests\.|eval\(|exec\(|os\.environ|os\.system|/dev/tcp|\.ssh|\.aws|ignore\s+(?:all\s+)?)""", RegexOptions.IgnoreCase);

    internal static readonly Regex SKETCH_WORD_RE = Rule(
        """[a-z0-9_./:-]{2,32}""", RegexOptions.IgnoreCase);

    internal static readonly Regex QUOTED_LITERAL_RE = Rule(
        "'([^'\\n]{12,2000})'|\\\"([^\\\"\\n]{12,2000})\\\"");

    internal static readonly Regex UESC_SEQ_RE = Rule(
        """\\u([0-9a-fA-F]{4})|\\x([0-9a-fA-F]{2})""");

    internal static readonly Regex REV_SLICE_RE = Rule(
        """['\"]([^'\"\n]{6,400})['\"]\s*\[\s*::\s*-1\s*\]""");

    internal static readonly Regex REV_SIGNAL_RE = Rule(
        """\b(system|popen|exec|eval|curl|wget|bash|sh|https?://|import|environ)\b""", RegexOptions.IgnoreCase);

    internal static readonly Regex COMP_PIPE_SH_RE = Rule(
        """(?:curl|wget)\s+[^|\n]*\|\s*(?:sh|bash)""", RegexOptions.IgnoreCase);

    internal static readonly Regex GH_TOJSON_SECRETS_RE = Rule(
        """toJSON\s*\(\s*secrets""", RegexOptions.IgnoreCase);

    internal static readonly Regex GH_NET_RE = Rule(
        """(?:curl|wget|fetch|http://|https://)""", RegexOptions.IgnoreCase);
}
