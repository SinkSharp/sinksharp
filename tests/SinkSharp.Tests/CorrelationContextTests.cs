using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Enrichers;
using SinkSharp.Core.Pipeline;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for CorrelationContext and CorrelationIdEnricher.
/// Critical: correlation ID must be captured on the caller thread.
/// The drainer thread cannot see AsyncLocal values.
/// </summary>
public sealed class CorrelationContextTests
{
    [Fact]
    public void Current_NotSet_IsNull()
    {
        // Run in a fresh thread to avoid pollution from other tests
        string? result = null;
        var t = new Thread(() => result = CorrelationContext.Current);
        t.Start(); t.Join();
        result.Should().BeNull();
    }

    [Fact]
    public void Use_SetsAndRestoresCurrent()
    {
        // Must use isolated thread to avoid leaking into other tests
        string? during  = null;
        string? after   = null;

        var t = new Thread(() =>
        {
            using (CorrelationContext.Use("req-abc"))
                during = CorrelationContext.Current;
            after = CorrelationContext.Current;
        });
        t.Start(); t.Join();

        during.Should().Be("req-abc");
        after.Should().BeNull("Use() should restore the previous value on dispose");
    }

    [Fact]
    public void Use_Nested_RestoresOuter()
    {
        string? inner = null;
        string? outer = null;

        var t = new Thread(() =>
        {
            using (CorrelationContext.Use("outer-id"))
            {
                using (CorrelationContext.Use("inner-id"))
                    inner = CorrelationContext.Current;
                outer = CorrelationContext.Current;
            }
        });
        t.Start(); t.Join();

        inner.Should().Be("inner-id");
        outer.Should().Be("outer-id", "outer context should be restored after inner disposes");
    }

    [Fact]
    public void AsyncLocal_InvisibleOnDifferentThread()
    {
        // This is the CRITICAL test — the drainer thread must not see the caller's AsyncLocal
        string? callerValue  = null;
        string? drainerValue = "NOT_NULL"; // start with a value to catch if it leaks

        var ready = new ManualResetEventSlim();
        var done  = new ManualResetEventSlim();

        var callerThread = new Thread(() =>
        {
            CorrelationContext.Current = "caller-corr-id";
            callerValue = CorrelationContext.Current;
            ready.Set();
            done.Wait();
        });

        var drainerThread = new Thread(() =>
        {
            ready.Wait();
            drainerValue = CorrelationContext.Current;
            done.Set();
        });

        callerThread.Start();
        drainerThread.Start();
        callerThread.Join();
        drainerThread.Join();

        callerValue.Should().Be("caller-corr-id");
        drainerValue.Should().BeNull(
            "drainer thread must not inherit AsyncLocal from caller — " +
            "this is why CorrelationId is captured in BuildEvent() on the caller thread");
    }

    [Fact]
    public void CorrelationIdEnricher_AddsId_WhenSet()
    {
        var enricher = new CorrelationIdEnricher();
        var ev  = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var bag = new TestPropertyBag(ev);

        var t = new Thread(() =>
        {
            CorrelationContext.Current = "enrich-test-id";
            enricher.Enrich(ev, bag);
        });
        t.Start(); t.Join();

        ev.Properties.Should().ContainKey("CorrelationId");
        ev.Properties["CorrelationId"].Should().Be("enrich-test-id");
    }

    [Fact]
    public void CorrelationIdEnricher_DoesNotAdd_WhenNotSet()
    {
        var enricher = new CorrelationIdEnricher();
        var ev  = new LogEvent(LogLevel.Information, "msg", [], null, null);
        var bag = new TestPropertyBag(ev);

        var t = new Thread(() =>
        {
            // Explicitly null — no correlation ID in context
            CorrelationContext.Current = null;
            enricher.Enrich(ev, bag);
        });
        t.Start(); t.Join();

        ev.Properties.Should().NotContainKey("CorrelationId",
            "no random Guid should be generated — only propagate explicitly set IDs");
    }

    [Fact]
    public void Logger_CapturesCorrelationId_OnCallerThread()
    {
        // Integration test: logger captures CorrelationId in BuildEvent() before enqueue
        var captured = new List<LogEvent>();
        var sink = new CaptureSink(captured);
        var pipeline = new LogPipeline(LogLevel.Information, [], [sink], new DefaultFormatter());
        var queue  = new AsyncLogQueueWrapper(pipeline);
        var logger = new SinkSharpLogger("Test", queue.Queue, LogLevel.Information);

        CorrelationContext.Current = "integration-corr";
        logger.Log(LogLevel.Information, "test message");

        // Give drainer time to process
        Thread.Sleep(200);

        captured.Should().NotBeEmpty();
        captured[0].Properties.Should().ContainKey("CorrelationId");
        captured[0].Properties["CorrelationId"].Should().Be("integration-corr");

        CorrelationContext.Current = null; // cleanup
        queue.Dispose();
    }

    [Fact]
    public void Logger_CapturesActivityTraceId_OnCallerThread_EvenAfterActivityEnds()
    {
        // (2026-12-04) Same shape as Logger_CapturesCorrelationId_OnCallerThread above, for
        // Activity.Current — which had never been captured this way at all. Sinks
        // (KafkaLogSink, SinkSharp.Sinks.OpenTelemetry's OtlpLogRecordBuilder) used to each read
        // Activity.Current for themselves, on the drainer thread, after the real-world
        // `using (activitySource.StartActivity(...))` scope had already disposed — so
        // Activity.Current was always null there, trace.id/span.id were always omitted, and
        // nothing ever threw or logged an error to say so. This test proves the fix: the Activity
        // is started and disposed entirely before Log() is even called, on the caller thread —
        // and the captured ids still make it onto the event the drainer thread sees.
        using var source = new System.Diagnostics.ActivitySource(
            "SinkSharp.Tests.CorrelationContextTests.ActivityCapture");
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _)
                => System.Diagnostics.ActivitySamplingResult.AllData,
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        var captured = new List<LogEvent>();
        var sink = new CaptureSink(captured);
        var pipeline = new LogPipeline(LogLevel.Information, [], [sink], new DefaultFormatter());
        var queue  = new AsyncLogQueueWrapper(pipeline);
        var logger = new SinkSharpLogger("Test", queue.Queue, LogLevel.Information);

        string traceId, spanId;
        using (var activity = source.StartActivity("caller-operation"))
        {
            activity.Should().NotBeNull("the listener above should force an Activity to actually start");
            traceId = activity!.TraceId.ToString();
            spanId  = activity.SpanId.ToString();
            logger.Log(LogLevel.Information, "test message");
        } // Activity has disposed — Activity.Current is back to null on THIS thread now, before
          // the drainer thread has necessarily even picked the event up.

        // Give drainer time to process
        Thread.Sleep(200);

        captured.Should().NotBeEmpty();
        captured[0].Properties.Should().ContainKey("trace.id");
        captured[0].Properties.Should().ContainKey("span.id");
        captured[0].Properties["trace.id"].Should().Be(traceId);
        captured[0].Properties["span.id"].Should().Be(spanId);
        captured[0].TraceId.Should().Be(traceId);
        captured[0].SpanId.Should().Be(spanId);

        queue.Dispose();
    }

    private sealed class CaptureSink(List<LogEvent> captured) : SinkSharp.Core.Abstractions.ISink
    {
        public string Name => "Capture";
        public ValueTask EmitAsync(LogEvent e, CancellationToken ct = default)
        {
            var snapshot = new LogEvent(e.Level, e.MessageTemplate, [], e.Exception, e.Category);
            foreach (var kv in e.Properties) snapshot.Properties[kv.Key] = kv.Value;
            captured.Add(snapshot);
            return default;
        }
        public ValueTask FlushAsync(CancellationToken ct = default) => default;
    }
}
