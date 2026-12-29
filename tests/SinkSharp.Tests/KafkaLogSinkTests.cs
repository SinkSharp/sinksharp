using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Sinks.Kafka;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for <c>KafkaLogSink</c> — verifies the CLEF-like JSON payload shape, partition-key
/// selection, bring-your-own-producer semantics (never owned/flushed/disposed), and that a
/// broker-rejected produce surfaces as an exception (so the pipeline's own sink-failure
/// handling can catch and log it) rather than being swallowed silently. Most tests supply a
/// <see cref="FakeKafkaProducer"/> via <c>Producer</c> rather than using a real broker; a
/// handful of connection-level tests (connectivity checks, <c>OnError</c>/<c>OnLog</c>) point
/// at an address nothing listens on (<c>localhost:1</c>) instead, since those specifically need
/// a real, unreachable connection to exercise.
/// </summary>
public sealed class KafkaLogSinkTests
{
    [Fact]
    public async Task EmitAsync_PublishesToConfiguredTopic_WithExpectedJsonShape()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            Producer = producer,
        });

        await sink.EmitAsync(MakeEvent(LogLevel.Error, "Order {OrderId} failed", "MyApp.Orders"), CancellationToken.None);

        producer.Produced.Should().HaveCount(1);
        var (topic, message) = producer.Produced[0];
        topic.Should().Be("myapp-logs");

        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(message.Value);
        json.Should().NotBeNull();
        json!["@l"].GetString().Should().Be("Error");
        json["@mt"].GetString().Should().Be("Order {OrderId} failed");
        json["@cat"].GetString().Should().Be("MyApp.Orders");
        json.Should().ContainKey("@t");
        json.Should().ContainKey("@i");
    }

    [Fact]
    public async Task EmitAsync_IncludesException_WhenPresent()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.EmitAsync(
            MakeEvent(LogLevel.Critical, "Unhandled", "MyApp", new InvalidOperationException("boom")),
            CancellationToken.None);

        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(producer.Produced[0].Message.Value);
        json!["@x"].GetString().Should().Contain("boom");
        json["@xt"].GetString().Should().Contain("InvalidOperationException");
    }

    [Fact]
    public async Task EmitAsync_FlattensStructuredProperties()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.EmitAsync(
            new LogEvent(LogLevel.Information, "Order {OrderId} placed by {Customer}", [42, "alice"], null, "MyApp.Orders"),
            CancellationToken.None);

        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(producer.Produced[0].Message.Value);
        json!["OrderId"].GetInt32().Should().Be(42);
        json["Customer"].GetString().Should().Be("alice");
    }

    [Fact]
    public async Task EmitAsync_UsesCorrelationIdAsPartitionKey_ByDefault()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.EmitAsync(
            new LogEvent(LogLevel.Information, "msg {CorrelationId}", ["abc123"], null, "MyApp"), CancellationToken.None);

        producer.Produced[0].Message.Key.Should().Be("abc123");
    }

    [Fact]
    public async Task EmitAsync_FallsBackToActiveTraceId_WhenNoCorrelationId()
    {
        // (2026-12-04) DefaultPartitionKey no longer reads Activity.Current itself — that was the
        // bug (see KafkaLogSinkOptions.DefaultPartitionKey's remarks): by the time a real sink's
        // EmitAsync runs on the background drainer thread, the caller's Activity has already
        // disposed, so Activity.Current there is never the one the caller had. The real capture
        // now happens on the CALLER thread, in SinkSharpLogger.BuildEvent, which stamps it onto
        // LogEvent.Properties["trace.id"] before the event is ever queued — that's what
        // e.TraceId reads. This test simulates exactly that: capture the trace ID, let the
        // Activity end (proving the sink does NOT need it to still be current), stamp it onto the
        // event the way BuildEvent would, then call EmitAsync.
        using var source = new ActivitySource("SinkSharp.Tests.KafkaLogSinkTests.PartitionKeyFallback");
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);

        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        string traceId;
        using (var activity = source.StartActivity("test-operation"))
        {
            activity.Should().NotBeNull("the listener above should force an Activity to actually start");
            traceId = activity!.TraceId.ToString();
        } // Activity.Current is back to null here — same as on a real drainer thread.

        var evt = MakeEvent(LogLevel.Information, "msg");
        evt.Properties["trace.id"] = traceId;
        await sink.EmitAsync(evt, CancellationToken.None);

        producer.Produced[0].Message.Key.Should().Be(traceId);
    }

    [Fact]
    public async Task EmitAsync_FallsBackToEventId_WhenNoCorrelationIdAndNoActiveTrace()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        var evt = MakeEvent(LogLevel.Information, "msg");
        await sink.EmitAsync(evt, CancellationToken.None);

        // Never null: EventId is always set by the LogEvent constructor, so this is the guaranteed
        // last step of the fallback chain — a default-constructed sink never produces a null key
        // purely for lack of correlation data.
        producer.Produced[0].Message.Key.Should().Be(evt.EventId);
    }

    [Fact]
    public async Task EmitAsync_UsesCustomPartitionKeySelector_WhenProvided()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            Producer = producer,
            PartitionKey = e => e.Category,
        });

        await sink.EmitAsync(MakeEvent(LogLevel.Information, "msg", "MyApp.Orders"), CancellationToken.None);

        producer.Produced[0].Message.Key.Should().Be("MyApp.Orders");
    }

    [Fact]
    public async Task EmitAsync_ThrowsProduceException_SoPipelineCanLogIt()
    {
        var producer = new FakeKafkaProducer
        {
            ThrowOnProduce = new ProduceException<string?, byte[]>(
                new Error(ErrorCode.MsgSizeTooLarge), new DeliveryResult<string?, byte[]>()),
        };
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        var act = async () => await sink.EmitAsync(MakeEvent(LogLevel.Error, "too big"), CancellationToken.None);
        await act.Should().ThrowAsync<ProduceException<string?, byte[]>>();
    }

    [Fact]
    public void Constructor_Throws_WhenTopicIsMissing()
    {
        var act = () => new KafkaLogSink(new KafkaLogSinkOptions { Topic = "", Producer = new FakeKafkaProducer() });
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_Throws_WhenNeitherBootstrapServersNorProducerSupplied()
    {
        var act = () => new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs" });
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_Throws_WhenEnableIdempotenceIsTrueAndAcksIsNotAll()
    {
        // The default options (EnableIdempotence=true, Acks=All) must NOT throw — this guards
        // against ever regressing back to the old Acks.Leader default, which made the documented
        // default-options example fail against a real broker (idempotence requires acks=all).
        var act = () => new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            BootstrapServers = "localhost:9092",
            Acks = Acks.Leader,
        });
        act.Should().Throw<ArgumentException>().WithMessage("*EnableIdempotence requires Acks.All*");
    }

    [Fact]
    public void Constructor_DoesNotThrow_WhenEnableIdempotenceIsFalseWithLowerAcks()
    {
        var act = () => new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            BootstrapServers = "localhost:9092",
            Acks = Acks.Leader,
            EnableIdempotence = false,
        });
        act.Should().NotThrow();
    }

    [Fact]
    public void Constructor_OptionsAcksOverridesConflictingAdditionalConfigAcks()
    {
        // AdditionalConfig is used as the starting ProducerConfig, but the documented precedence
        // is that the strongly-typed options are then applied on top of it — so a conflicting
        // value set directly on AdditionalConfig must lose to options.Acks, not cause the
        // idempotence/Acks validation above to throw.
        var additionalConfig = new ProducerConfig { Acks = Acks.Leader };

        var act = () => new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            BootstrapServers = "localhost:9092",
            AdditionalConfig = additionalConfig,
        });

        act.Should().NotThrow();
        additionalConfig.Acks.Should().Be(Acks.All,
            "options.Acks (default All) is applied on top of AdditionalConfig, so it wins over whatever was set there directly");
    }

    [Fact]
    public async Task EmitAsync_PropagatesException_WhenPartitionKeySelectorThrows()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            Producer = producer,
            PartitionKey = _ => throw new InvalidOperationException("selector blew up"),
        });

        var act = async () => await sink.EmitAsync(MakeEvent(LogLevel.Information, "msg"), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("selector blew up");
        producer.Produced.Should().BeEmpty("the key selector throws before anything reaches the producer");
    }

    [Fact]
    public async Task DisposeAsync_IsIdempotent_WhenCalledTwiceOnAnOwnedProducer()
    {
        // Regresses the dispose-idempotency guard: without it, a second DisposeAsync call would
        // re-flush/dispose the already-disposed owned Confluent producer and throw
        // ObjectDisposedException. A supplied Producer (see
        // DisposeAsync_NeverFlushesOrDisposesASuppliedProducer above) can't exercise this path,
        // since _ownsProducer is only true when the sink builds its own producer internally.
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            BootstrapServers = "localhost:9092",
            FlushTimeout = TimeSpan.FromMilliseconds(200),
        });

        var act = async () =>
        {
            await sink.DisposeAsync();
            await sink.DisposeAsync();
        };

        await act.Should().NotThrowAsync("a second DisposeAsync call must be a no-op, not re-flush/dispose the owned producer");
    }

    [Fact]
    public void Name_IsKafka()
    {
        new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = new FakeKafkaProducer() })
            .Name.Should().Be("Kafka");
    }

    [Fact]
    public async Task FlushAsync_DelegatesToProducerFlush()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.FlushAsync(CancellationToken.None);

        producer.FlushTokenCallCount.Should().Be(1);
    }

    [Fact]
    public async Task DisposeAsync_NeverFlushesOrDisposesASuppliedProducer()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.DisposeAsync();

        producer.FlushTimeoutCallCount.Should().Be(0);
        producer.Disposed.Should().BeFalse();
    }

    [Fact]
    public async Task EmitAsync_IncludesLevelAndCategoryHeaders_ByDefault()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.EmitAsync(MakeEvent(LogLevel.Warning, "msg", "MyApp.Orders"), CancellationToken.None);

        var headers = producer.Produced[0].Message.Headers;
        headers.Should().NotBeNull();
        Encoding.UTF8.GetString(headers!.GetLastBytes("level")).Should().Be("Warning");
        Encoding.UTF8.GetString(headers.GetLastBytes("category")).Should().Be("MyApp.Orders");
    }

    [Fact]
    public async Task EmitAsync_OmitsHeaders_WhenIncludeHeadersIsFalse()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            Producer = producer,
            IncludeHeaders = false,
        });

        await sink.EmitAsync(MakeEvent(LogLevel.Information, "msg"), CancellationToken.None);

        producer.Produced[0].Message.Headers.Should().BeNull();
    }

    [Fact]
    public async Task Constructor_DoesNotThrow_WhenSaslSslOptionsSupplied()
    {
        // No real broker is contacted synchronously here — building the producer only configures
        // librdkafka; connection attempts happen on background threads. This just verifies the
        // SASL/SSL properties are accepted and applied without the constructor itself throwing.
        await using var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            BootstrapServers = "localhost:9093",
            SecurityProtocol = SecurityProtocol.SaslSsl,
            SaslMechanism = SaslMechanism.Plain,
            SaslUsername = "user",
            SaslPassword = "pass",
            MessageTimeout = TimeSpan.FromSeconds(5),
        });

        sink.Name.Should().Be("Kafka");
    }

    [Fact]
    public async Task Constructor_DoesNotThrow_WhenMtlsOptionsSupplied()
    {
        // Unlike SASL username/password (plain strings librdkafka just stores), ssl.certificate.location
        // and ssl.key.location ARE loaded and parsed via OpenSSL eagerly at producer construction —
        // a nonexistent or invalid path throws immediately. So this test needs real, valid PEM files
        // on disk, not placeholder paths.
        var (certPath, keyPath) = WriteTempSelfSignedPem();
        try
        {
            await using var sink = new KafkaLogSink(new KafkaLogSinkOptions
            {
                Topic = "myapp-logs",
                BootstrapServers = "localhost:9093",
                SecurityProtocol = SecurityProtocol.Ssl,
                SslCertificateLocation = certPath,
                SslKeyLocation = keyPath,
            });

            sink.Name.Should().Be("Kafka");
        }
        finally
        {
            File.Delete(certPath);
            File.Delete(keyPath);
        }
    }

    private static (string CertPath, string KeyPath) WriteTempSelfSignedPem()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var req = new System.Security.Cryptography.X509Certificates.CertificateRequest(
            "CN=sinksharp-test", rsa,
            System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));

        var certPem = new string(System.Security.Cryptography.PemEncoding.Write(
            "CERTIFICATE", cert.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Cert)));
        var keyPem = new string(System.Security.Cryptography.PemEncoding.Write(
            "PRIVATE KEY", rsa.ExportPkcs8PrivateKey()));

        var certPath = Path.Combine(Path.GetTempPath(), $"sinksharp-test-{Guid.NewGuid():N}.pem");
        var keyPath = Path.Combine(Path.GetTempPath(), $"sinksharp-test-{Guid.NewGuid():N}.key");
        File.WriteAllText(certPath, certPem);
        File.WriteAllText(keyPath, keyPem);
        return (certPath, keyPath);
    }

    [Fact]
    public async Task Constructor_DoesNotThrow_WhenClientIdAndLingerMsSupplied()
    {
        await using var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            BootstrapServers = "localhost:9092",
            ClientId = "myapp-prod",
            LingerMs = TimeSpan.FromMilliseconds(20),
        });

        sink.Name.Should().Be("Kafka");
    }

    [Fact]
    public async Task Constructor_DoesNotThrow_WhenBatchingAndTimeoutOptionsSupplied()
    {
        await using var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            BootstrapServers = "localhost:9092",
            BatchSize = 65_536,
            BatchNumMessages = 500,
            QueueBufferingMaxMessages = 50_000,
            QueueBufferingMaxKbytes = 524_288,
            SocketTimeout = TimeSpan.FromSeconds(30),
            RequestTimeout = TimeSpan.FromSeconds(15),
            CompressionType = CompressionType.Gzip,
            CompressionLevel = 6,
        });

        sink.Name.Should().Be("Kafka");
    }

    [Fact]
    public async Task OnErrorAndOnLog_AreInvoked_WithRealErrorAndLogDetails_WhenBrokerIsUnreachable()
    {
        // Real failure, not a mock: nothing listens on localhost:1, so producing against it gives
        // librdkafka a genuine connection failure to report through both callbacks — the actual
        // behavior these options exist to surface, not a simulated one.
        var errorReceived = new TaskCompletionSource<Error>(TaskCreationOptions.RunContinuationsAsynchronously);
        var logReceived = new TaskCompletionSource<LogMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            BootstrapServers = "localhost:1",
            MessageTimeout = TimeSpan.FromSeconds(2),
            FlushTimeout = TimeSpan.FromSeconds(1),
            OnError = error => errorReceived.TrySetResult(error),
            OnLog = log => logReceived.TrySetResult(log),
        });

        // Fire a real produce attempt so librdkafka actually tries (and fails) to connect.
        // Its own failure is expected and not what's under test here — TestConnectionAsync_
        // ReturnsFalse_WhenBrokerIsUnreachable already covers that outcome — so it's swallowed.
        _ = Task.Run(async () =>
        {
            try
            {
                // Deliberately CancellationToken.None, not the test's own token: this call must
                // run to its own completion (success or the expected connection failure)
                // regardless of the test's cancellation, since it's what drives errorReceived/
                // logReceived below.
                await sink.EmitAsync(MakeEvent(LogLevel.Information, "unreachable"), CancellationToken.None);
            }
            catch
            {
                // Expected: the broker is unreachable. The callbacks above are what's under test.
            }
        }, TestContext.Current.CancellationToken);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var registration = cts.Token.Register(() =>
        {
            errorReceived.TrySetCanceled();
            logReceived.TrySetCanceled();
        });

        var error = await errorReceived.Task;
        error.IsError.Should().BeTrue("a connection failure against an unreachable broker is a real error");

        var log = await logReceived.Task;
        log.Message.Should().NotBeNullOrEmpty("OnLog should receive librdkafka's own diagnostic text, not an empty placeholder");
    }

    [Fact]
    public async Task Constructor_DoesNotThrow_AndOnErrorOnLogAreIgnored_WhenProducerIsSupplied()
    {
        // OnError/OnLog are builder callbacks — they can only be registered before a producer is
        // built, and a supplied Producer arrives already built. Documented as ignored in that
        // case; this confirms supplying them alongside a Producer doesn't throw or otherwise
        // interfere with normal operation, not that they're somehow invoked anyway.
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            Producer = producer,
            OnError = _ => throw new InvalidOperationException("should never run — Producer was supplied"),
            OnLog = _ => throw new InvalidOperationException("should never run — Producer was supplied"),
        });

        await sink.EmitAsync(MakeEvent(LogLevel.Information, "msg"), CancellationToken.None);

        producer.Produced.Should().HaveCount(1);
    }

    [Fact]
    public async Task EmitAsync_IncludesTraceAndSpanId_WhenActivityIsActive()
    {
        // (2026-12-04) Same fix as EmitAsync_FallsBackToActiveTraceId_WhenNoCorrelationId above:
        // Serialize() no longer reads Activity.Current itself (see its remarks) — it reads
        // e.Properties["trace.id"]/["span.id"], which SinkSharpLogger.BuildEvent now captures on
        // the CALLER thread, before the event is ever queued. This test proves EmitAsync doesn't
        // depend on the Activity still being current by ending it before the event is even built.
        using var source = new ActivitySource("SinkSharp.Tests.KafkaLogSinkTests");
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);

        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        string traceId, spanId;
        using (var activity = source.StartActivity("test-operation"))
        {
            activity.Should().NotBeNull("the listener above should force an Activity to actually start");
            traceId = activity!.TraceId.ToString();
            spanId  = activity.SpanId.ToString();
        } // Activity.Current is back to null here — same as on a real drainer thread.

        var evt = MakeEvent(LogLevel.Information, "msg");
        evt.Properties["trace.id"] = traceId;
        evt.Properties["span.id"]  = spanId;
        await sink.EmitAsync(evt, CancellationToken.None);

        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(producer.Produced[0].Message.Value);
        json!["trace.id"].GetString().Should().Be(traceId);
        json["span.id"].GetString().Should().Be(spanId);
    }

    [Fact]
    public async Task EmitAsync_OmitsTraceAndSpanId_WhenNoActivityIsActive()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.EmitAsync(MakeEvent(LogLevel.Information, "msg"), CancellationToken.None);

        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(producer.Produced[0].Message.Value);
        json.Should().NotContainKey("trace.id");
        json!.Should().NotContainKey("span.id");
    }

    [Fact]
    public async Task EmitAsync_TruncatesException_WhenOverMaxMessageBytes()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            Producer = producer,
            MaxMessageBytes = 700,
        });

        // Exception.ToString() is always populated from the real Exception object (unlike
        // RenderedMessage, which the pipeline's formatter — not the constructor — fills in, and
        // is empty on a LogEvent built directly like this), so it's a deterministic way to force
        // an oversized payload here.
        await sink.EmitAsync(
            MakeEvent(LogLevel.Error, "boom", ex: new InvalidOperationException(new string('x', 2000))),
            CancellationToken.None);

        var bytes = producer.Produced[0].Message.Value;
        bytes.Length.Should().BeLessThanOrEqualTo(700);

        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(bytes);
        json!["@x"].GetString().Should().Contain("(truncated)");
    }

    [Fact]
    public async Task EmitAsync_MaxMessageBytesBudgetAccountsForKeyAndHeaders()
    {
        // MaxMessageBytes caps the whole on-wire message (key + headers + value), the same total
        // the broker's message.max.bytes counts — not just the JSON value in isolation. A large
        // partition key plus headers-on should eat into the budget Serialize gets, so the combined
        // size stays within MaxMessageBytes even though nothing here is "oversized" on its own.
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            Producer = producer,
            MaxMessageBytes = 400,
            PartitionKey = _ => new string('k', 150),
        });

        await sink.EmitAsync(
            MakeEvent(LogLevel.Error, "boom", ex: new InvalidOperationException(new string('x', 2000))),
            CancellationToken.None);

        var message = producer.Produced[0].Message;
        var keyBytes = Encoding.UTF8.GetByteCount(message.Key!);
        var headerBytes = message.Headers!.Sum(h => Encoding.UTF8.GetByteCount(h.Key) + h.GetValueBytes().Length);

        (keyBytes + headerBytes + message.Value.Length).Should().BeLessThanOrEqualTo(400,
            "the budget handed to Serialize must already have the key/header overhead subtracted, " +
            "so the combined on-wire message — not just the JSON value — stays under MaxMessageBytes");
    }

    [Fact]
    public async Task EmitAsync_ShrinksExceptionPastFixedFloor_WhenNothingElseIsDroppable()
    {
        // Same shape as the test above (a big key, an exception, no structured properties to drop),
        // but with a budget so tight that the old fixed 500-char @x floor could never have fit no
        // matter what the key/header accounting subtracted (500+ truncated chars alone dwarfs the
        // ~75-byte value budget this leaves once a 300-byte key and headers come out of 400). This
        // pins down the adaptive final shrink pass: @x gives up its fixed floor and keeps shrinking
        // — all the way to empty — rather than ShrinkToFit returning an over-budget result unchanged.
        // (Not asserting a specific total-bytes bound here — the exact envelope size, i.e. the other
        // reserved fields' overhead once @x is emptied, isn't pinned down by this test; what matters
        // is that the mechanism actually engages and drives @x to its floor instead of stopping early.)
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            Producer = producer,
            MaxMessageBytes = 400,
            PartitionKey = _ => new string('k', 300),
        });

        await sink.EmitAsync(
            MakeEvent(LogLevel.Error, "boom", ex: new InvalidOperationException(new string('x', 2000))),
            CancellationToken.None);

        var message = producer.Produced[0].Message;
        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(message.Value);

        json!["@x"].GetString().Should().BeEmpty(
            "with a 300-byte key eating most of the budget and no structured properties to drop, " +
            "the only way to keep shrinking is past the old fixed 500-char floor, down to empty");
        json.Should().NotContainKey("@droppedProperties",
            "there were no non-reserved structured properties on this event, so the drop step had nothing to do");
    }

    [Fact]
    public async Task EmitAsync_DropsLargestProperties_WhenStillOverBudgetAfterTruncation()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            Producer = producer,
            MaxMessageBytes = 400,
        });

        // A single oversized structured property, too big to fix by truncating @m/@x alone.
        var evt = new LogEvent(LogLevel.Error, "msg {Blob}", [new string('b', 5000)], null, "MyApp");
        await sink.EmitAsync(evt, CancellationToken.None);

        var bytes = producer.Produced[0].Message.Value;
        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(bytes);
        json!.Should().ContainKey("@droppedProperties");
        json["@droppedProperties"].EnumerateArray().Select(e => e.GetString()).Should().Contain("Blob");
    }

    [Fact]
    public async Task EmitAsync_DoesNotTruncate_WhenMaxMessageBytesIsNull()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        var bigValue = new string('b', 5000);
        var evt = new LogEvent(LogLevel.Information, "msg {Blob}", [bigValue], null, "MyApp");
        await sink.EmitAsync(evt, CancellationToken.None);

        var json = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(producer.Produced[0].Message.Value);
        json!["Blob"].GetString().Should().Be(bigValue);
        json.Should().NotContainKey("@droppedProperties");
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsTrue_WhenBootstrapServersIsEmptyAndProducerIsSupplied()
    {
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = new FakeKafkaProducer() });

        var result = await sink.TestConnectionAsync(ct: TestContext.Current.CancellationToken);

        result.Should().BeTrue("there's nothing to check without a BootstrapServers value, so a supplied Producer is trusted as-is");
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsFalse_WhenBrokerIsUnreachable()
    {
        // Nothing listens on localhost:1 (a reserved, unprivileged-unfriendly port), so this fails
        // fast with a connection error rather than timing out — no real Kafka cluster needed.
        await using var sink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "myapp-logs",
            BootstrapServers = "localhost:1",
        });

        var result = await sink.TestConnectionAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        result.Should().BeFalse();
    }

    // ── Native AOT serialization regression coverage ──────────────────────────
    // KafkaLogSink used to serialize via JsonSerializer on a boxed Dictionary<string, object?>,
    // which throws under Native AOT (see Serialize's AOT note). These tests exercise the
    // Utf8JsonWriter-based replacement, asserting the correct JsonValueKind for each type branch
    // (not just a string-contains check) so a value silently serialized as the wrong kind, or a
    // precision-losing numeric conversion, would be caught.

    [Fact]
    public async Task EmitAsync_HighPrecisionDecimalProperty_NoPrecisionLoss()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.EmitAsync(
            new LogEvent(LogLevel.Information, "Amount {Amount}", [123456789012345.123456789m], null, "MyApp.Billing"),
            CancellationToken.None);

        using var doc = JsonDocument.Parse(producer.Produced[0].Message.Value);
        doc.RootElement.GetProperty("Amount").GetDecimal().Should().Be(123456789012345.123456789m);
    }

    [Fact]
    public async Task EmitAsync_BoolAndNullProperties_WrittenAsCorrectJsonKind()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.EmitAsync(
            new LogEvent(LogLevel.Information, "Flag {Flag} Note {Note}", [true, null], null, "MyApp"),
            CancellationToken.None);

        using var doc = JsonDocument.Parse(producer.Produced[0].Message.Value);
        doc.RootElement.GetProperty("Flag").ValueKind.Should().Be(JsonValueKind.True);
        doc.RootElement.GetProperty("Note").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task EmitAsync_ListProperty_WrittenAsJsonArray()
    {
        var producer = new FakeKafkaProducer();
        var sink = new KafkaLogSink(new KafkaLogSinkOptions { Topic = "myapp-logs", Producer = producer });

        await sink.EmitAsync(
            new LogEvent(LogLevel.Information, "Tags {Tags}", [new List<string> { "a", "b", "c" }], null, "MyApp"),
            CancellationToken.None);

        using var doc = JsonDocument.Parse(producer.Produced[0].Message.Value);
        var tags = doc.RootElement.GetProperty("Tags");
        tags.ValueKind.Should().Be(JsonValueKind.Array);
        tags.EnumerateArray().Select(e => e.GetString()).Should().Equal("a", "b", "c");
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static LogEvent MakeEvent(LogLevel level, string msg, string category = "SinkSharp.Tests.MyService", Exception? ex = null)
        => new(level, msg, [], ex, category);
}
