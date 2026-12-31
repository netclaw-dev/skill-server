// -----------------------------------------------------------------------
// <copyright file="SkillGuardScanner.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
// Adapted from SkillGuard scanner.py (Apache-2.0). See THIRD-PARTY-NOTICES.md.
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;

namespace SkillGuard;

public enum SkillVerdict { Benign = 1, Suspicious, Malicious }

public sealed record SkillResource(string Path, ReadOnlyMemory<byte> Content);

public interface ISkillScanner
{
    SkillVerdict Scan(string markdown, IReadOnlyList<SkillResource>? resources = null);
}

/// <summary>
/// In-process CPU inference using the bundled SkillGuard Fast model. An exception means the submission could not be assessed.
/// </summary>
public sealed class SkillGuardScanner : ISkillScanner, IDisposable
{
    private static readonly string[] Inputs =
        ["input_ids", "attention_mask", "section_ids", "chunk_pos", "chunk_roles", "static_feats", "lex_sketch"];
    private static readonly string[] Outputs = ["verdict_logits"];
    private readonly SkillTokenizer _tokenizer;
    private readonly float[] _mean, _std, _bias;
    private readonly float _temperature;
    private readonly InferenceSession _session;

    public SkillGuardScanner() : this(Path.Combine(AppContext.BaseDirectory, "skillguard")) { }

    internal SkillGuardScanner(string modelDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelDirectory);
        using var manifest = JsonDocument.Parse(SkillGuardModel.Manifest.Load(modelDirectory));
        _mean = ReadVector("feat_mean");
        _std = ReadVector("feat_std");
        _bias = ReadVector("verdict_bias");
        _temperature = manifest.RootElement.GetProperty("temperature").GetSingle();
        _tokenizer = new SkillTokenizer(SkillGuardModel.Tokenizer.Load(modelDirectory));
        var model = SkillGuardModel.Weights.Load(modelDirectory);
        using var options = new SessionOptions { IntraOpNumThreads = 4, InterOpNumThreads = 1 };
        _session = new InferenceSession(model, options);

        float[] ReadVector(string name) => manifest.RootElement.GetProperty(name).EnumerateArray()
            .Select(x => x.GetSingle()).ToArray();
    }

    public SkillVerdict Scan(string markdown, IReadOnlyList<SkillResource>? resources = null)
    {
        var (batch, features, sketch) = Encode(markdown, resources ?? []);
        long[] tokenShape = [1, batch.Chunks, batch.Length];
        long[] chunkShape = [1, batch.Chunks];
        using var ids = OrtValue.CreateTensorValueFromMemory(batch.Ids, tokenShape);
        using var mask = OrtValue.CreateTensorValueFromMemory(batch.Mask, tokenShape);
        using var sections = OrtValue.CreateTensorValueFromMemory(batch.Sections, tokenShape);
        using var positions = OrtValue.CreateTensorValueFromMemory(batch.Positions, chunkShape);
        using var roles = OrtValue.CreateTensorValueFromMemory(batch.Roles, chunkShape);
        using var signals = OrtValue.CreateTensorValueFromMemory(features, [1, features.Length]);
        using var lexical = OrtValue.CreateTensorValueFromMemory(sketch, [1, sketch.Length]);
        using var run = new RunOptions();
        using var output = _session.Run(run, Inputs, new[] { ids, mask, sections, positions, roles, signals, lexical },
            Outputs);
        var logits = output.Single().GetTensorDataAsSpan<float>();
        if (logits.Length != 3)
            throw new InvalidDataException("Unexpected SkillGuard verdict shape.");

        // Softmax preserves the order of the calibrated logits.
        var benign = logits[0] / _temperature + _bias[0];
        var suspicious = logits[1] / _temperature + _bias[1];
        var malicious = logits[2] / _temperature + _bias[2];
        if (!float.IsFinite(benign) || !float.IsFinite(suspicious) || !float.IsFinite(malicious))
            throw new InvalidDataException("Invalid SkillGuard verdict.");
        return benign >= suspicious && benign >= malicious ? SkillVerdict.Benign :
            suspicious >= malicious ? SkillVerdict.Suspicious : SkillVerdict.Malicious;
    }

    internal (TokenBatch Batch, float[] Features, float[] Sketch) Encode(
        string markdown, IReadOnlyList<SkillResource> resources)
    {
        var input = SkillFeatures.Extract(markdown, resources);
        for (var i = 0; i < input.Values.Length; i++)
            input.Values[i] = (input.Values[i] - _mean[i]) / _std[i];
        return (_tokenizer.Encode(input.Serialized), input.Values, LexicalSketch.Compute(input.LexicalText));
    }

    public void Dispose() => _session.Dispose();
}
