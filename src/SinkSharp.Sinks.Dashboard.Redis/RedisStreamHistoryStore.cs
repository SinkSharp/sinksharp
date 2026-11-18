using System.Text.Json;
using System.Threading.Channels;
using SinkSharp.Sinks.Dashboard.History;
using SinkSharp.Sinks.Dashboard.Models;
using StackExchange.Redis;

namespace SinkSharp.Sinks.Dashboard.Redis;

/// <summary>
/// Dashboard history in a Redis Stream.
///
/// Every pod appends to the same stream, so a browser that connects to any pod is
/// replayed the recent history of all of them, and that history survives restarts,
/// deployments and scale-in — which Pub/Sub (the SignalR backplane) cannot do.
///
/// Write path: <see cref="Append"/> only drops the event into a bounded in-memory queue;
/// a background task writes batches with pipelined <c>XADD</c>. The SinkSharp drainer
/// thread never waits on Redis, and a Redis outage costs history, not logging.
///
/// Retention: <c>MAXLEN ~</c> on every write (count cap) plus a periodic
/// <c>XTRIM MINID ~</c> (age cap). Whichever limit is hit first wins.
///
/// Read path: Streams are indexed by time only. Level / text / correlation filters are
/// applied by scanning backwards from the cursor, bounded per request by
/// <see cref="DashboardHistoryQuery.MaxScan"/>.
/// </summary>
public sealed class RedisStreamHistoryStore : IDashboardHistoryStore, IAsyncDisposable
{
    private const string FieldEvent = "e";   // JSON of DashboardLogEvent
    private const string FieldLevel = "l";   // short level, lets level filters skip deserialising

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RedisStreamHistoryOptions       _options;
    private readonly RedisKey                        _key;
    private readonly ConfigurationOptions?           _config;   // null when a Multiplexer was supplied
    private readonly Channel<DashboardLogEvent>      _queue;
    private readonly CancellationTokenSource         _cts = new();
    private readonly Lazy<Task<IConnectionMultiplexer>> _connection;
    private readonly Task                            _writeLoop;
    private readonly Task                            _trimLoop;

    private long _pending;              // queued or in flight
    private long _written;
    private long _dropped;
    private long _lastErrorLogTicks;
    private int  _minIdTrimUnsupported; // 1 once the server has rejected XTRIM MINID
    private int  _disposed;

    /// <summary>Creates the store. The Redis connection is opened lazily on first use.</summary>
    public RedisStreamHistoryStore(RedisStreamHistoryOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _options = options;
        _key     = options.StreamKey;

        // Parse now so a malformed connection string fails at startup, not silently later.
        if (options.Multiplexer is null)
        {
            _config = ConfigurationOptions.Parse(options.ConnectionString!);
            _config.AbortOnConnectFail = false;            // keep retrying in the background
            _config.ClientName ??= "SinkSharp.Dashboard.History";
        }

        _queue = Channel.CreateBounded<DashboardLogEvent>(
            new BoundedChannelOptions(options.QueueCapacity)
            {
                FullMode     = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            },
            itemDropped: _ =>
            {
                Interlocked.Decrement(ref _pending);
                Interlocked.Increment(ref _dropped);
            });

        _connection = new Lazy<Task<IConnectionMultiplexer>>(ConnectAsync);
        _writeLoop  = Task.Run(() => RunWriteLoopAsync(_cts.Token));
        _trimLoop   = Task.Run(() => RunTrimLoopAsync(_cts.Token));
    }

    /// <inheritdoc/>
    public string Name => "redis-streams";

    /// <inheritdoc/>
    public bool IsPersistent => true;

    /// <summary>Events written to the stream by this process.</summary>
    public long TotalWritten => Interlocked.Read(ref _written);

    /// <summary>Events this process dropped from history (queue overflow or repeated write failure).</summary>
    public long TotalDropped => Interlocked.Read(ref _dropped);

    // Explicit interface implementations: the public long properties above are unchanged
    // (anyone already reading RedisStreamHistoryStore.TotalWritten/TotalDropped directly is
    // unaffected); these wrap them as the nullable IDashboardHistoryStore contract so /stats
    // and /health can report real numbers through the interface, not just the always-true ping.
    long? IDashboardHistoryStore.TotalWritten => TotalWritten;
    long? IDashboardHistoryStore.TotalDropped => TotalDropped;

    /// <inheritdoc/>
    /// <remarks>
    /// Issues a real Redis <c>PING</c> with its own short timeout, independent of whatever
    /// the caller passes — a health check must never hang out to the library's 5 s command
    /// timeout. Connecting for the first time counts as part of the check: if nothing has
    /// talked to Redis yet, this is also what establishes that first connection. Never
    /// throws; any failure (not yet connected, connection down, timeout) returns <c>false</c>.
    /// </remarks>
    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));

            var mux = await _connection.Value.WaitAsync(timeout.Token).ConfigureAwait(false);
            await mux.GetDatabase().PingAsync().WaitAsync(timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ── write path ────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public void Append(DashboardLogEvent ev)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Interlocked.Increment(ref _pending);
        if (!_queue.Writer.TryWrite(ev))            // only false once the writer is completed
            Interlocked.Decrement(ref _pending);
    }

    private async Task RunWriteLoopAsync(CancellationToken ct)
    {
        var batch  = new List<DashboardLogEvent>(_options.BatchSize);
        var reader = _queue.Reader;

        try
        {
            while (await reader.WaitToReadAsync(ct).ConfigureAwait(false))
            {
                batch.Clear();
                while (batch.Count < _options.BatchSize && reader.TryRead(out var ev))
                    batch.Add(ev);

                await WriteBatchAsync(batch, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { /* shutdown */ }
    }

    /// <summary>
    /// Writes one batch. The XADDs are issued without awaiting each one, so they share
    /// round trips (StackExchange.Redis pipelines them). Failed entries are retried
    /// 1 s / 2 s / 4 s apart, then dropped from history.
    /// </summary>
    private async Task WriteBatchAsync(List<DashboardLogEvent> batch, CancellationToken ct)
    {
        var todo  = batch;
        var delay = TimeSpan.FromSeconds(1);

        for (var attempt = 0; todo.Count > 0; attempt++)
        {
            List<DashboardLogEvent>? failed = null;
            Exception? lastError = null;

            try
            {
                var db    = (await _connection.Value.ConfigureAwait(false)).GetDatabase();
                var tasks = new Task<RedisValue>[todo.Count];

                for (var i = 0; i < todo.Count; i++)
                {
                    var ev = todo[i];
                    tasks[i] = db.StreamAddAsync(
                        _key,
                        new[]
                        {
                            new NameValueEntry(FieldLevel, ev.LevelShort),
                            new NameValueEntry(FieldEvent, JsonSerializer.Serialize(ev, Json)),
                        },
                        messageId: null,
                        maxLength: _options.MaxLength,
                        useApproximateMaxLength: true);
                }

                for (var i = 0; i < tasks.Length; i++)
                {
                    try
                    {
                        await tasks[i].ConfigureAwait(false);
                        Interlocked.Increment(ref _written);
                        Interlocked.Decrement(ref _pending);
                    }
                    catch (Exception ex)
                    {
                        lastError = ex;
                        (failed ??= new List<DashboardLogEvent>()).Add(todo[i]);
                    }
                }
            }
            catch (Exception ex)
            {
                // Could not even get a connection / issue the commands: the whole batch failed.
                lastError = ex;
                failed    = todo;
            }

            if (failed is null) return;

            if (attempt >= 3 || ct.IsCancellationRequested)
            {
                Interlocked.Add(ref _pending, -failed.Count);
                Interlocked.Add(ref _dropped, failed.Count);
                LogError($"dropped {failed.Count} event(s) from history after retries", lastError);
                return;
            }

            LogError($"write failed for {failed.Count} event(s), retrying", lastError);
            try { await Task.Delay(delay, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { /* fall through: next pass drops them */ }
            delay += delay;
            todo   = failed;
        }
    }

    /// <inheritdoc/>
    public async ValueTask FlushAsync(CancellationToken ct = default)
    {
        // Bounded wait: at shutdown we would rather lose the tail of history than hang.
        var deadline = Environment.TickCount64 + 5_000;
        while (Interlocked.Read(ref _pending) > 0
               && Environment.TickCount64 < deadline
               && !ct.IsCancellationRequested)
        {
            try { await Task.Delay(20, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    // ── retention ─────────────────────────────────────────────────────────────

    private async Task RunTrimLoopAsync(CancellationToken ct)
    {
        if (_options.RetentionDays <= 0) return;

        try
        {
            using var timer = new PeriodicTimer(_options.TrimInterval);
            do
            {
                await TrimByAgeAsync().ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { /* shutdown */ }
    }

    private async Task TrimByAgeAsync()
    {
        if (Volatile.Read(ref _minIdTrimUnsupported) != 0) return;

        try
        {
            var db     = (await _connection.Value.ConfigureAwait(false)).GetDatabase();
            var cutoff = DateTimeOffset.UtcNow.AddDays(-_options.RetentionDays).ToUnixTimeMilliseconds();

            // Raw command so this works with any StackExchange.Redis 2.x/3.x.
            await db.ExecuteAsync("XTRIM", (RedisKey)_key, "MINID", "~", cutoff.ToString())
                    .ConfigureAwait(false);
        }
        catch (RedisServerException ex)
        {
            // Redis < 6.2 has no MINID. The MAXLEN cap on every write still bounds memory.
            Interlocked.Exchange(ref _minIdTrimUnsupported, 1);
            Console.Error.WriteLine(
                "[SinkSharp.Dashboard.Redis] Age-based retention is off: this server rejected " +
                $"XTRIM MINID ({ex.Message}). It needs Redis 6.2+ or Valkey. " +
                $"History is still capped at MaxLength = {_options.MaxLength:N0} events.");
        }
        catch (Exception ex)
        {
            LogError("age-based trim failed (will retry)", ex);
        }
    }

    // ── read path ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<DashboardHistoryPage> QueryAsync(DashboardHistoryQuery query, CancellationToken ct = default)
    {
        var db = (await _connection.Value.WaitAsync(ct).ConfigureAwait(false)).GetDatabase();

        // Stream IDs are "<redis-server-ms>-<seq>". An ID without "-<seq>" is completed by
        // Redis to the lowest sequence as a range start and the highest as a range end.
        // (Assigned with "if", not "?:" — a conditional would type the null branch as a
        //  null string and wrap it in a non-null RedisValue?, which the client rejects.)
        RedisValue? min = null;
        if (query.From is { } from)
            min = from.ToUnixTimeMilliseconds().ToString();

        RedisValue? max = null;
        if (!string.IsNullOrEmpty(query.Cursor))
            max = Previous(query.Cursor);
        if (query.To is { } to)
        {
            // Events are stamped by the app and reach Redis a moment later, so stream time
            // runs slightly behind event time. Read a little past "to"; the exact check is
            // done on the event's own timestamp in query.Matches.
            var toMs = to.AddMinutes(1).ToUnixTimeMilliseconds();
            if (max is null || toMs < MillisOf(max.Value.ToString()))
                max = toMs.ToString();
        }

        var want    = Math.Max(query.Count, 0);
        var chunk   = Math.Clamp(want * 2, 100, 1000);
        var matches = new List<DashboardLogEvent>(Math.Min(want, 1000));
        var scanned = 0;
        var hasMore = true;
        string? cursor = query.Cursor;

        while (matches.Count < want && scanned < query.MaxScan)
        {
            ct.ThrowIfCancellationRequested();

            var take    = Math.Min(chunk, query.MaxScan - scanned);
            // WaitAsync: StackExchange.Redis commands take no token; without this a caller's
            // timeout would not be honoured while Redis is unreachable (5 s command timeout).
            var entries = await db.StreamRangeAsync(_key, min, max, take, Order.Descending)
                                  .WaitAsync(ct).ConfigureAwait(false);

            if (entries.Length == 0) { hasMore = false; break; }

            var stoppedEarly = false;
            foreach (var entry in entries)
            {
                scanned++;
                cursor = entry.Id.ToString();

                if (TryRead(entry, query, out var ev))
                    matches.Add(ev);

                if (matches.Count >= want) { stoppedEarly = true; break; }
            }

            if (stoppedEarly) break;                               // page full; older entries remain unknown → hasMore
            if (entries.Length < take) { hasMore = false; break; } // reached the start of the stream / "from"

            max = Previous(cursor!);
        }

        return new DashboardHistoryPage
        {
            Events     = matches,
            Cursor     = cursor,
            HasMore    = hasMore,
            Scanned    = scanned,
            Store      = Name,
            Persistent = true,
        };
    }

    private static bool TryRead(StreamEntry entry, DashboardHistoryQuery query, out DashboardLogEvent ev)
    {
        ev = null!;
        RedisValue json = RedisValue.Null, level = RedisValue.Null;

        foreach (var field in entry.Values)
        {
            if (field.Name == FieldEvent)      json  = field.Value;
            else if (field.Name == FieldLevel) level = field.Value;
        }

        if (json.IsNullOrEmpty) return false;

        // Cheap reject on the level field before paying for JSON.
        if (!level.IsNullOrEmpty && !query.MatchesLevel(null, level.ToString())
                                 && !query.MatchesLevel(FullLevel(level.ToString()), null))
            return false;

        try
        {
            var parsed = JsonSerializer.Deserialize<DashboardLogEvent>(json.ToString(), Json);
            if (parsed is null || !query.Matches(parsed)) return false;
            ev = parsed;
            return true;
        }
        catch (JsonException)
        {
            return false;   // entry not written by SinkSharp, or corrupt — skip it
        }
    }

    private static string? FullLevel(string levelShort) => levelShort switch
    {
        "INF" => "Information",
        "WRN" => "Warning",
        "ERR" => "Error",
        "CRT" => "Critical",
        "DBG" => "Debug",
        "TRC" => "Trace",
        _     => null,
    };

    /// <summary>The largest stream ID strictly below <paramref name="id"/> (an exclusive upper bound for any Redis 5+).</summary>
    internal static string Previous(string id)
    {
        var dash = id.IndexOf('-');
        var ms   = ulong.Parse(dash < 0 ? id : id[..dash]);
        var seq  = dash < 0 ? 0UL : ulong.Parse(id[(dash + 1)..]);

        if (seq > 0) return $"{ms}-{seq - 1}";
        if (ms  > 0) return $"{ms - 1}-{ulong.MaxValue}";
        return "0-0";
    }

    private static long MillisOf(string id)
    {
        var dash = id.IndexOf('-');
        return long.Parse(dash < 0 ? id : id[..dash]);
    }

    // ── plumbing ──────────────────────────────────────────────────────────────

    private async Task<IConnectionMultiplexer> ConnectAsync()
    {
        if (_options.Multiplexer is not null) return _options.Multiplexer;
        return await ConnectionMultiplexer.ConnectAsync(_config!).ConfigureAwait(false);
    }

    /// <summary>Writes to stderr at most once every 30 s so a Redis outage cannot flood the console.</summary>
    private void LogError(string what, Exception? ex)
    {
        var now  = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastErrorLogTicks);
        if (last != 0 && now - last < 30_000) return;
        if (Interlocked.CompareExchange(ref _lastErrorLogTicks, now, last) != last) return;

        var message = ex?.Message ?? string.Empty;
        if (message.Length > 200) message = message[..200] + "...";   // StackExchange.Redis messages run to a page; ASCII so Windows consoles show it cleanly

        Console.Error.WriteLine(
            $"[SinkSharp.Dashboard.Redis] History {what}: {ex?.GetType().Name}: {message}");
    }

    /// <summary>Flushes queued events, stops the background tasks and closes a connection this store opened.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _queue.Writer.TryComplete();
        await FlushAsync().ConfigureAwait(false);

        _cts.Cancel();
        try { await Task.WhenAll(_writeLoop, _trimLoop).ConfigureAwait(false); }
        catch (OperationCanceledException) { }

        if (_options.Multiplexer is null && _connection.IsValueCreated)
        {
            try { (await _connection.Value.ConfigureAwait(false)).Dispose(); }
            catch { /* connection never came up */ }
        }

        _cts.Dispose();
    }
}
