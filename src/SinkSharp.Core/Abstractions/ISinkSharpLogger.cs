using Microsoft.Extensions.Logging;

namespace SinkSharp.Core.Abstractions;

/// <summary>
/// Drop-in replacement for <see cref="ILogger"/> with structured enrichment support.
/// Provides zero-allocation overloads for 0–3 properties to avoid <c>params object[]</c> heap allocation.
/// </summary>
public interface ISinkSharpLogger : ILogger
{
    /// <summary>Logs a message with no structured properties. Zero array allocation.</summary>
    void Log(LogLevel level, string messageTemplate);

    /// <summary>Logs a message with one structured property.</summary>
    void Log(LogLevel level, string messageTemplate, object? p0);

    /// <summary>Logs a message with two structured properties.</summary>
    void Log(LogLevel level, string messageTemplate, object? p0, object? p1);

    /// <summary>Logs a message with three structured properties.</summary>
    void Log(LogLevel level, string messageTemplate, object? p0, object? p1, object? p2);

    /// <summary>Logs a message with four or more structured properties. Allocates a params array.</summary>
    void Log(LogLevel level, string messageTemplate, params object[] properties);

    /// <summary>Starts a timed operation that logs start/end with elapsed time.</summary>
    /// <param name="operationName">Name of the operation to time.</param>
    /// <returns>A disposable that logs completion when disposed.</returns>
    ITimedOperation BeginTimedOperation(string operationName);

    /// <summary>Pushes a scoped property onto the ambient property stack for the current async context.</summary>
    /// <param name="name">Property name.</param>
    /// <param name="value">Property value.</param>
    /// <returns>A disposable that removes the property when disposed.</returns>
    IDisposable PushProperty(string name, object value);
}

/// <summary>Represents a timed operation started by <see cref="ISinkSharpLogger.BeginTimedOperation"/>.</summary>
public interface ITimedOperation : IDisposable
{
    /// <summary>Name of the operation being timed.</summary>
    string OperationName { get; }

    /// <summary>Elapsed time since the operation started.</summary>
    TimeSpan Elapsed { get; }

    /// <summary>Sets the outcome label logged when the operation completes.</summary>
    /// <param name="outcome">Outcome string, e.g. <c>"succeeded"</c> or <c>"failed"</c>.</param>
    void SetOutcome(string outcome);
}
