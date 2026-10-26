using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Sinks.File;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for RollingFileSink -- JSONL output format, daily rollover,
/// immediate flush on Error/Critical, thread safety.
/// </summary>
public sealed class RollingFileSinkTests : IAsyncDisposable
{
    private readonly string _dir;

    public RollingFileSinkTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "SinkSharpTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_dir);
    }

    public async ValueTask DisposeAsync()
    {
        await Task.Delay(50, TestContext.Current.CancellationToken); // let any open writers release
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    // ── JSONL format ───────────────────────────────────────────────────────────

    [Fact]
    public async Task EmitAsync_WritesValidJsonLine()
    {
        await using var sink = new RollingFileSink(_dir, "TestApp");
        var ev = MakeEvent(LogLevel.Information, "Hello {Name}", ["World"]);

        await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        var lines = ReadLines();
        lines.Should().HaveCount(1);
        lines[0].Should().StartWith("{").And.EndWith("}");
    }

    [Fact]
    public async Task EmitAsync_ContainsClefFields()
    {
        await using var sink = new RollingFileSink(_dir, "TestApp");
        var ev = MakeEvent(LogLevel.Warning, "Order {Id} failed", [42]);

        await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        var json = ReadLines()[0];
        json.Should().Contain("\"@t\"");    // timestamp
        json.Should().Contain("\"@l\"");    // level
        json.Should().Contain("\"@mt\"");   // message template
        json.Should().Contain("\"@m\"");    // rendered message
        json.Should().Contain("\"@i\"");    // event ID
        json.Should().Contain("\"@cat\"");  // category
    }

    [Fact]
    public async Task EmitAsync_MessageTemplateWrittenToJson()
    {
        // RenderedMessage is set by the formatter on the drainer thread (internal set).
        // Here we verify the message template is serialised -- the @m field in
        // production contains the rendered output set by DefaultFormatter.
        await using var sink = new RollingFileSink(_dir, "TestApp");
        var ev = MakeEvent(LogLevel.Information, "User {Name} logged in", ["alice"]);

        await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        var json = ReadLines()[0];
        // @mt holds the original template -- always present
        json.Should().Contain("User {Name} logged in");
        // @m holds RenderedMessage -- empty string when formatter hasn't run (unit test),
        // but the key must be present in the output
        json.Should().Contain("@m");
    }

    [Fact]
    public async Task EmitAsync_WritesStructuredProperties()
    {
        await using var sink = new RollingFileSink(_dir, "TestApp");
        var ev = MakeEvent(LogLevel.Information, "Order {OrderId}", [99]);

        await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        var json = ReadLines()[0];
        json.Should().Contain("\"OrderId\"");
        json.Should().Contain("99");
    }

    [Fact]
    public async Task EmitAsync_Exception_WritesAtX()
    {
        await using var sink = new RollingFileSink(_dir, "TestApp");
        var ex = new InvalidOperationException("something failed");
        var ev = MakeEvent(LogLevel.Error, "Unhandled error", [], ex);

        await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        var json = ReadLines()[0];
        json.Should().Contain("\"@x\"");
        json.Should().Contain("InvalidOperationException");
        json.Should().Contain("something failed");
    }

    [Fact]
    public async Task EmitAsync_NoException_NoAtX()
    {
        await using var sink = new RollingFileSink(_dir, "TestApp");
        var ev = MakeEvent(LogLevel.Information, "All good", []);

        await sink.EmitAsync(ev, TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        ReadLines()[0].Should().NotContain("\"@x\"");
    }

    [Fact]
    public async Task EmitAsync_LevelName_WrittenCorrectly()
    {
        await using var sink = new RollingFileSink(_dir, "TestApp");

        await sink.EmitAsync(MakeEvent(LogLevel.Information, "msg", []), TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        ReadLines()[0].Should().Contain("\"Information\"");
    }

    // ── File naming ────────────────────────────────────────────────────────────

    [Fact]
    public async Task EmitAsync_CreatesFileWithDateInName()
    {
        await using var sink = new RollingFileSink(_dir, "MyApp");
        await sink.EmitAsync(MakeEvent(LogLevel.Information, "msg", []), TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var files = Directory.GetFiles(_dir, "*.jsonl");
        files.Should().ContainSingle(f => f.Contains("MyApp") && f.Contains(today));
    }

    [Fact]
    public async Task EmitAsync_AppNamePrefixInFileName()
    {
        await using var sink = new RollingFileSink(_dir, "OrderService");
        await sink.EmitAsync(MakeEvent(LogLevel.Information, "msg", []), TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        Directory.GetFiles(_dir, "*.jsonl")
            .Should().ContainSingle(f => Path.GetFileName(f).StartsWith("OrderService"));
    }

    // ── Multiple events ────────────────────────────────────────────────────────

    [Fact]
    public async Task EmitAsync_MultipleEvents_EachOnOwnLine()
    {
        await using var sink = new RollingFileSink(_dir, "App");

        for (var i = 0; i < 5; i++)
            await sink.EmitAsync(MakeEvent(LogLevel.Information, $"Event {i}", []), TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        ReadLines().Should().HaveCount(5);
    }

    [Fact]
    public async Task EmitAsync_EachLineIsIndependentJson()
    {
        await using var sink = new RollingFileSink(_dir, "App");
        await sink.EmitAsync(MakeEvent(LogLevel.Information, "First", []), TestContext.Current.CancellationToken);
        await sink.EmitAsync(MakeEvent(LogLevel.Warning,     "Second", []), TestContext.Current.CancellationToken);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        var lines = ReadLines();
        foreach (var line in lines)
        {
            var doc = System.Text.Json.JsonDocument.Parse(line); // throws if invalid JSON
            doc.Should().NotBeNull();
        }
    }

    // ── Flush behaviour ────────────────────────────────────────────────────────

    [Fact]
    public async Task EmitAsync_ErrorLevel_FlushedImmediately()
    {
        // Error events must flush immediately without calling FlushAsync
        await using var sink = new RollingFileSink(_dir, "App");
        await sink.EmitAsync(MakeEvent(LogLevel.Error, "error event", []), TestContext.Current.CancellationToken);
        // Do NOT call FlushAsync -- file should still have content

        var lines = ReadLines();
        lines.Should().NotBeEmpty("Error events flush immediately to disk");
    }

    [Fact]
    public async Task EmitAsync_CriticalLevel_FlushedImmediately()
    {
        await using var sink = new RollingFileSink(_dir, "App");
        await sink.EmitAsync(MakeEvent(LogLevel.Critical, "critical", []), TestContext.Current.CancellationToken);

        ReadLines().Should().NotBeEmpty("Critical events flush immediately to disk");
    }

    // ── Thread safety ──────────────────────────────────────────────────────────

    [Fact]
    public async Task EmitAsync_ConcurrentWrites_NoDataLoss()
    {
        await using var sink = new RollingFileSink(_dir, "App");
        const int total = 100;

        var tasks = Enumerable.Range(0, total)
            .Select(i => sink.EmitAsync(MakeEvent(LogLevel.Information, $"Event {i}", []), TestContext.Current.CancellationToken))
            .Select(v => v.AsTask())
            .ToArray();

        await Task.WhenAll(tasks);
        await sink.FlushAsync(TestContext.Current.CancellationToken);

        ReadLines().Should().HaveCount(total,
            "all concurrent events must be written without data loss");
    }

    // ── Directory ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Constructor_CreatesDirectoryIfNotExists()
    {
        var newDir = Path.Combine(_dir, "subdir", "logs");
        await using var sink = new RollingFileSink(newDir, "App");
        Directory.Exists(newDir).Should().BeTrue();
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static LogEvent MakeEvent(LogLevel level, string template,
        object?[] props, Exception? ex = null)
        => new(level, template, props, ex, "SinkSharp.Tests.RollingFileSinkTests");

    private List<string> ReadLines()
    {
        var files = Directory.GetFiles(_dir, "*.jsonl");
        if (!files.Any()) return [];
        var path = files.OrderByDescending(f => f).First();
        // FileShare.ReadWrite: StreamWriter (sink) uses default FileShare.Read,
        // so we need ReadWrite on our side to open the file concurrently.
        using var stream = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r'))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();
    }
}
