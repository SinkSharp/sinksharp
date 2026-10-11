using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.Console;

/// <summary>
/// Coloured, structured console sink for SinkSharp.
///
/// Always async — writes on the background drainer thread.
/// No blocking, no async wrapper needed (unlike Serilog.Sinks.Console).
///
/// Default output format:
///   10:42:01.123 [ERR] MyApp.OrderService › Unhandled exception (correlation: abc-123)
///   SourceContext: MyApp.OrderService  Environment: Production  CorrelationId: abc-123
///   System.NullReferenceException: Object ref not set...
///
/// Customise via constructor:
///   new ColoredConsoleSink(showFullCategory: true, showSourceContext: true)
/// </summary>
public sealed class ColoredConsoleSink : ISink
{
    private readonly bool _showFullCategory;
    private readonly bool _showSourceContext;
    private readonly string? _outputTemplate;

    // Properties to suppress from the key-value line (already shown in header)
    private static readonly HashSet<string> _suppressedProps =
        new(StringComparer.OrdinalIgnoreCase)
        { "MachineName", "AppName", "Application" };

    /// <summary>
    /// Creates a <see cref="ColoredConsoleSink"/>.
    /// </summary>
    /// <param name="showFullCategory">
    /// When <c>true</c>, shows the full category name (e.g. <c>MyApp.Services.OrderService</c>).
    /// When <c>false</c> (default), shows only the last segment (e.g. <c>OrderService</c>).
    /// Equivalent to Serilog's <c>{SourceContext}</c> in the output template.
    /// </param>
    /// <param name="showSourceContext">
    /// When <c>true</c>, includes <c>SourceContext</c> in the properties line
    /// so the full category is always traceable even in short-category mode.
    /// Default: <c>false</c>.
    /// </param>
    /// <param name="outputTemplate">
    /// Reserved for future use — custom output templates.
    /// </param>
    public ColoredConsoleSink(
        bool showFullCategory   = false,
        bool showSourceContext  = false,
        string? outputTemplate  = null)
    {
        _showFullCategory  = showFullCategory;
        _showSourceContext = showSourceContext;
        _outputTemplate    = outputTemplate;
    }

    /// <inheritdoc/>
    public string Name => "Console";

    private static readonly object _lock = new();

    /// <inheritdoc/>
    /// <remarks>
    /// Always executes on the SinkSharp background drainer thread.
    /// Console writes are never on the caller thread — no blocking, no bottleneck.
    /// This is the default behaviour; no async wrapper (like Serilog.Sinks.Async) is needed.
    /// </remarks>
    public ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        lock (_lock)
        {
            // ── Header line ────────────────────────────────────────────────
            WriteTimestamp(logEvent.Timestamp);
            WriteLevel(logEvent.Level);
            WriteCategory(logEvent.Category);
            System.Console.Write(" › ");
            WriteMessage(logEvent.Level, logEvent.RenderedMessage);
            System.Console.WriteLine();

            // ── Properties line ────────────────────────────────────────────
            WriteProperties(logEvent);

            // ── Exception ──────────────────────────────────────────────────
            if (logEvent.Exception is { } ex)
                WriteException(ex);
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask FlushAsync(CancellationToken ct = default) => ValueTask.CompletedTask;

    // ── Private helpers ────────────────────────────────────────────────────

    private static void WriteTimestamp(DateTimeOffset ts)
    {
        System.Console.ForegroundColor = ConsoleColor.DarkGray;
        System.Console.Write($"{ts:HH:mm:ss.fff} ");
        System.Console.ResetColor();
    }

    private static void WriteLevel(LogLevel level)
    {
        var (label, fg, bg) = level switch
        {
            LogLevel.Trace       => ("TRC", ConsoleColor.Gray,   ConsoleColor.Black),
            LogLevel.Debug       => ("DBG", ConsoleColor.Cyan,   ConsoleColor.Black),
            LogLevel.Information => ("INF", ConsoleColor.Green,  ConsoleColor.Black),
            LogLevel.Warning     => ("WRN", ConsoleColor.Yellow, ConsoleColor.Black),
            LogLevel.Error       => ("ERR", ConsoleColor.White,  ConsoleColor.DarkRed),
            LogLevel.Critical    => ("CRT", ConsoleColor.White,  ConsoleColor.Red),
            _                    => ("???", ConsoleColor.Gray,   ConsoleColor.Black),
        };

        System.Console.BackgroundColor = bg;
        System.Console.ForegroundColor = fg;
        System.Console.Write($" {label} ");
        System.Console.ResetColor();
        System.Console.Write(" ");
    }

    private void WriteCategory(string category)
    {
        // showFullCategory = true  → "MyApp.Services.OrderService"  (like Serilog {SourceContext})
        // showFullCategory = false → "OrderService"                  (default — cleaner output)
        var display = _showFullCategory || !category.Contains('.')
            ? category
            : category[(category.LastIndexOf('.') + 1)..];

        System.Console.ForegroundColor = ConsoleColor.DarkCyan;
        System.Console.Write(display);
        System.Console.ResetColor();
    }

    private static void WriteMessage(LogLevel level, string message)
    {
        System.Console.ForegroundColor = level >= LogLevel.Error
            ? ConsoleColor.Red
            : ConsoleColor.White;
        System.Console.Write(message);
        System.Console.ResetColor();
    }

    private void WriteProperties(LogEvent logEvent)
    {
        var props = logEvent.Properties
            .Where(kv => kv.Value is not null && !_suppressedProps.Contains(kv.Key))
            .ToList();

        // Optionally inject SourceContext (full category) into properties line
        if (_showSourceContext && logEvent.Category is { Length: > 0 } cat)
        {
            // Prepend so it appears first
            props.Insert(0, new KeyValuePair<string, object?>("SourceContext", cat));
        }

        if (props.Count == 0) return;

        System.Console.ForegroundColor = ConsoleColor.DarkGray;
        System.Console.Write("         ");
        foreach (var (k, v) in props)
            System.Console.Write($"{k}: {v}  ");
        System.Console.ResetColor();
        System.Console.WriteLine();
    }

    private static void WriteException(Exception ex)
    {
        System.Console.ForegroundColor = ConsoleColor.DarkRed;
        System.Console.WriteLine($"         {ex.GetType().Name}: {ex.Message}");
        if (ex.StackTrace is { } st)
        {
            foreach (var line in st.Split('\n').Take(5))
                System.Console.WriteLine($"           {line.Trim()}");
        }
        System.Console.ResetColor();
    }
}
