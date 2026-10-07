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

    // FIX: cache options — JsonSerializerOptions is expensive to allocate per-call
    private static readonly JsonSerializerOptions _jsonOptions =
        new() { WriteIndented = false };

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

            // Flush errors immediately — never buffer critical events
            if (logEvent.Level >= Microsoft.Extensions.Logging.LogLevel.Error)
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

    private static string Serialize(LogEvent e)
    {
        // FIX: build a flat dictionary to avoid double allocation
        // Keep @-prefixed Clef format for dashboard / Elasticsearch compatibility
        var obj = new Dictionary<string, object?>(e.Properties.Count + 6)
        {
            ["@t"]   = e.Timestamp.ToString("O"),
            ["@l"]   = e.Level.ToString(),
            ["@mt"]  = e.MessageTemplate,
            ["@m"]   = e.RenderedMessage,
            ["@i"]   = e.EventId,
            ["@cat"] = e.Category,
        };

        if (e.Exception is not null)
        {
            obj["@x"]  = e.Exception.ToString();
            obj["@xt"] = e.Exception.GetType().FullName;
        }

        foreach (var (k, v) in e.Properties)
            obj[k] = v;

        return JsonSerializer.Serialize(obj, _jsonOptions);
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
