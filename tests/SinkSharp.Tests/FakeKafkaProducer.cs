using Confluent.Kafka;

namespace SinkSharp.Tests;

/// <summary>
/// Minimal fake <see cref="IProducer{TKey,TValue}"/> for <c>KafkaLogSink</c> tests — records
/// every produced message so assertions can inspect the topic/key/payload without a real
/// broker. Only the members <c>KafkaLogSink</c> actually calls (<see cref="ProduceAsync"/>,
/// <see cref="Flush(TimeSpan)"/>, <see cref="Dispose"/>) do real work; everything else on the
/// interface throws <see cref="NotSupportedException"/> if exercised, since the sink never
/// calls it.
/// </summary>
internal sealed class FakeKafkaProducer : IProducer<string?, byte[]>
{
    public List<(string Topic, Message<string?, byte[]> Message)> Produced { get; } = [];

    /// <summary>Set to make <see cref="ProduceAsync(string,Message{string?,byte[]},CancellationToken)"/> throw, simulating a broker rejection.</summary>
    public Exception? ThrowOnProduce { get; set; }

    public int FlushTimeoutCallCount { get; private set; }
    public int FlushTokenCallCount { get; private set; }
    public bool Disposed { get; private set; }

    public Handle Handle => throw new NotSupportedException();
    public string Name => "fake-kafka-producer";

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

    public void Flush(CancellationToken cancellationToken = default) => FlushTokenCallCount++;

    public int Flush(TimeSpan timeout)
    {
        FlushTimeoutCallCount++;
        return 0;
    }

    public void Produce(
        TopicPartition topicPartition,
        Message<string?, byte[]> message,
        Action<DeliveryReport<string?, byte[]>>? deliveryHandler = null)
        => throw new NotSupportedException("KafkaLogSink always uses the topic-name overload.");

    public void Produce(
        string topic,
        Message<string?, byte[]> message,
        Action<DeliveryReport<string?, byte[]>>? deliveryHandler = null)
        => throw new NotSupportedException("KafkaLogSink always uses the async overload.");

    public Task<DeliveryResult<string?, byte[]>> ProduceAsync(
        TopicPartition topicPartition, Message<string?, byte[]> message, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("KafkaLogSink always uses the topic-name overload.");

    public Task<DeliveryResult<string?, byte[]>> ProduceAsync(
        string topic, Message<string?, byte[]> message, CancellationToken cancellationToken = default)
    {
        if (ThrowOnProduce is not null) throw ThrowOnProduce;

        Produced.Add((topic, message));

        return Task.FromResult(new DeliveryResult<string?, byte[]>
        {
            Topic = topic,
            Message = message,
            Status = PersistenceStatus.Persisted,
        });
    }

    public void Dispose() => Disposed = true;
}
