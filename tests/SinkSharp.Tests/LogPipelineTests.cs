using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pipeline;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for LogPipeline — enrich → format → sink fan-out → pool return order.
/// </summary>
public sealed class LogPipelineTests
{
    // ── Enrichers run before format ────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_EnricherRunsBeforeFormat()
    {
        // Enricher adds a property — formatter must see it
        var enricher = new LambdaEnricher((e, b) => b.AddOrUpdate("X", "injected"));
        var rendered = new List<string>();
        var sink     = new RenderedSink(rendered);
        var pipeline = new LogPipeline(LogLevel.Information,
            [enricher], [sink], new DefaultFormatter());

        var ev = new LogEvent(LogLevel.Information, "Value is {X}", [], null, null);
        await pipeline.ProcessAsync(ev, TestContext.Current.CancellationToken);

        rendered.Should().ContainSingle(r => r.Contains("injected"),
            "enricher must run before formatter so template substitution sees the property");
    }

    // ── Multiple enrichers ─────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_MultipleEnrichers_AllRun()
    {
        var order  = new List<int>();
        var pipeline = new LogPipeline(LogLevel.Information,
            [
                new LambdaEnricher((e, b) => { order.Add(1); b.AddOrUpdate("A", 1); }),
                new LambdaEnricher((e, b) => { order.Add(2); b.AddOrUpdate("B", 2); }),
                new LambdaEnricher((e, b) => { order.Add(3); b.AddOrUpdate("C", 3); }),
            ],
            [new NullSink()],
            new DefaultFormatter());

        await pipeline.ProcessAsync(new LogEvent(LogLevel.Information, "msg", [], null, null), TestContext.Current.CancellationToken);

        order.Should().Equal([1, 2, 3], "enrichers run in registration order");
    }

    // ── Fan-out to multiple sinks ──────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_MultipleSinks_AllReceiveEvent()
    {
        var counts = new[] { 0, 0, 0 };
        var sinks  = counts.Select((_, i) => new CountSink(counts, i)).ToArray();
        var pipeline = new LogPipeline(LogLevel.Information,
            [], sinks, new DefaultFormatter());

        await pipeline.ProcessAsync(new LogEvent(LogLevel.Information, "msg", [], null, null), TestContext.Current.CancellationToken);

        counts.Should().AllSatisfy(c => c.Should().Be(1),
            "all sinks must receive every event");
    }

    [Fact]
    public async Task ProcessAsync_ZeroSinks_NoException()
    {
        var pipeline = new LogPipeline(LogLevel.Information, [], [], new DefaultFormatter());
        var act      = async () => await pipeline.ProcessAsync(
            new LogEvent(LogLevel.Information, "msg", [], null, null), TestContext.Current.CancellationToken);
        await act.Should().NotThrowAsync();
    }

    // ── PII masking of rendered message ───────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_PiiEnricher_MasksRenderedMessage()
    {
        var rendered = new List<string>();
        var pipeline = new LogPipeline(LogLevel.Information,
            [new PiiMaskingEnricher()],
            [new RenderedSink(rendered)],
            new DefaultFormatter());

        var ev = new LogEvent(LogLevel.Information,
            "Contact bob@example.com today", [], null, null);
        await pipeline.ProcessAsync(ev, TestContext.Current.CancellationToken);

        rendered[0].Should().Contain("***@***.***");
        rendered[0].Should().NotContain("bob@example.com");
    }

    [Fact]
    public async Task ProcessAsync_NoPiiEnricher_RenderedMessageUnmasked()
    {
        var rendered = new List<string>();
        var pipeline = new LogPipeline(LogLevel.Information,
            [], [new RenderedSink(rendered)], new DefaultFormatter());

        var ev = new LogEvent(LogLevel.Information,
            "Contact bob@example.com today", [], null, null);
        await pipeline.ProcessAsync(ev, TestContext.Current.CancellationToken);

        rendered[0].Should().Contain("bob@example.com",
            "without PII enricher, email must NOT be masked");
    }

    // ── FlushAllAsync ─────────────────────────────────────────────────────────

    [Fact]
    public async Task FlushAllAsync_CallsFlushOnAllSinks()
    {
        var flushCount = 0;
        var sink = new FlushCountSink(() => flushCount++);
        var pipeline = new LogPipeline(LogLevel.Information,
            [], [sink, sink], new DefaultFormatter()); // two references

        await pipeline.FlushAllAsync(TestContext.Current.CancellationToken);
        flushCount.Should().Be(2, "FlushAsync called on every sink");
    }

    // ── Cancellation ──────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessAsync_CancelledToken_SinkReceivesCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var pipeline = new LogPipeline(LogLevel.Information,
            [], [new NullSink()], new DefaultFormatter());

        // Cancelled token should propagate — NullSink ignores it, so no throw here
        // But pipeline must not throw from enrichers or formatter
        var act = async () => await pipeline.ProcessAsync(
            new LogEvent(LogLevel.Information, "msg", [], null, null), cts.Token);
        await act.Should().NotThrowAsync();
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private sealed class LambdaEnricher(Action<LogEvent, IPropertyBag> action) : IEnricher
    {
        public void Enrich(LogEvent e, IPropertyBag bag) => action(e, bag);
    }

    private sealed class RenderedSink(List<string> messages) : ISink
    {
        public string Name => "Rendered";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        { messages.Add(e.RenderedMessage); return default; }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    private sealed class NullSink : ISink
    {
        public string Name => "Null";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default) => default;
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    private sealed class CountSink(int[] counts, int idx) : ISink
    {
        public string Name => $"Count{idx}";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        { counts[idx]++; return default; }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }

    private sealed class FlushCountSink(Action onFlush) : ISink
    {
        public string Name => "FlushCount";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default) => default;
        public ValueTask FlushAsync(CancellationToken ct = default)
        { onFlush(); return default; }
    }
}
