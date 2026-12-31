// -----------------------------------------------------------------------
// <copyright file="PluginManifest.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json;
using System.Text.Unicode;

namespace Netclaw.AgentPlugins;

internal sealed record PluginManifest(
    PluginFormat Format,
    string Path,
    string Name,
    string? Version,
    IReadOnlyList<string> SkillRoots,
    IReadOnlyList<string> Warnings)
{
    private const string PortablePath = "plugin.json";
    private const string CodexPath = ".codex-plugin/plugin.json";
    private const string Schema10 = "https://agent-plugins.org/schemas/1.0.0/plugin.schema.json";
    private const string Schema11 = "https://agent-plugins.org/schemas/1.1.0/plugin.schema.json";

    public static PluginManifest Read(IReadOnlyDictionary<string, byte[]> files)
    {
        var portable = files.ContainsKey(PortablePath);
        var path = portable ? PortablePath : CodexPath;
        if (!files.TryGetValue(path, out var bytes))
            throw new InvalidDataException($"Expected a plugin manifest at {PortablePath} or {CodexPath}.");
        if (bytes.Length > 256 * 1024)
            throw new InvalidDataException("Plugin manifest exceeds 256 KiB.");
        if (!Utf8.IsValid(bytes))
            throw new InvalidDataException($"{path} must be UTF-8.");

        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions
            {
                AllowDuplicateProperties = false,
                MaxDepth = 32
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{path} must contain a JSON object.");

            var schema = portable ? StringField(root, "$schema") : null;
            if (portable && schema is not (Schema10 or Schema11))
                throw new InvalidDataException("Missing or unsupported plugin.json $schema.");

            var name = StringField(root, "name");
            if (name is null || !IsValidName(name, portable))
                throw new InvalidDataException($"Missing or invalid plugin name in {path}.");

            return new PluginManifest(
                portable ? PluginFormat.Portable : PluginFormat.Codex, path, name,
                StringField(root, "version"),
                portable ? ["skills"] : CodexSkillRoots(root),
                ValidateMetadata(root, schema));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // Parser errors can include untrusted property names or values.
            throw new InvalidDataException($"{path} must be valid JSON with unique properties and depth at most 32.");
        }
    }

    private static bool IsValidName(string name, bool portable) =>
        name.Length is >= 1 and <= 64 && name[0] is not ('-' or '.') && name[^1] is not ('-' or '.')
        && !name.Contains("--", StringComparison.Ordinal) && !name.Contains("..", StringComparison.Ordinal)
        && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-' || (portable && c == '.'));

    private static string? StringField(JsonElement root, string field)
    {
        if (!root.TryGetProperty(field, out var value))
            return null;
        if (value.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"The plugin manifest field '{field}' must be a string.");
        return value.GetString();
    }

    private static IReadOnlyList<string> CodexSkillRoots(JsonElement root)
    {
        var path = StringField(root, "skills");
        if (path is null)
            return ["skills"];

        if (path.StartsWith("./", StringComparison.Ordinal))
            path = path[2..];
        if (path.EndsWith('/'))
            path = path[..^1];
        if (path.AsSpan().ContainsAny("*?[]{}"))
            throw new InvalidDataException("The Codex skills directory cannot be a glob.");
        PluginPath.Validate(path);
        return path == "skills" ? ["skills"] : ["skills", path];
    }

    // JsonDocument defers decoding escaped Unicode until GetString is called.
    private static bool IsText(JsonElement value) =>
        value.ValueKind == JsonValueKind.String && value.GetString() is not null;

    private static List<string> ValidateMetadata(JsonElement root, string? schema)
    {
        var warnings = new List<string>();
        var unknown = 0;
        foreach (var field in root.EnumerateObject())
        {
            var value = field.Value;
            switch (field.Name)
            {
                case "name" or "version":
                case "$schema" when schema is not null:
                case "skills" when schema is null:
                    break;
                case "description" or "homepage" or "repository" or "license":
                case "displayName" or "privacyPolicyUrl" or "termsOfServiceUrl" when schema == Schema11:
                    if (!IsText(value))
                        throw new InvalidDataException($"The plugin manifest field '{field.Name}' must be a string.");
                    break;
                case "author":
                    if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Any(p =>
                        p.Name is not ("name" or "email" or "url") || !IsText(p.Value)))
                        throw new InvalidDataException("Invalid plugin author metadata.");
                    break;
                case "keywords":
                    if (value.ValueKind != JsonValueKind.Array
                        || value.EnumerateArray().Any(item => !IsText(item)))
                        throw new InvalidDataException("Plugin keywords must be an array of strings.");
                    break;
                case "extensions" when schema == Schema10:
                    // Keep NetClaw's non-fatal handling of malformed 1.0 extensions.
                    if (value.ValueKind != JsonValueKind.Object)
                        warnings.Add("Ignored invalid plugin extensions.");
                    break;
                case "extensions" when schema == Schema11:
                    if (value.ValueKind != JsonValueKind.Object
                        || value.EnumerateObject().Any(p => p.Value.ValueKind != JsonValueKind.Object))
                        throw new InvalidDataException("Plugin extensions must be an object of namespace objects.");
                    break;
                case "interface" when schema is null:
                    if (value.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException("The Codex interface must be an object.");
                    break;
                case "agents" or "apps" or "commands" or "entrypoint" or "hooks" or "installers" or "lsp"
                    or "lspServers" or "mcp" or "mcpServers" or "onboardingSkill" or "scripts" or "servers":
                    warnings.Add($"Ignored unsupported plugin component '{field.Name}'.");
                    break;
                default:
                    unknown++;
                    break;
            }
        }
        if (unknown > 0)
            warnings.Add(unknown == 1 ? "Ignored one unknown manifest field." : $"Ignored {unknown} unknown manifest fields.");
        return warnings;
    }
}
