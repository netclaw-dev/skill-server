// -----------------------------------------------------------------------
// <copyright file="UploadScanner.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Threading.RateLimiting;
using SkillGuard;

namespace SkillServer.Services;

internal readonly union UploadScan(ScanPassed, UploadScanFailure);
internal sealed record ScanPassed(SkillVerdict? Verdict);

public sealed class UploadScanner : IDisposable
{
    private readonly ISkillScanner? _scanner;
    private readonly bool _strict;
    internal string Mode => _scanner is null ? "Off" : _strict ? "Strict" : "Normal";
    private readonly ILogger<UploadScanner> _logger;
    private readonly ConcurrencyLimiter _gate = new(new ConcurrencyLimiterOptions
    {
        PermitLimit = 1,
        QueueLimit = 1,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst
    });

    private UploadScanner(ISkillScanner? scanner, bool strict, ILogger<UploadScanner> logger)
    {
        _scanner = scanner;
        _strict = strict;
        _logger = logger;
    }

    internal static UploadScanner Create(IServiceProvider services)
    {
        var mode = services.GetRequiredService<IConfiguration>()["SkillServer:SkillGuard:Mode"]?.ToUpperInvariant();
        var logger = services.GetRequiredService<ILogger<UploadScanner>>();
        return mode switch
        {
            null or "OFF" => new UploadScanner(null, false, logger),
            "NORMAL" or "STRICT" => new UploadScanner(services.GetRequiredService<ISkillScanner>(), mode == "STRICT", logger),
            _ => throw new InvalidOperationException("SkillServer:SkillGuard:Mode must be Off, Normal or Strict.")
        };
    }

    internal async ValueTask<UploadScan> ScanAsync(
        string markdown, IReadOnlyList<SkillArchiveResource> resources, CancellationToken ct)
    {
        if (_scanner is null)
            return new ScanPassed(null);

        using var lease = await _gate.AcquireAsync(1, ct);
        if (!lease.IsAcquired)
        {
            _logger.LogWarning("SkillGuard scan queue is full");
            return new ScanUnavailable();
        }

        var files = resources.Select(r => new SkillResource(r.Path.Value, r.Content)).ToArray();
        SkillVerdict verdict;
        try
        {
            verdict = _scanner.Scan(markdown, files);
        }
        catch (SkillInputTooLargeException)
        {
            return new UploadTooLarge();
        }
        catch (Exception)
        {
            ct.ThrowIfCancellationRequested();
            _logger.LogWarning("SkillGuard scan failed");
            return new ScanUnavailable();
        }

        ct.ThrowIfCancellationRequested();
        if (verdict == SkillVerdict.Benign)
            return new ScanPassed(verdict);

        if (verdict == SkillVerdict.Suspicious && !_strict)
        {
            _logger.LogWarning("SkillGuard flagged the upload as suspicious, allowing it in Normal mode");
            return new ScanPassed(verdict);
        }

        if (verdict is SkillVerdict.Suspicious or SkillVerdict.Malicious)
        {
            _logger.LogWarning("SkillGuard blocked an upload with verdict {Verdict}", verdict);
            return new UploadBlocked(verdict);
        }

        _logger.LogWarning("SkillGuard returned an unknown verdict");
        return new ScanUnavailable();
    }

    public void Dispose() => _gate.Dispose();
}
