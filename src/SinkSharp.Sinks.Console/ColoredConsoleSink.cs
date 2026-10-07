using Microsoft.Extensions.Logging;
using SinkSharp.Core;
using SinkSharp.Core.Abstractions;

namespace SinkSharp.Sinks.Console;

/// <summary>
/// Colored, grouped console output — far more readable than default MEL console.
///
/// Output format:
///   10:42:01 [ERR] ApiGateway › Unhandled exception in POST /api/orders
///            CorrelationId: abc-123  Environment: prod
///            System.NullReferenceException: Object ref not set ...
/// </summary>
/// <summary>Writes colour-coded structured log output to the system console using ANSI escape codes.</summary>
public sealed class ColoredConsoleSink : ISink
{
    /// <inheritdoc/>
    public string Name => "Console";

    private static readonly object _lock = new();

    /// <inheritdoc/>
    public ValueTask EmitAsync(LogEvent logEvent, CancellationToken ct = default)
    {
        lock (_lock)
        {
            WriteLevel(logEvent.Level);
            System.Console.Write($" {logEvent.Timestamp:HH:mm:ss.fff} ");
            WriteCategory(logEvent.Category);
            System.Console.Write(" › ");
            WriteMessage(logEvent.Level, logEvent.RenderedMessage);
            System.Console.WriteLine();

            WriteProperties(logEvent);

            if (logEvent.Exception is { } ex)
                WriteException(ex);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask FlushAsync(CancellationToken ct = default) => ValueTask.CompletedTask;

    // ── Private helpers ────────────────────────────────────────────────────

    private static void WriteLevel(LogLevel level)
    {
        var (label, fg, bg) = level switch
        {
            LogLevel.Trace       => ("TRC", ConsoleColor.Gray,    ConsoleColor.Black),
            LogLevel.Debug       => ("DBG", ConsoleColor.Cyan,    ConsoleColor.Black),
            LogLevel.Information => ("INF", ConsoleColor.Green,   ConsoleColor.Black),
            LogLevel.Warning     => ("WRN", ConsoleColor.Yellow,  ConsoleColor.Black),
            LogLevel.Error       => ("ERR", ConsoleColor.White,   ConsoleColor.DarkRed),
            LogLevel.Critical    => ("CRT", ConsoleColor.White,   ConsoleColor.Red),
            _                    => ("???", ConsoleColor.Gray,    ConsoleColor.Black),
        };

        System.Console.BackgroundColor = bg;
        System.Console.ForegroundColor = fg;
        System.Console.Write($" {label} ");
        System.Console.ResetColor();
    }

    private static void WriteCategory(string category)
    {
        var short_ = category.Contains('.')
            ? category[(category.LastIndexOf('.') + 1)..]
            : category;
        System.Console.ForegroundColor = ConsoleColor.DarkCyan;
        System.Console.Write(short_);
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

    private static void WriteProperties(LogEvent logEvent)
    {
        // Skip noisy or internal properties; show correlation & key context
        var skip = new HashSet<string> { "MachineName", "AppName" };
        var props = logEvent.Properties
            .Where(kv => !skip.Contains(kv.Key) && kv.Value is not null)
            .ToList();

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
