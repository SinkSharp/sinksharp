using System.Buffers;
using System.Text;
using System.Text.Json;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.File;

/// <summary>
/// Writes structured JSON log lines to a rolling daily file.
/// Format: logs/myapp-2026-10-05.jsonl — one valid JSON object per line.
///
/// Errors flush immediately. Info/Debug flush on a 500ms timer or on FlushAsync.
/// </summary>
/// <summary>Writes structured log events as daily rolling JSONL files.</summary>
public sealed class RollingFileSink : ISink, IAsyncDisposable
{
    private readonly string _directory;
    private readonly string _appName;
    private StreamWriter?   _writer;
    private DateOnly        _currentDate;
    private readonly SemaphoreSlim _semaphore = new(1, 1);

    // Reused across EmitAsync calls under _semaphore (one writer at a time *for this instance*) —
    // avoids a fresh Utf8JsonWriter/buffer allocation per log event. Growable; never shrunk.
    // Instance field, not static: a static buffer here would let two separate RollingFileSink
    // instances (e.g. one per directory/app name) race on the same buffer, each guarded only by
    // its own _semaphore — the old per-call JsonSerializer.Serialize had no such sharing to get wrong.
    private readonly ArrayBufferWriter<byte> _buffer = new(512);

    /// <inheritdoc/>
    public string Name => "File";

    /// <summary>Creates a rolling file sink.</summary>
    /// <param name="directory">Directory for log files.</param>
    /// <param name="appName">App name prefix for log file names.</param>
    public RollingFileSink(string directory, string appName)
    {
        _directory = directory;
        _appName   = appName;
        Directory.CreateDirectory(directory);
    }

    /// <inheritdoc/>
    public async ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try
        {
            await EnsureWriterAsync();
            await _writer!.WriteLineAsync(Serialize(logEvent).AsMemory(), ct);
            // Always flush — log events must be visible on disk immediately.
            // The drainer thread is async so this never blocks callers.
            await _writer.FlushAsync(ct);
        }
        finally { _semaphore.Release(); }
    }

    /// <inheritdoc/>
    public async ValueTask FlushAsync(CancellationToken ct = default)
    {
        await _semaphore.WaitAsync(ct);
        try { if (_writer is not null) await _writer.FlushAsync(ct); }
        finally { _semaphore.Release(); }
    }

    private async Task EnsureWriterAsync()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (_writer is not null && today == _currentDate) return;

        if (_writer is not null)
        {
            await _writer.FlushAsync();
            await _writer.DisposeAsync();
        }

        _currentDate = today;
        var path = Path.Combine(_directory, $"{_appName}-{today:yyyy-MM-dd}.jsonl");
        _writer = new StreamWriter(path, append: true, System.Text.Encoding.UTF8)
        {
            AutoFlush = false
        };
    }

    // AOT NOTE: this used to build a Dictionary<string, object?> and hand it to
    // JsonSerializer.Serialize(object). That only works via System.Text.Json's reflection-based
    // contract resolver, which has to inspect each boxed property value's *runtime* type to find
    // its JsonTypeInfo. Under Native AOT there is no reflection metadata for a type that wasn't
    // statically referenced (a user's own property value — `int`, a custom enum, a record, anything)
    // just because it got boxed into a Dictionary<string, object?> at runtime, so this threw
    // System.NotSupportedException: "Serialization and deserialization of 'System.Object' instances
    // is not supported" the first time EmitAsync ran in an AOT-published app — not at compile time,
    // since the trimmer doesn't see property *values*, only declared types. Writing the JSON
    // ourselves with Utf8JsonWriter avoids JsonSerializer's type-resolution path entirely: every
    // branch below only ever calls Write*Value with a type System.Text.Json's low-level writer
    // handles natively (no reflection, no JsonTypeInfo lookup), so it needs no JsonSerializerContext
    // and keeps working unchanged under full trimming/AOT.
    private string Serialize(LogEvent e)
    {
        _buffer.Clear();
        using (var writer = new Utf8JsonWriter(_buffer))
        {
            writer.WriteStartObject();

            // Keep the @-prefixed Clef-style field names for dashboard / Elasticsearch compatibility.
            writer.WriteString("@t",   e.Timestamp.ToString("O"));
            writer.WriteString("@l",   e.Level.ToString());
            writer.WriteString("@mt",  e.MessageTemplate);
            writer.WriteString("@m",   e.RenderedMessage);
            writer.WriteString("@i",   e.EventId);
            writer.WriteString("@cat", e.Category);

            if (e.Exception is not null)
            {
                writer.WriteString("@x",  e.Exception.ToString());
                writer.WriteString("@xt", e.Exception.GetType().FullName);
            }

            foreach (var (k, v) in e.Properties)
            {
                // A user property could collide with one of the @-prefixed fields above
                // (e.g. a log call with a {t} or {l} token) — last write wins either way under
                // JSON's "later key wins" convention, same behavior as the old Dictionary version.
                WritePropertyValue(writer, k, v);
            }

            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(_buffer.WrittenSpan);
    }

    /// <summary>
    /// Writes one property's value by its concrete runtime type, reflection-free — see the AOT
    /// note on <see cref="Serialize"/>. Anything not recognized below falls back to
    /// <see cref="object.ToString"/>, same as the old serializer would effectively have produced
    /// for a type <c>System.Text.Json</c> couldn't otherwise resolve.
    /// </summary>
    private static void WritePropertyValue(Utf8JsonWriter writer, string key, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNull(key);
                break;
            case string s:
                writer.WriteString(key, s);
                break;
            case bool b:
                writer.WriteBoolean(key, b);
                break;
            // Each numeric type uses Utf8JsonWriter's own overload for that exact type (it has
            // one for every case below) rather than widening through Convert.ToInt64/ToDouble —
            // the first draft of this fix widened decimal to double before writing it, which is a
            // real precision loss for a decimal with more significant digits than double can hold
            // (double: ~15-17; decimal: up to 28-29) — e.g. a logged financial amount with enough
            // decimal places could come out rounded. Writing each type through its native overload
            // means this now has exactly the same precision as the original JsonSerializer-based code.
            case byte v8:   writer.WriteNumber(key, v8);  break;
            case sbyte v8:  writer.WriteNumber(key, v8);  break;
            case short v16: writer.WriteNumber(key, v16); break;
            case ushort v16:writer.WriteNumber(key, v16); break;
            case int v32:   writer.WriteNumber(key, v32); break;
            case uint v32:  writer.WriteNumber(key, v32); break;
            case long v64:  writer.WriteNumber(key, v64); break;
            case ulong v64: writer.WriteNumber(key, v64); break;
            case float vf:  writer.WriteNumber(key, vf);  break;
            case double vd: writer.WriteNumber(key, vd);  break;
            case decimal vm:writer.WriteNumber(key, vm);  break;
            case DateTime dt:
                writer.WriteString(key, dt.ToString("O"));
                break;
            case DateTimeOffset dto:
                writer.WriteString(key, dto.ToString("O"));
                break;
            case TimeSpan ts:
                writer.WriteString(key, ts.ToString());
                break;
            case Guid g:
                writer.WriteString(key, g.ToString());
                break;
            case Enum:
                writer.WriteString(key, value.ToString());
                break;
            case System.Collections.IEnumerable items:
                writer.WriteStartArray(key);
                foreach (var item in items) WriteArrayValue(writer, item);
                writer.WriteEndArray();
                break;
            default:
                writer.WriteString(key, value.ToString());
                break;
        }
    }

    private static void WriteArrayValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string s:
                writer.WriteStringValue(s);
                break;
            case bool b:
                writer.WriteBooleanValue(b);
                break;
            case byte v8:   writer.WriteNumberValue(v8);  break;
            case sbyte v8:  writer.WriteNumberValue(v8);  break;
            case short v16: writer.WriteNumberValue(v16); break;
            case ushort v16:writer.WriteNumberValue(v16); break;
            case int v32:   writer.WriteNumberValue(v32); break;
            case uint v32:  writer.WriteNumberValue(v32); break;
            case long v64:  writer.WriteNumberValue(v64); break;
            case ulong v64: writer.WriteNumberValue(v64); break;
            case float vf:  writer.WriteNumberValue(vf);  break;
            case double vd: writer.WriteNumberValue(vd);  break;
            case decimal vm:writer.WriteNumberValue(vm);  break;
            default:
                writer.WriteStringValue(value.ToString());
                break;
        }
    }

    /// <summary>Flushes and closes the current log file.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_writer is not null)
        {
            await _writer.FlushAsync();
            await _writer.DisposeAsync();
        }
        _semaphore.Dispose();
    }
}
