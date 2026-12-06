using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Sinks.Kafka;

namespace SinkSharp.Benchmarks;

/// <summary>
/// Measures allocation and raw throughput of <c>KafkaLogSink.EmitAsync</c> in isolation — a
/// no-op <see cref="IProducer{TKey,TValue}"/> completes every <c>ProduceAsync</c> call
/// immediately with a single cached, pre-completed <see cref="Task{TResult}"/>, so no real
/// broker is involved and nothing the fake itself does shows up in the allocation count. What's
/// measured is purely <c>KafkaLogSink</c>'s own <c>Serialize</c>/<c>BuildHeaders</c>/
/// <c>Message</c>-construction cost.
///
/// <para>
/// This is the benchmark both review passes agreed should come before touching
/// <see cref="System.Buffers.ArrayPool{T}"/> in the serialization path (see <c>KafkaLogSink</c>'s
/// XML doc and the Kafka package README's "Batching and throughput" section) — optimize only if
/// these numbers justify it, not just to look consistent with <c>SinkSharp.Sinks.OpenTelemetry</c>'s
/// own <c>ArrayPool</c> pass.
/// </para>
/// </summary>
[MemoryDiagnoser]
[Config(typeof(KafkaBenchmarkConfig))]
public class KafkaSinkAllocationBenchmark
{
    private KafkaLogSink _noPropsSink      = null!;
    private KafkaLogSink _threePropsSink   = null!;
    private KafkaLogSink _withExceptionSink = null!;
    private KafkaLogSink _noHeadersSink    = null!;

    [GlobalSetup]
    public void Setup()
    {
        _noPropsSink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "bench",
            Producer = new NoOpKafkaProducer(),
        });

        _threePropsSink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "bench",
            Producer = new NoOpKafkaProducer(),
        });

        _withExceptionSink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "bench",
            Producer = new NoOpKafkaProducer(),
        });

        _noHeadersSink = new KafkaLogSink(new KafkaLogSinkOptions
        {
            Topic = "bench",
            Producer = new NoOpKafkaProducer(),
            IncludeHeaders = false,
        });
    }

    [Benchmark(Description = "Kafka sink — 0 properties, headers on", Baseline = true)]
    public ValueTask NoProps()
        => _noPropsSink.EmitAsync(new LogEvent(
            LogLevel.Information, "Application started", [], null, "Bench.Kafka"));

    [Benchmark(Description = "Kafka sink — 3 properties, headers on")]
    public ValueTask ThreeProps()
        => _threePropsSink.EmitAsync(new LogEvent(
            LogLevel.Information, "Order {OrderId} placed by {UserId} for {Amount}",
            ["ord-999", "usr-42", 149.99m], null, "Bench.Kafka"));

    [Benchmark(Description = "Kafka sink — with exception")]
    public ValueTask WithException()
        => _withExceptionSink.EmitAsync(new LogEvent(
            LogLevel.Error, "boom", [],
            new InvalidOperationException("simulated failure for benchmarking"), "Bench.Kafka"));

    [Benchmark(Description = "Kafka sink — 3 properties, headers off")]
    public ValueTask NoHeaders()
        => _noHeadersSink.EmitAsync(new LogEvent(
            LogLevel.Information, "Order {OrderId} placed by {UserId} for {Amount}",
            ["ord-999", "usr-42", 149.99m], null, "Bench.Kafka"));
}

/// <summary>
/// Completes every <c>ProduceAsync</c> call immediately via one cached, pre-completed
/// <see cref="Task{TResult}"/> — no real I/O, and no per-call allocation of its own, so this
/// benchmark attributes every allocation it sees to <c>KafkaLogSink</c>, not to the fake.
/// Every other interface member throws, since <c>KafkaLogSink</c> never calls them.
/// </summary>
file sealed class NoOpKafkaProducer : IProducer<string?, byte[]>
{
    private static readonly Task<DeliveryResult<string?, byte[]>> Completed =
        Task.FromResult(new DeliveryResult<string?, byte[]> { Status = PersistenceStatus.Persisted });

    public Handle Handle => throw new NotSupportedException();
    public string Name => "noop-kafka-producer";

    public int AddBrokers(string brokers) => throw new NotSupportedException();
    public void SetSaslCredentials(string username, string password) => throw new NotSupportedException();

    public void AbortTransaction() => throw new NotSupportedException();
    public void AbortTransaction(TimeSpan timeout) => throw new NotSupportedException();
    public void BeginTransaction() => throw new NotSupportedException();
    public void CommitTransaction() => throw new NotSupportedException();
    public void CommitTransaction(TimeSpan timeout) => throw new NotSupportedException();
    public void InitTransactions(TimeSpan timeout) => throw new NotSupportedException();

    public void SendOffsetsToTransaction(
        IEnumerable<TopicPartitionOffset> offsets, IConsumerGroupMetadata groupMetadata, TimeSpan timeout)
        => throw new NotSupportedException();

    public int Poll(TimeSpan timeout) => 0;
    public void Flush(CancellationToken cancellationToken = default) { }
    public int Flush(TimeSpan timeout) => 0;

    public void Produce(
        TopicPartition topicPartition, Message<string?, byte[]> message,
        Action<DeliveryReport<string?, byte[]>>? deliveryHandler = null)
        => throw new NotSupportedException();

    public void Produce(
        string topic, Message<string?, byte[]> message,
        Action<DeliveryReport<string?, byte[]>>? deliveryHandler = null)
        => throw new NotSupportedException();

    public Task<DeliveryResult<string?, byte[]>> ProduceAsync(
        TopicPartition topicPartition, Message<string?, byte[]> message, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();

    public Task<DeliveryResult<string?, byte[]>> ProduceAsync(
        string topic, Message<string?, byte[]> message, CancellationToken cancellationToken = default)
        => Completed;

    public void Dispose() { }
}

/// <summary>
/// Same columns/diagnoser as the shared <c>BenchmarkConfig</c> used by every other benchmark in
/// this project, but with its own <c>Job</c> — this benchmark's per-operation cost (hundreds of ns
/// to a few µs, no real I/O) is far smaller than the HotPath/Concurrent/Backpressure/AsyncWrapper
/// benchmarks the shared config was tuned for.
///
/// <para>
/// A first attempt just raised <c>InvocationCount</c> from the shared config's 1024 to 65536.
/// That backfired: the real run showed each scenario's measured per-operation time <em>decaying</em>
/// from ~2–3 µs down to a stable ~0.5–0.7 µs partway through the measured ("Actual") iterations —
/// a .NET tiered-JIT/OSR promotion happening mid-measurement, not timing noise. With only
/// <c>WarmupCount = 3</c> (3 × 65536 ≈ 197K warmup calls), the method apparently hadn't finished
/// promoting to fully-optimized code by the time measurement started, so the promotion completed
/// partway through the measured iterations instead — blending unoptimized and optimized samples
/// into one "Mean" with a reported margin as high as ~99% of that mean. It also still didn't clear
/// BenchmarkDotNet's 100 ms-per-iteration floor (33–48 ms observed), because the steady-state
/// per-op cost turned out to be far lower than the ~2–2.8 µs the first (1024-invocation) run saw.
/// </para>
///
/// <para>
/// The fix here raises <b>both</b> knobs: <c>WarmupCount = 6</c> at 262144 invocations/iteration is
/// ≈1.57M warmup calls — comfortably past the point (≈520K total calls) where the transition was
/// observed to complete last run — so the JIT promotion finishes during warmup, not during
/// measurement. <c>InvocationCount = 262144</c> (16384 × the existing <c>UnrollFactor</c> of 16)
/// also keeps every scenario's iteration time safely above 100 ms even at the faster, fully-promoted
/// steady-state cost (~135–185 ms at ~0.5–0.7 µs/op), rather than only clearing it at the slower,
/// not-yet-promoted cost the first attempt assumed throughout.
/// </para>
///
/// <para>
/// None of this bears on the <c>Allocated</c> column <see cref="KafkaSinkAllocationBenchmark"/> is
/// really here for — BenchmarkDotNet's <see cref="MemoryDiagnoser"/> counts bytes via a
/// GC-allocated-bytes counter sampled once per batch, not derived from wall-clock duration, so the
/// allocation figures were already accurate and consistent across every run of this benchmark
/// (unoptimized-JIT run, mid-transition run, and this one alike).
/// </para>
///
/// <para>
/// A benchmark-local config, not a change to the shared <c>BenchmarkConfig</c>, so the other four
/// benchmark classes in this project keep their existing (and, for their own per-op cost, already
/// adequate) iteration length.
/// </para>
/// </summary>
file sealed class KafkaBenchmarkConfig : ManualConfig
{
    public KafkaBenchmarkConfig()
    {
        AddJob(Job.Default
            .WithWarmupCount(6)
            .WithIterationCount(10)
            .WithInvocationCount(262_144).WithUnrollFactor(16));

        AddColumn(StatisticColumn.P95);
        AddColumn(StatisticColumn.Max);
        AddDiagnoser(MemoryDiagnoser.Default);
    }
}
