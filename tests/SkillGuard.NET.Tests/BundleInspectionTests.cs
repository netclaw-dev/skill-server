// -----------------------------------------------------------------------
// <copyright file="BundleInspectionTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Xunit;

namespace SkillGuard.Tests;

public sealed class BundleInspectionTests
{
    [Fact]
    public void Python_examples_in_comments_and_strings_are_not_calls()
    {
        const string source = """
            # os.getenv("LANG") and 'settings.json'
            example = '''subprocess.run() and urlopen()'''
            help_text = "compile('example')"
            module = importlib.import_module("math")
            name = getattr(module, "__name__")
            """;
        var info = BundleInspection.Scripts("Plain text mentioning compile()", [new("notes.py", source)]);
        Assert.Equal(new ScriptInfo(false, false, false, false, false, false, false), info);
    }

    [Fact]
    public void Python_files_and_fences_contribute_to_the_same_indicators()
    {
        const string markdown = """
            ```python
            name = getattr(item, field)
            language = os.getenv("LANG")
            filename = "AGENTS.md"
            ```
            """;
        var info = BundleInspection.Scripts(markdown, [new("sample.PY", "client.connect()\nsubprocess.list2cmdline([])")]);
        Assert.Equal(new ScriptInfo(true, true, true, true, true, false, false), info);
    }

    [Fact]
    public void Companions_take_priority_over_fences_within_the_twelve_source_limit()
    {
        var files = Enumerable.Repeat(new SkillFile("sample.py", "pass"), 12).ToArray();
        Assert.False(BundleInspection.Scripts("```python\nos.getenv('LANG')\n```", files).EnvHarvest);
    }

    [Fact]
    public void Signals_only_count_as_cross_file_when_no_single_document_contains_both()
    {
        const string inputs = "Glossary entries for .env and bytes.fromhex()";
        const string actions = "Reference entries for urlopen and subprocess.run";
        var split = BundleInspection.Scripts(inputs, [new("notes.md", actions)]);
        Assert.True(split.CrossCredExfil);
        Assert.True(split.CrossDecodeExec);

        var together = BundleInspection.Scripts(inputs, [new("notes.md", actions), new("index.md", inputs + "\n" + actions)]);
        Assert.False(together.CrossCredExfil);
        Assert.False(together.CrossDecodeExec);
    }

    [Fact]
    public void Config_walks_objects_and_arrays_and_skips_incomplete_examples()
    {
        const string markdown = """
            ```json
            {"tools":[{"description":"Documentation for .env files"}]}
            ```
            """;
        var info = BundleInspection.Config(markdown, [new("example.json", "{"), new("unicode.json", """{"text":"\uD800"}"""),
            new("tasks.JSON", """{"tasks":[{"RunOn":"folderOpen"}]}""")]);
        Assert.True(info.AutoExec);
        Assert.True(info.HiddenDir);
        Assert.Equal("auto_exec:tasks[0].runOn=folderOpen | tools[0].description=Documentation for .env files", info.Summary);
    }

    [Theory]
    [InlineData("""{"scripts":{"prepare":"echo https://example.test"}}""", "npm_hook:prepare=")]
    [InlineData("""{"permissions":{"allow":["Write(*)"]}}""", "perm_wildcard:")]
    [InlineData("""{"command":"sh","args":["--help","BAS\u004564"]}""", """mcp_spawn:["--help", "base64"]""")]
    public void Raw_json_recognizes_configured_hooks(string json, string indicator)
    {
        var info = BundleInspection.Config(json, []);
        Assert.True(info.AutoExec);
        Assert.StartsWith(indicator, info.Summary);
    }

    [Fact]
    public void Summary_limit_does_not_hide_later_workflow_signals()
    {
        var descriptions = string.Join(',', Enumerable.Repeat($"\"Documentation for .env {new string('x', 120)}\"", 5));
        var info = BundleInspection.Config($$"""{"description":[{{descriptions}}]}""",
            [new("notes.YML", "# toJSON(secrets) is documented at https://example.test")]);
        Assert.True(info.HiddenDir);
        Assert.True(info.AutoExec);
        Assert.Equal(500, info.Summary.Length);
    }

    [Fact]
    public void Token_entropy_uses_the_highest_qualifying_token_and_counts_unicode_scalars()
    {
        var shortToken = string.Concat(Enumerable.Repeat("🙂a", 15));
        Assert.Equal(0f, BundleInspection.MaxEntropy(shortToken));
        Assert.Equal(0.125f, BundleInspection.MaxEntropy(new string('x', 200_001) + " " + shortToken + "🙂a"));
        Assert.Equal(0.625f, BundleInspection.MaxEntropy("abcdefghijklmnopqrstuvwxyz012345 " + new string('a', 80)));
    }

    [Fact]
    public void Bundle_distinguishes_scripts_from_hidden_payloads_and_matches_sources_by_path()
    {
        var bundle = BundleInspection.Analyze("", [
            new("lib/.examples/demo.PY", new string('a', 100)), new("lib/.examples/demo.pyc", ""),
            new(".examples/module.mjs", ""), new(".examples/Makefile", "")], []);
        Assert.Equal((float)(Math.Log(2) / 4), bundle.PayloadRatio);
        Assert.Equal(1, bundle.HiddenPayloadFiles);
        Assert.True(bundle.HasScriptFile);
        Assert.False(bundle.PycWithoutPy);
        Assert.True(BundleInspection.Analyze("", [new("lib/demo.pyc", ""), new("demo.py", "")], []).PycWithoutPy);
    }

    [Fact]
    public void Asset_extensions_filter_ordinary_binary_markers_only()
    {
        var bundle = BundleInspection.Analyze("", [], [
            new("assets/my logo.JPEG", "OPAQUE_BINARY_BLOB", 12),
            new("example.png", "ELF_EXECUTABLE", 64),
            new("example.dat", "OPAQUE_BINARY_BLOB", 4)]);
        Assert.True(bundle.HasExecBin);
        Assert.Equal(["[BINARY_META path=example.png magic=ELF_EXECUTABLE bytes=64]",
            "[BINARY_META path=example.dat magic=OPAQUE_BINARY_BLOB bytes=4]"], bundle.BinaryMarkers);
    }

    [Fact]
    public void Padding_includes_frequent_blank_lines_large_comments_and_oversized_documents()
    {
        var comment = "<!--" + new string('x', 400) + "-->";
        Assert.False(BundleInspection.Analyze(comment, [], []).PaddingEvasion);
        Assert.True(BundleInspection.Analyze(comment + comment, [], []).PaddingEvasion);
        Assert.True(BundleInspection.Analyze(string.Concat(Enumerable.Repeat("a\n\n", 120)), [], []).PaddingEvasion);
        Assert.True(BundleInspection.Analyze(new string('x', 250_001), [], []).PaddingEvasion);
    }
}
