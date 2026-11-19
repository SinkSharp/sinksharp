using StackExchange.Redis;

namespace SinkSharp.Sinks.Dashboard.Redis;

/// <summary>
/// Configuration for <see cref="RedisStreamHistoryStore"/> — dashboard history kept in a Redis Stream.
/// </summary>
public sealed class RedisStreamHistoryOptions
{
    /// <summary>
    /// StackExchange.Redis connection string, e.g. <c>localhost:6379</c> or
    /// <c>my-cache.abc.cache.amazonaws.com:6379,ssl=true</c>.
    /// Ignored when <see cref="Multiplexer"/> is set.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// An existing connection to reuse instead of opening one from <see cref="ConnectionString"/>.
    /// The store never disposes a multiplexer it was given.
    /// </summary>
    public IConnectionMultiplexer? Multiplexer { get; set; }

    /// <summary>
    /// Redis key of the stream. Every app and pod using the same key shares one history;
    /// give each environment (and each app, if you want them separate) its own key.
    /// Default: <c>sinksharp:dashboard:logs</c>.
    /// </summary>
    public string StreamKey { get; set; } = "sinksharp:dashboard:logs";

    /// <summary>
    /// Events older than this are trimmed. Needs Redis 6.2+ / Valkey (<c>XTRIM MINID</c>);
    /// on older servers only <see cref="MaxLength"/> applies. Default: 7 days. 0 disables.
    /// </summary>
    public int RetentionDays { get; set; } = 7;

    /// <summary>
    /// Hard cap on the number of events kept, whatever their age — this is what bounds
    /// Redis memory. Roughly 0.5–1 KB per event, so the default of 100,000 is about
    /// 50–100 MB. Trimming is approximate (<c>MAXLEN ~</c>), so the stream can run
    /// slightly over.
    /// </summary>
    public int MaxLength { get; set; } = 100_000;

    /// <summary>Events written to Redis per pipelined batch. Default: 200.</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>
    /// Events held in memory while waiting to be written. When Redis is slow or down and
    /// this fills, the oldest queued events are dropped from history — logging itself
    /// and the live dashboard stream are never blocked. Default: 10,000.
    /// </summary>
    public int QueueCapacity { get; set; } = 10_000;

    /// <summary>How often age-based trimming runs. Default: 5 minutes.</summary>
    public TimeSpan TrimInterval { get; set; } = TimeSpan.FromMinutes(5);

    internal void Validate()
    {
        if (Multiplexer is null && string.IsNullOrWhiteSpace(ConnectionString))
            throw new ArgumentException(
                "Set RedisStreamHistoryOptions.ConnectionString (or Multiplexer).", nameof(ConnectionString));
        if (string.IsNullOrWhiteSpace(StreamKey))
            throw new ArgumentException("StreamKey must not be empty.", nameof(StreamKey));
        if (MaxLength < 1)      throw new ArgumentOutOfRangeException(nameof(MaxLength));
        if (BatchSize < 1)      throw new ArgumentOutOfRangeException(nameof(BatchSize));
        if (QueueCapacity < 1)  throw new ArgumentOutOfRangeException(nameof(QueueCapacity));
        if (RetentionDays < 0)  throw new ArgumentOutOfRangeException(nameof(RetentionDays));
        if (TrimInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(TrimInterval));
    }
}
