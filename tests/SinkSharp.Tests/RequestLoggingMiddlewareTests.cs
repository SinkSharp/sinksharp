using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using SinkSharp.Core.Middleware;
using Xunit;

namespace SinkSharp.Tests;

/// <summary>
/// Tests for SinkSharpRequestLoggingMiddleware / UseSinkSharpRequestLogging — roadmap #11.
/// </summary>
public sealed class RequestLoggingMiddlewareTests
{
    private static (SinkSharpRequestLoggingMiddleware Middleware, FakeLoggerFactory Factory) Create(
        RequestDelegate next, Action<SinkSharpRequestLoggingOptions>? configure = null)
    {
        var options = new SinkSharpRequestLoggingOptions();
        configure?.Invoke(options);
        var factory = new FakeLoggerFactory();
        return (new SinkSharpRequestLoggingMiddleware(next, options, factory), factory);
    }

    [Fact]
    public async Task Middleware_SuccessfulRequest_LogsInformationSummary()
    {
        var (middleware, factory) = Create(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return Task.CompletedTask;
        });

        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/orders/42";

        await middleware.InvokeAsync(ctx);

        factory.Logger.Entries.Should().ContainSingle();
        var entry = factory.Logger.Entries[0];
        entry.Level.Should().Be(LogLevel.Information);
        entry.Exception.Should().BeNull();
        // Args are positional: RequestMethod, RequestPath, StatusCode, ElapsedMs (non-deterministic, checked separately).
        entry.Args.Should().HaveCount(4);
        entry.Args.Take(3).Should().Equal("GET", "/orders/42", 200);
        entry.Args[3].Should().BeOfType<double>().Which.Should().BeGreaterThanOrEqualTo(0);
    }

    [Fact]
    public async Task Middleware_5xxResponse_LogsAtErrorLevel()
    {
        var (middleware, factory) = Create(ctx =>
        {
            ctx.Response.StatusCode = 503;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(new DefaultHttpContext());

        factory.Logger.Entries[0].Level.Should().Be(LogLevel.Error);
    }

    [Fact]
    public async Task Middleware_ExceptionThrown_LogsErrorAndRethrows()
    {
        var (middleware, factory) = Create(_ => throw new InvalidOperationException("boom"));

        var act = async () => await middleware.InvokeAsync(new DefaultHttpContext());

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        factory.Logger.Entries.Should().ContainSingle();
        factory.Logger.Entries[0].Level.Should().Be(LogLevel.Error);
        factory.Logger.Entries[0].Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task Middleware_CustomGetLevel_IsHonored()
    {
        var (middleware, factory) = Create(
            ctx => { ctx.Response.StatusCode = 200; return Task.CompletedTask; },
            opts => opts.GetLevel = (_, _, _) => LogLevel.Debug);

        await middleware.InvokeAsync(new DefaultHttpContext());

        factory.Logger.Entries[0].Level.Should().Be(LogLevel.Debug);
    }

    [Fact]
    public async Task Middleware_LevelDisabled_SkipsLogging()
    {
        var (middleware, factory) = Create(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return Task.CompletedTask;
        });
        factory.Logger.EnabledLevel = LogLevel.Warning;

        await middleware.InvokeAsync(new DefaultHttpContext());

        factory.Logger.Entries.Should().BeEmpty();
    }

    [Fact]
    public async Task Middleware_IncludeQueryInRequestPath_AppendsQueryString()
    {
        var (middleware, factory) = Create(
            ctx => { ctx.Response.StatusCode = 200; return Task.CompletedTask; },
            opts => opts.IncludeQueryInRequestPath = true);

        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/search";
        ctx.Request.QueryString = new QueryString("?q=sinksharp");

        await middleware.InvokeAsync(ctx);

        factory.Logger.Entries[0].Args[1].Should().Be("/search?q=sinksharp");
    }

    [Fact]
    public async Task Middleware_ExcludesQueryByDefault()
    {
        var (middleware, factory) = Create(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return Task.CompletedTask;
        });

        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/search";
        ctx.Request.QueryString = new QueryString("?q=sinksharp");

        await middleware.InvokeAsync(ctx);

        factory.Logger.Entries[0].Args[1].Should().Be("/search");
    }

    [Fact]
    public async Task Middleware_EnrichDiagnosticContext_PropertiesFlowIntoScope()
    {
        IReadOnlyDictionary<string, object?>? scopeSeen = null;

        var (middleware, factory) = Create(
            ctx => { ctx.Response.StatusCode = 200; return Task.CompletedTask; },
            opts => opts.EnrichDiagnosticContext = (diag, httpCtx) =>
            {
                diag.Set("TraceId", httpCtx.TraceIdentifier);
                diag.Set("UserAgent", "test-agent");
            });
        factory.Logger.OnBeginScope = state => scopeSeen = state as IReadOnlyDictionary<string, object?>;

        var ctx = new DefaultHttpContext();
        ctx.TraceIdentifier = "trace-123";

        await middleware.InvokeAsync(ctx);

        scopeSeen.Should().NotBeNull();
        scopeSeen!["TraceId"].Should().Be("trace-123");
        scopeSeen["UserAgent"].Should().Be("test-agent");
    }

    [Fact]
    public async Task Middleware_NoEnrichDiagnosticContext_DoesNotOpenScope()
    {
        var scopeOpened = false;
        var (middleware, factory) = Create(ctx =>
        {
            ctx.Response.StatusCode = 200;
            return Task.CompletedTask;
        });
        factory.Logger.OnBeginScope = _ => scopeOpened = true;

        await middleware.InvokeAsync(new DefaultHttpContext());

        scopeOpened.Should().BeFalse("no reason to allocate a scope when nothing was set");
    }

    [Fact]
    public void UseSinkSharpRequestLogging_RegistersMiddlewareInPipeline()
    {
        // UseMiddleware<T> only queues the middleware into the pipeline here — it
        // doesn't resolve constructor services until Build() runs the app, so an
        // empty IServiceProvider stub is enough to exercise the extension method.
        var appBuilder = new ApplicationBuilder(new EmptyServiceProvider());
        var result = appBuilder.UseSinkSharpRequestLogging(opts =>
            opts.MessageTemplate = "custom template");

        result.Should().BeSameAs(appBuilder);
    }

    // ── Fakes ───────────────────────────────────────────────────────────────────

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class FakeLoggerFactory : ILoggerFactory
    {
        public FakeLogger Logger { get; } = new();
        public ILogger CreateLogger(string categoryName) => Logger;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
    }

    private sealed record LogEntry(LogLevel Level, Exception? Exception, string Template, object?[] Args);

    private sealed class FakeLogger : ILogger
    {
        public List<LogEntry> Entries { get; } = [];
        public LogLevel EnabledLevel { get; set; } = LogLevel.Trace;
        public Action<object?>? OnBeginScope { get; set; }

        public bool IsEnabled(LogLevel logLevel) => logLevel >= EnabledLevel;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            OnBeginScope?.Invoke(state);
            return NullScope.Instance;
        }

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            // Mirrors the real LoggerExtensions.Log(level, exception, template, args) path:
            // state is a FormattedLogValues-like structure; we just need the positional args
            // and the raw template, which the middleware passes as the message string.
            var args = ExtractArgs(state);
            Log(new LogEntry(logLevel, exception, state?.ToString() ?? string.Empty, args));
        }

        private void Log(LogEntry entry) => Entries.Add(entry);

        private static object?[] ExtractArgs<TState>(TState state)
        {
            if (state is IEnumerable<KeyValuePair<string, object?>> kvps)
                return kvps.Where(kv => kv.Key != "{OriginalFormat}")
                           .Select(kv => kv.Value).ToArray();
            return [];
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}
