using Serilog;
using BenchmarkDotNet.Attributes;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Benchmarks;

/// <summary>
/// Measures allocation per call — the v0.2 headline improvement.
/// Compare: SinkSharp (template cached) vs Serilog.
/// Watch the Allocated column — that's what matters here.
/// </summary>
[MemoryDiagnoser]
[Config(typeof(BenchmarkConfig))]
public class AllocationEliminationBenchmark
{
    private ISinkSharpLogger _noPropsLogger = null!;
    private ISinkSharpLogger _onePropsLogger = null!;
    private ISinkSharpLogger _threePropsLogger = null!;
    private Serilog.ILogger  _serilogLogger = null!;
    private string           _serilogLogPath = null!;

    [GlobalSetup]
    public void Setup()
    {
        var nullSink = new NullSink();

        _noPropsLogger = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(nullSink)
            .BuildLogger("Bench.NoProps");

        _onePropsLogger = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(nullSink)
            .BuildLogger("Bench.OneProps");

        _threePropsLogger = SinkSharpBuilder.Create()
            .MinimumLevel(LogLevel.Information)
            .WriteTo(nullSink)
            .BuildLogger("Bench.ThreeProps");

        _serilogLogPath = Path.Combine(
            Path.GetTempPath(), $"serilog-alloc-{Guid.NewGuid():N}.log");
        _serilogLogger = new Serilog.LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(_serilogLogPath, buffered: true,
                flushToDiskInterval: TimeSpan.FromSeconds(60))
            .CreateLogger();
    }

    [GlobalCleanup]
    public void Cleanup() => (_serilogLogger as IDisposable)?.Dispose();

    // ── SinkSharp ──────────────────────────────────────────────────────────

    [Benchmark(Description = "SinkSharp — 0 properties")]
    public void SinkSharp_NoProps()
        => _noPropsLogger.Log(LogLevel.Information, "Application started");

    [Benchmark(Description = "SinkSharp — 1 property")]
    public void SinkSharp_OneProps()
        => _onePropsLogger.Log(LogLevel.Information, "Request {RequestId} received", "req-001");

    [Benchmark(Description = "SinkSharp — 3 properties")]
    public void SinkSharp_ThreeProps()
        => _threePropsLogger.Log(LogLevel.Information,
            "Order {OrderId} placed by {UserId} for {Amount}",
            "ord-999", "usr-42", 149.99m);

    // ── Serilog comparison ─────────────────────────────────────────────────

    [Benchmark(Description = "Serilog — 0 properties", Baseline = true)]
    public void Serilog_NoProps()
        => _serilogLogger.Information("Application started");

    [Benchmark(Description = "Serilog — 1 property")]
    public void Serilog_OneProps()
        => _serilogLogger.Information("Request {RequestId} received", "req-001");

    [Benchmark(Description = "Serilog — 3 properties")]
    public void Serilog_ThreeProps()
        => _serilogLogger.Information(
            "Order {OrderId} placed by {UserId} for {Amount}",
            "ord-999", "usr-42", 149.99m);
}
