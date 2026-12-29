using Azure;
using Azure.Monitor.Ingestion;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using SinkSharp.Core;
using SinkSharp.Sinks.AzureMonitor;
using Xunit;

namespace SinkSharp.Tests;

// Requires a `<PackageReference Include="Moq" Version="4.20.72" />` (or current) added to
// SinkSharp.Tests.csproj, and a `<ProjectReference Include="..\..\src\SinkSharp.Sinks.AzureMonitor\SinkSharp.Sinks.AzureMonitor.csproj" />`
// alongside the project's other sink references — this is a new package, so it isn't wired into
// the test project, the .sln, or publish.yml/ci.yml yet (same one-time wiring Kafka needed when
// it was added).
//
// LogsIngestionClient supports this directly: every Azure SDK track-2 client ships a protected
// parameterless constructor and virtual public methods specifically so it can be mocked without a
// live service — no wrapper interface needed around it here.
public sealed class AzureMonitorSinkTests
{
    private static LogEvent ErrorEvent(string message = "boom") =>
        new(LogLevel.Error, message, [], null, "MyApp.Orders");

    private static LogEvent InfoEvent(string message = "info") =>
        new(LogLevel.Information, message, [], null, "MyApp.Orders");

    private static Mock<LogsIngestionClient> MakeMockClient()
    {
        var mock = new Mock<LogsIngestionClient>();
        mock.Setup(c => c.UploadAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<IEnumerable<AzureMonitorLogRecord>>(),
                It.IsAny<LogsUploadOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Mock.Of<Response>());
        return mock;
    }

    private static AzureMonitorSinkOptions OptionsWith(
        LogsIngestionClient client,
        int                 batchSize      = 10,
        TimeSpan?           uploadTimeout  = null,
        int?                maxFieldLength = null) => new()
    {
        IngestionClient      = client,
        DataCollectionRuleId = "dcr-test0000000000000000000000000",
        StreamName            = "Custom-SinkSharpLogs_CL",
        BatchSize             = batchSize,
        FlushInterval         = TimeSpan.FromMinutes(10), // effectively disabled for these tests
        UploadTimeout         = uploadTimeout  ?? TimeSpan.FromSeconds(30),
        MaxFieldLength        = maxFieldLength ?? 32_000,
    };

    [Fact]
    public async Task EmitAsync_BelowBatchSize_DoesNotUploadYet()
    {
        var mock = MakeMockClient();
        await using var sink = new AzureMonitorSink(OptionsWith(mock.Object, batchSize: 10));

        for (var i = 0; i < 5; i++)
            await sink.EmitAsync(InfoEvent(), TestContext.Current.CancellationToken);

        mock.Verify(c => c.UploadAsync(
            It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<IEnumerable<AzureMonitorLogRecord>>(), It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task EmitAsync_BatchFull_UploadsOnce()
    {
        var mock = MakeMockClient();
        await using var sink = new AzureMonitorSink(OptionsWith(mock.Object, batchSize: 4));

        for (var i = 0; i < 4; i++)
            await sink.EmitAsync(InfoEvent(), TestContext.Current.CancellationToken);

        mock.Verify(c => c.UploadAsync(
            "dcr-test0000000000000000000000000", "Custom-SinkSharpLogs_CL",
            It.Is<IEnumerable<AzureMonitorLogRecord>>(b => b.Count() == 4),
            It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EmitAsync_ErrorEvent_FlushesImmediatelyRegardlessOfBatchSize()
    {
        var mock = MakeMockClient();
        await using var sink = new AzureMonitorSink(OptionsWith(mock.Object, batchSize: 100));

        await sink.EmitAsync(InfoEvent(),  TestContext.Current.CancellationToken);
        await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);

        mock.Verify(c => c.UploadAsync(
            It.IsAny<string>(), It.IsAny<string>(),
            It.Is<IEnumerable<AzureMonitorLogRecord>>(b => b.Count() == 2),
            It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task DisposeAsync_FlushesRemainingBufferedEvents()
    {
        var mock = MakeMockClient();
        var sink = new AzureMonitorSink(OptionsWith(mock.Object, batchSize: 100));

        await sink.EmitAsync(InfoEvent(), TestContext.Current.CancellationToken);
        await sink.EmitAsync(InfoEvent(), TestContext.Current.CancellationToken);
        await sink.DisposeAsync();

        mock.Verify(c => c.UploadAsync(
            It.IsAny<string>(), It.IsAny<string>(),
            It.Is<IEnumerable<AzureMonitorLogRecord>>(b => b.Count() == 2),
            It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EmitAsync_UploadThrows_PropagatesToCaller()
    {
        var mock = new Mock<LogsIngestionClient>();
        mock.Setup(c => c.UploadAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IEnumerable<AzureMonitorLogRecord>>(), It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RequestFailedException(503, "DCE unreachable"));

        await using var sink = new AzureMonitorSink(OptionsWith(mock.Object, batchSize: 1));

        // A failed upload must propagate out of EmitAsync so LogPipeline's own per-sink
        // OnSinkFailure/SinkFailureCount isolation counts it — this sink must never swallow it.
        var act = async () => await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<RequestFailedException>();
    }

    [Fact]
    public void Constructor_MissingEndpointAndNoClient_Throws()
    {
        var options = new AzureMonitorSinkOptions
        {
            DataCollectionRuleId = "dcr-test0000000000000000000000000",
            StreamName           = "Custom-SinkSharpLogs_CL",
        };

        var act = () => new AzureMonitorSink(options);
        act.Should().Throw<ArgumentException>().WithParameterName("options");
    }

    [Fact]
    public void Constructor_MissingStreamName_Throws()
    {
        var mock = MakeMockClient();
        var options = new AzureMonitorSinkOptions
        {
            IngestionClient      = mock.Object,
            DataCollectionRuleId = "dcr-test0000000000000000000000000",
        };

        var act = () => new AzureMonitorSink(options);
        act.Should().Throw<ArgumentException>().WithParameterName("options");
    }

    [Fact]
    public async Task EmitAsync_PropertiesMutatedAfterEmit_BufferedRecordUnaffected()
    {
        // Regression test for a dictionary-aliasing bug: AzureMonitorLogRecordBuilder used to
        // store e.Properties by reference. LogEvent is pool-backed (PooledLogEvent), and
        // LogPipeline returns it to the pool — Properties.Clear(), then reused for the NEXT log
        // call — as soon as every sink's EmitAsync returns, which for this sink happens as soon
        // as the record lands in its local buffer, well before the batch is actually uploaded.
        // So a record could silently end up carrying a later, unrelated event's properties by
        // upload time. This test simulates exactly that reuse and asserts the uploaded record
        // still has the ORIGINAL properties.
        var mock = MakeMockClient();
        await using var sink = new AzureMonitorSink(OptionsWith(mock.Object, batchSize: 100));

        var logEvent = InfoEvent();
        logEvent.Properties["OrderId"] = "original-order-42";

        await sink.EmitAsync(logEvent, TestContext.Current.CancellationToken);

        // Simulate what LogPipeline does to a PooledLogEvent immediately after EmitAsync
        // returns: clear it and repopulate for the "next" log call.
        logEvent.Properties.Clear();
        logEvent.Properties["OrderId"] = "unrelated-later-order";

        await sink.FlushAsync(TestContext.Current.CancellationToken);

        mock.Verify(c => c.UploadAsync(
            It.IsAny<string>(), It.IsAny<string>(),
            It.Is<IEnumerable<AzureMonitorLogRecord>>(b =>
                (string?)b.Single().Properties!["OrderId"] == "original-order-42"),
            It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EmitAsync_OversizedFields_TruncatedToMaxFieldLength()
    {
        // 30 is deliberately small (vs. the real 32,000 default) to keep the test fast, but still
        // comfortably bigger than the "…(truncated)" marker itself (12 chars) — see the note on
        // AzureMonitorLogRecordBuilder.Truncate about why a maxLength SMALLER than the marker is
        // its own edge case, covered separately below.
        const int maxFieldLength = 30;
        var mock = MakeMockClient();
        await using var sink = new AzureMonitorSink(OptionsWith(mock.Object, batchSize: 1, maxFieldLength: maxFieldLength));

        var logEvent = InfoEvent(message: new string('x', 50));
        logEvent.Properties["Payload"] = new string('y', 50);

        await sink.EmitAsync(logEvent, TestContext.Current.CancellationToken);

        mock.Verify(c => c.UploadAsync(
            It.IsAny<string>(), It.IsAny<string>(),
            It.Is<IEnumerable<AzureMonitorLogRecord>>(b =>
                b.Single().Message.Length <= maxFieldLength &&
                b.Single().Message.EndsWith("(truncated)") &&
                ((string)b.Single().Properties!["Payload"]!).Length <= maxFieldLength),
            It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EmitAsync_TinyMaxFieldLength_NeverExceedsBudgetEvenWhenSmallerThanMarker()
    {
        // Regression test for the edge case the test above deliberately avoids: a MaxFieldLength
        // smaller than the "…(truncated)" marker (12 chars) itself. Truncate() used to clamp its
        // "characters to keep" to 0 and return the full, untruncated marker — silently LONGER
        // than the configured budget. The one guarantee that must hold regardless of the
        // configured value: the result is never longer than MaxFieldLength.
        var mock = MakeMockClient();
        await using var sink = new AzureMonitorSink(OptionsWith(mock.Object, batchSize: 1, maxFieldLength: 5));

        await sink.EmitAsync(InfoEvent(message: new string('x', 50)), TestContext.Current.CancellationToken);

        mock.Verify(c => c.UploadAsync(
            It.IsAny<string>(), It.IsAny<string>(),
            It.Is<IEnumerable<AzureMonitorLogRecord>>(b => b.Single().Message.Length <= 5),
            It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EmitAsync_MaxFieldLengthNull_DisablesTruncation()
    {
        // Built directly rather than via OptionsWith: that helper's "?? 32_000" default would
        // coalesce an explicit null right back to the default, silently defeating this test.
        var mock = MakeMockClient();
        var options = new AzureMonitorSinkOptions
        {
            IngestionClient      = mock.Object,
            DataCollectionRuleId = "dcr-test0000000000000000000000000",
            StreamName           = "Custom-SinkSharpLogs_CL",
            BatchSize            = 1,
            FlushInterval        = TimeSpan.FromMinutes(10),
            MaxFieldLength       = null,
        };
        await using var sink = new AzureMonitorSink(options);

        var longMessage = new string('x', 50_000);
        await sink.EmitAsync(InfoEvent(message: longMessage), TestContext.Current.CancellationToken);

        mock.Verify(c => c.UploadAsync(
            It.IsAny<string>(), It.IsAny<string>(),
            It.Is<IEnumerable<AzureMonitorLogRecord>>(b => b.Single().Message.Length == 50_000),
            It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task EmitAsync_UploadExceedsUploadTimeout_PropagatesCancellation()
    {
        var mock = new Mock<LogsIngestionClient>();
        mock.Setup(c => c.UploadAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IEnumerable<AzureMonitorLogRecord>>(), It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, IEnumerable<AzureMonitorLogRecord>, LogsUploadOptions, CancellationToken>(
                async (_, _, _, _, ct) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    return Mock.Of<Response>();
                });

        await using var sink = new AzureMonitorSink(
            OptionsWith(mock.Object, batchSize: 1, uploadTimeout: TimeSpan.FromMilliseconds(50)));

        // The mock upload takes 5s but UploadTimeout is 50ms — the flush must time out and
        // propagate, not hang until the mock's own delay finishes.
        var act = async () => await sink.EmitAsync(ErrorEvent(), TestContext.Current.CancellationToken);
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TestConnectionAsync_UploadSucceeds_ReturnsTrue()
    {
        var mock = MakeMockClient();
        await using var sink = new AzureMonitorSink(OptionsWith(mock.Object));

        var result = await sink.TestConnectionAsync(ct: TestContext.Current.CancellationToken);

        result.Should().BeTrue();
        mock.Verify(c => c.UploadAsync(
            "dcr-test0000000000000000000000000", "Custom-SinkSharpLogs_CL",
            It.Is<IEnumerable<AzureMonitorLogRecord>>(b => b.Single().Category == "SinkSharp.ConnectivityTest"),
            null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task TestConnectionAsync_UploadFails_ReturnsFalse()
    {
        var mock = new Mock<LogsIngestionClient>();
        mock.Setup(c => c.UploadAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IEnumerable<AzureMonitorLogRecord>>(), It.IsAny<LogsUploadOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RequestFailedException(503, "DCE unreachable"));

        await using var sink = new AzureMonitorSink(OptionsWith(mock.Object));

        var result = await sink.TestConnectionAsync(ct: TestContext.Current.CancellationToken);

        result.Should().BeFalse();
    }
}
