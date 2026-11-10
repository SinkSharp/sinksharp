using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Resources;

namespace SinkSharp.Sinks.OpenTelemetry;

/// <summary>
/// Extension methods for registering SinkSharp OpenTelemetry distributed tracing.
/// </summary>
public static class SinkSharpOtlpExtensions
{
    /// <summary>
    /// Registers OpenTelemetry distributed tracing — creates OTLP spans for every
    /// HTTP request and outbound HttpClient call.
    ///
    /// <para>
    /// For <b>log export</b>, use <c>.WriteTo(new OtlpLogSink(options))</c> in your
    /// SinkSharp pipeline — logs go directly from SinkSharp's drainer thread to the
    /// OTLP endpoint, fully enriched and PII-masked, with no MEL bridge required.
    /// </para>
    ///
    /// <para><b>Typical setup (logs + traces to same endpoint):</b></para>
    /// <code>
    /// var otlpOptions = new OtlpLogSinkOptions
    /// {
    ///     Endpoint              = new Uri("http://localhost:4317"),
    ///     Protocol              = OtlpProtocol.Grpc,
    ///     ServiceName           = "MyApp",
    ///     ServiceVersion        = "1.0.0",
    ///     DeploymentEnvironment = env,
    /// };
    ///
    /// builder.Services.AddSinkSharp(options => options
    ///     .WithCorrelationId()
    ///     .WithEnvironment("MyApp", env)
    ///     .WithPiiMasking()
    ///     .WriteTo(new ColoredConsoleSink(), LogLevel.Debug)
    ///     .WriteTo(new OtlpLogSink(otlpOptions), LogLevel.Information));
    ///
    /// builder.Services.AddSinkSharpTracing(otlpOptions, tracing => tracing
    ///     .AddAspNetCoreInstrumentation(o => o.RecordException = true)
    ///     .AddHttpClientInstrumentation()
    ///     .AddOtlpExporter(o =>
    ///     {
    ///         o.Endpoint = otlpOptions.Endpoint;
    ///         o.Protocol = OpenTelemetry.Exporter.OtlpExportProtocol.Grpc;
    ///     }));
    /// </code>
    ///
    /// <para>
    /// The <paramref name="configureTracing"/> callback is where you add instrumentation
    /// packages — AspNetCore, HttpClient, SqlClient, Redis etc. — keeping the
    /// SinkSharp package independent of specific instrumentation libraries.
    /// </para>
    /// </summary>
    public static IServiceCollection AddSinkSharpTracing(
        this IServiceCollection services,
        OtlpLogSinkOptions options,
        Action<global::OpenTelemetry.Trace.TracerProviderBuilder>? configureTracing = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        services.AddOpenTelemetry()
            .ConfigureResource(resource =>
            {
                if (!string.IsNullOrEmpty(options.ServiceName))
                    resource.AddService(options.ServiceName,
                                        serviceVersion: options.ServiceVersion)
                            .AddAttributes(new Dictionary<string, object>
                            {
                                ["deployment.environment"] = options.DeploymentEnvironment ?? "",
                            });
            })
            .WithTracing(tracing =>
            {
                configureTracing?.Invoke(tracing);
            });

        return services;
    }
}
