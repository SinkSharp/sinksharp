using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Sinks.NATS;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for <c>NatsLogSink</c>/<c>NatsLogSinkOptions</c>.
///
/// <para>
/// Unlike <c>KafkaLogSink</c> (which accepts <c>IProducer&lt;TKey,TValue&gt;</c> and so can be
/// driven against a <c>FakeKafkaProducer</c> for wire-level assertions), <c>NatsLogSink</c> takes
/// a concrete <c>NatsConnection</c> — there is no fake-able interface seam at that boundary, and
/// guessing one would repeat the exact kind of unverified-API mistake this sink's CI build caught
/// once already (<c>CreateJetStreamContext</c>/<c>NatsTlsMode</c>). So this suite covers what can
/// be verified without a real broker: option validation, pure per-sink behavior that doesn't touch
/// the network (<c>Name</c>, <c>SupportsSafeShutdownRetry</c>, <c>MessageId</c>'s default), and
/// connection-level behavior against an address nothing listens on (<c>localhost:1</c>), the same
/// technique <c>KafkaLogSinkTests</c> uses for its own connectivity-dependent cases. Full
/// publish/JetStream wire behavior against a real server is exercised by
/// <c>SinkSharp.NatsSample</c> against a local Docker NATS server instead.
/// </para>
/// </summary>
public sealed class NatsLogSinkTests
{
    [Fact]
    public void Constructor_Throws_WhenNeitherSubjectNameNorSubjectSupplied()
    {
        var act = () => new NatsLogSink(new NatsLogSinkOptions { Url = "nats://localhost:4222" });
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_DoesNotThrow_WhenOnlySubjectSelectorSupplied()
    {
        var act = () => new NatsLogSink(new NatsLogSinkOptions
        {
            Url = "nats://localhost:4222",
            Subject = e => e.Category,
        });

        act.Should().NotThrow();
    }

    [Fact]
    public void Constructor_Throws_WhenUrlIsMissingAndNoConnectionSupplied()
    {
        var act = () => new NatsLogSink(new NatsLogSinkOptions { SubjectName = "myapp.logs" });
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Constructor_DoesNotThrow_WhenUrlIsMissingButConnectionIsSupplied()
    {
        // A real NatsConnection, never actually connected (NATS.Net connects lazily on first
        // use, same as Confluent.Kafka's producer) — this just proves Url is only required when
        // no Connection is supplied, without needing a reachable server.
        await using var connection = new NATS.Client.Core.NatsConnection();
        var act = () => new NatsLogSink(new NatsLogSinkOptions
        {
            SubjectName = "myapp.logs",
            Connection = connection,
        });

        act.Should().NotThrow();
    }

    [Fact]
    public async Task Name_IsNats()
    {
        await using var connection = new NATS.Client.Core.NatsConnection();
        new NatsLogSink(new NatsLogSinkOptions { SubjectName = "myapp.logs", Connection = connection })
            .Name.Should().Be("NATS");
    }

    [Fact]
    public async Task SupportsSafeShutdownRetry_IsTrue_ForCoreMode_ByDefault()
    {
        await using var connection = new NATS.Client.Core.NatsConnection();
        var sink = new NatsLogSink(new NatsLogSinkOptions { SubjectName = "myapp.logs", Connection = connection });

        sink.SupportsSafeShutdownRetry.Should().BeTrue();
    }

    [Fact]
    public async Task SupportsSafeShutdownRetry_IsFalse_ForJetStreamMode()
    {
        await using var connection = new NATS.Client.Core.NatsConnection();
        var sink = new NatsLogSink(new NatsLogSinkOptions
        {
            SubjectName = "myapp.logs",
            Connection = connection,
            DeliveryMode = NatsDeliveryMode.JetStream,
        });

        sink.SupportsSafeShutdownRetry.Should().BeFalse();
    }

    [Fact]
    public void MessageId_DefaultsToEventId()
    {
        var options = new NatsLogSinkOptions { SubjectName = "myapp.logs" };
        var evt = MakeEvent(LogLevel.Information, "msg");

        options.MessageId(evt).Should().Be(evt.EventId);
    }

    [Fact]
    public void MessageId_UsesCustomSelector_WhenProvided()
    {
        var options = new NatsLogSinkOptions
        {
            SubjectName = "myapp.logs",
            MessageId = e => $"custom-{e.Category}",
        };
        var evt = MakeEvent(LogLevel.Information, "msg", "MyApp.Orders");

        options.MessageId(evt).Should().Be("custom-MyApp.Orders");
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFalse_WhenServerIsUnreachable()
    {
        // Nothing listens on localhost:1 — same unreachable-address technique
        // KafkaLogSinkTests.TestConnectionAsync_ReturnsFalse_WhenBrokerIsUnreachable uses, so this
        // fails fast rather than needing a real NATS server.
        await using var sink = new NatsLogSink(new NatsLogSinkOptions
        {
            Url = "nats://localhost:1",
            SubjectName = "myapp.logs",
        });

        var result = await sink.TestConnectionAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotent_WhenCalledTwiceOnAnOwnedConnection()
    {
        var sink = new NatsLogSink(new NatsLogSinkOptions
        {
            Url = "nats://localhost:1",
            SubjectName = "myapp.logs",
            FlushTimeout = TimeSpan.FromMilliseconds(200),
        });

        var act = async () =>
        {
            await sink.DisposeAsync();
            await sink.DisposeAsync();
        };

        await act.Should().NotThrowAsync("a second DisposeAsync call must be a no-op, not re-dispose the owned connection");
    }

    [Fact]
    public async Task DisposeAsync_NeverDisposesASuppliedConnection()
    {
        var connection = new NATS.Client.Core.NatsConnection();
        var sink = new NatsLogSink(new NatsLogSinkOptions { SubjectName = "myapp.logs", Connection = connection });

        var act = async () => await sink.DisposeAsync();
        await act.Should().NotThrowAsync();

        // The sink must never dispose a connection it doesn't own — proven by the connection
        // still being usable for a disposal of our own afterward, which would throw
        // ObjectDisposedException if NatsLogSink had already disposed it.
        var secondDispose = async () => await connection.DisposeAsync();
        await secondDispose.Should().NotThrowAsync("NatsLogSink must never dispose a supplied connection");
    }

    [Fact]
    public void Constructor_DoesNotThrow_WhenAuthAndTlsOptionsSupplied()
    {
        // No real server is contacted synchronously here — NatsConnection connects lazily, same
        // as KafkaLogSinkTests.Constructor_DoesNotThrow_WhenSaslSslOptionsSupplied's rationale for
        // Confluent.Kafka. This just verifies the typed auth/TLS properties are accepted and
        // applied without the constructor itself throwing.
        var act = () => new NatsLogSink(new NatsLogSinkOptions
        {
            Url = "nats://localhost:4222",
            SubjectName = "myapp.logs",
            Username = "myapp",
            Password = "secret",
            TlsMode = NATS.Client.Core.TlsMode.Require,
        });

        act.Should().NotThrow();
    }

    [Fact]
    public void Constructor_DoesNotThrow_WhenTokenAuthSupplied()
    {
        var act = () => new NatsLogSink(new NatsLogSinkOptions
        {
            Url = "nats://localhost:4222",
            SubjectName = "myapp.logs",
            Token = "s3cr3t-token",
        });

        act.Should().NotThrow();
    }

    [Fact]
    public void Constructor_DoesNotThrow_WhenConnectionNameSupplied()
    {
        var act = () => new NatsLogSink(new NatsLogSinkOptions
        {
            Url = "nats://localhost:4222",
            SubjectName = "myapp.logs",
            ConnectionName = "myapp-prod",
        });

        act.Should().NotThrow();
    }

    [Fact]
    public void Constructor_DoesNotThrow_WhenOnDisconnectedReconnectedErrorHooksSupplied()
    {
        // Verifies the hooks wire up without throwing at construction time; actually observing
        // them fire requires a real connection-state transition against a live server, which is
        // exercised manually via SinkSharp.NatsSample rather than asserted here.
        var act = () => new NatsLogSink(new NatsLogSinkOptions
        {
            Url = "nats://localhost:4222",
            SubjectName = "myapp.logs",
            OnDisconnected = () => { },
            OnReconnected = () => { },
            OnError = _ => { },
        });

        act.Should().NotThrow();
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static LogEvent MakeEvent(LogLevel level, string msg, string category = "SinkSharp.Tests.MyService", Exception? ex = null)
        => new(level, msg, [], ex, category);
}
