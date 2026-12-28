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

    private static AzureMonitorSinkOptions OptionsWith(LogsIngestionClient client, int batchSize = 10) => new()
    {
        IngestionClient      = client,
        DataCollectionRuleId = "dcr-test0000000000000000000000000",
        StreamName            = "Custom-SinkSharpLogs_CL",
        BatchSize             = batchSize,
        FlushInterval         = TimeSpan.FromMinutes(10), // effectively disabled for these tests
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
}
