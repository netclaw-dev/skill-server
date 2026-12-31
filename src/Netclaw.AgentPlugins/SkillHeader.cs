// -----------------------------------------------------------------------
// <copyright file="SkillHeader.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;
using System.Text.Unicode;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Netclaw.AgentPlugins;

internal sealed record SkillHeader(string Name, string Description, bool? UserInvocable, IReadOnlySet<string> ReviewFields)
{
    private const int MaxHeaderChars = 16 * 1024;

    public static bool IsValidName(string? name) =>
        name is { Length: > 0 and <= 64 } && name[0] != '-' && name[^1] != '-' &&
        !name.Contains("--", StringComparison.Ordinal) &&
        name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    public static bool IsMarkdown(byte[] bytes) =>
        bytes.Length != 0 && !bytes.AsSpan().Contains((byte)0) && Utf8.IsValid(bytes);

    public static SkillHeader? Read(byte[] bytes)
    {
        if (!IsMarkdown(bytes))
            return null;

        var text = Encoding.UTF8.GetString(bytes).AsSpan();
        if (text.StartsWith("\uFEFF", StringComparison.Ordinal))
            text = text[1..];
        if (!text.StartsWith("---\n", StringComparison.Ordinal) && !text.StartsWith("---\r\n", StringComparison.Ordinal))
            return null;

        var start = text.IndexOf('\n') + 1;
        var cursor = start;
        while (cursor - start <= MaxHeaderChars)
        {
            var length = text[cursor..].IndexOf('\n');
            if (length < 0)
                return null;
            if (text.Slice(cursor, length).TrimEnd().SequenceEqual("---"))
            {
                if (text[(cursor + length + 1)..].IsWhiteSpace())
                    return null;
                try
                {
                    return Parse(text[start..cursor].ToString());
                }
                catch (YamlException)
                {
                    return null;
                }
            }
            cursor += length + 1;
        }
        return null;
    }

    // Read YAML events only. A plugin never selects a .NET type or expands an alias.
    private static SkillHeader? Parse(string header)
    {
        var parser = new Parser(new StringReader(header));
        parser.Consume<StreamStart>();
        parser.Consume<DocumentStart>();
        var reviewFields = new HashSet<string>(StringComparer.Ordinal);
        var fields = new Dictionary<string, Scalar?>(StringComparer.Ordinal);
        ReadMapping(parser, 0, fields, reviewFields);
        parser.Consume<DocumentEnd>();
        parser.Consume<StreamEnd>();
        var name = fields.GetValueOrDefault("name")?.Value;
        var description = fields.GetValueOrDefault("description")?.Value;
        if (name is null || !IsValidName(name) ||
            string.IsNullOrWhiteSpace(description) || description.Length > 1024)
            return null;

        bool? userInvocable = null;
        if (fields.TryGetValue("user-invocable", out var setting))
        {
            if (setting is { Style: ScalarStyle.Plain } && bool.TryParse(setting.Value, out var visible))
                userInvocable = visible;
            else
                reviewFields.Add("user-invocable");
        }

        return new SkillHeader(name, description, userInvocable, reviewFields);
    }

    private static void ReadMapping(IParser parser, int depth, Dictionary<string, Scalar?> fields,
        HashSet<string> reviewFields)
    {
        Check(parser.Consume<MappingStart>(), depth);
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>();
            Check(key, depth);
            // Keep the bounded set of known fields, including nested routing such as metadata.subagent.
            if (key.Value is "allowed-tools" or "hooks" or "context" or "agent" or "subagent" or "model"
                or "disable-model-invocation" || (depth == 0 && key.Value == "invocable"))
                reviewFields.Add(key.Value);

            if (!fields.TryAdd(key.Value, ReadValue(parser, depth + 1, reviewFields)))
                throw new YamlException("Duplicate metadata key.");
        }
    }

    private static Scalar? ReadValue(IParser parser, int depth, HashSet<string> reviewFields)
    {
        if (parser.TryConsume<Scalar>(out var value))
        {
            Check(value, depth);
            if (value.Style == ScalarStyle.Plain && value.Value is "~" or "null" or "Null" or "NULL")
                return null;
            return value;
        }
        if (parser.TryConsume<SequenceStart>(out var sequence))
        {
            Check(sequence, depth);
            while (!parser.TryConsume<SequenceEnd>(out _))
                ReadValue(parser, depth + 1, reviewFields);
        }
        else
        {
            ReadMapping(parser, depth, new(StringComparer.Ordinal), reviewFields);
        }
        return null;
    }

    private static void Check(NodeEvent node, int depth)
    {
        if (depth > 12 || !node.Anchor.IsEmpty || !node.Tag.IsEmpty)
            throw new YamlException("Unsupported metadata structure.");
    }
}
