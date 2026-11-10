// Copyright 2026 SinkSharp Contributors
// Licensed under the Apache License, Version 2.0
//
// This file implements the OTLP wire format based on the opentelemetry-proto
// schemas (https://github.com/open-telemetry/opentelemetry-proto),
// Copyright 2019 OpenTelemetry Authors, Apache License 2.0.
// The implementation is written from scratch in C# using Google.Protobuf
// primitives; no generated .proto code has been copied directly.
//
// ════════════════════════════════════════════════════════════════════════════
// SinkSharp OTLP Proto — vendored Protobuf message definitions
//
// Minimal hand-written implementations of the OTLP Protobuf wire format
// required for ExportLogsServiceRequest serialisation.
//
// Same approach as Serilog.Sinks.OpenTelemetry — vendor the proto types
// directly in source rather than depending on a third-party NuGet package.
// This keeps dependencies clean:
//   Grpc.Net.Client  — gRPC HTTP/2 transport
//   Google.Protobuf  — CodedOutputStream, WireFormat, ByteString
//   No OpenTelemetry SDK or proto package required.
//
// Wire format: https://opentelemetry.io/docs/specs/otlp/
// Proto source: https://github.com/open-telemetry/opentelemetry-proto
// ════════════════════════════════════════════════════════════════════════════

using Google.Protobuf;

namespace SinkSharp.Sinks.OpenTelemetry.Proto;

/// <summary>OTLP SeverityNumber per OTel Log Data Model specification.</summary>
internal enum OtlpSeverityNumber
{
    Unspecified = 0,
    Trace = 1,
    Debug = 5,
    Info  = 9,
    Warn  = 13,
    Error = 17,
    Fatal = 21,
}

/// <summary>Serialises an OTLP ExportLogsServiceRequest to binary Protobuf bytes.</summary>
internal static class OtlpSerializer
{
    // Field numbers from opentelemetry-proto/logs/v1/logs.proto
    // and collector/logs/v1/logs_service.proto
    private const int ExportRequest_ResourceLogs = 1;
    private const int ResourceLogs_Resource      = 1;
    private const int ResourceLogs_ScopeLogs     = 2;
    private const int ScopeLogs_Scope            = 1;
    private const int ScopeLogs_LogRecords       = 2;
    private const int InstrumentationScope_Name  = 1;
    private const int Resource_Attributes        = 1;
    private const int LogRecord_TimeUnixNano     = 1;
    private const int LogRecord_SeverityNumber   = 3;
    private const int LogRecord_SeverityText     = 4;
    private const int LogRecord_Body             = 5;
    private const int LogRecord_Attributes       = 6;
    private const int KeyValue_Key               = 1;
    private const int KeyValue_Value             = 2;
    private const int AnyValue_StringValue       = 1;
    private const int AnyValue_BoolValue         = 2;
    private const int AnyValue_IntValue          = 3;
    private const int AnyValue_DoubleValue       = 4;

    /// <summary>
    /// Serialises the full ExportLogsServiceRequest message to a byte array.
    /// </summary>
    internal static byte[] Serialize(
        IReadOnlyList<OtlpLogRecordDto> records,
        IReadOnlyList<(string Key, object Value)> resourceAttrs)
    {
        using var ms   = new MemoryStream();
        var output     = new CodedOutputStream(ms);

        // ExportLogsServiceRequest.resourceLogs
        var resourceLogsBytes = BuildResourceLogs(records, resourceAttrs);
        WriteTag(output, ExportRequest_ResourceLogs, WireFormat.WireType.LengthDelimited);
        output.WriteBytes(ByteString.CopyFrom(resourceLogsBytes));

        output.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildResourceLogs(
        IReadOnlyList<OtlpLogRecordDto> records,
        IReadOnlyList<(string Key, object Value)> resourceAttrs)
    {
        using var ms = new MemoryStream();
        var output   = new CodedOutputStream(ms);

        // resource
        var resourceBytes = BuildResource(resourceAttrs);
        if (resourceBytes.Length > 0)
        {
            WriteTag(output, ResourceLogs_Resource, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(resourceBytes));
        }

        // scopeLogs
        var scopeLogsBytes = BuildScopeLogs(records);
        WriteTag(output, ResourceLogs_ScopeLogs, WireFormat.WireType.LengthDelimited);
        output.WriteBytes(ByteString.CopyFrom(scopeLogsBytes));

        output.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildResource(IReadOnlyList<(string Key, object Value)> attrs)
    {
        using var ms = new MemoryStream();
        var output   = new CodedOutputStream(ms);

        foreach (var (key, value) in attrs)
        {
            var kvBytes = BuildKeyValue(key, value);
            WriteTag(output, Resource_Attributes, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(kvBytes));
        }

        output.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildScopeLogs(IReadOnlyList<OtlpLogRecordDto> records)
    {
        using var ms = new MemoryStream();
        var output   = new CodedOutputStream(ms);

        // scope.name
        var scopeBytes = BuildScope();
        WriteTag(output, ScopeLogs_Scope, WireFormat.WireType.LengthDelimited);
        output.WriteBytes(ByteString.CopyFrom(scopeBytes));

        // logRecords
        foreach (var record in records)
        {
            var recordBytes = BuildLogRecord(record);
            WriteTag(output, ScopeLogs_LogRecords, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(recordBytes));
        }

        output.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildScope()
    {
        using var ms = new MemoryStream();
        var output   = new CodedOutputStream(ms);
        WriteTag(output, InstrumentationScope_Name, WireFormat.WireType.LengthDelimited);
        output.WriteString("SinkSharp.Sinks.OpenTelemetry");
        output.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildLogRecord(OtlpLogRecordDto r)
    {
        using var ms = new MemoryStream();
        var output   = new CodedOutputStream(ms);

        if (r.TimeUnixNano != 0)
        {
            WriteTag(output, LogRecord_TimeUnixNano, WireFormat.WireType.Fixed64);
            output.WriteFixed64(r.TimeUnixNano);
        }
        if (r.SeverityNumber != OtlpSeverityNumber.Unspecified)
        {
            WriteTag(output, LogRecord_SeverityNumber, WireFormat.WireType.Varint);
            output.WriteEnum((int)r.SeverityNumber);
        }
        if (r.SeverityText.Length > 0)
        {
            WriteTag(output, LogRecord_SeverityText, WireFormat.WireType.LengthDelimited);
            output.WriteString(r.SeverityText);
        }
        // body = AnyValue { stringValue = message }
        var bodyBytes = BuildAnyValueString(r.Body);
        WriteTag(output, LogRecord_Body, WireFormat.WireType.LengthDelimited);
        output.WriteBytes(ByteString.CopyFrom(bodyBytes));

        foreach (var (key, value) in r.Attributes)
        {
            if (value is null) continue;
            var kvBytes = BuildKeyValue(key, value);
            WriteTag(output, LogRecord_Attributes, WireFormat.WireType.LengthDelimited);
            output.WriteBytes(ByteString.CopyFrom(kvBytes));
        }

        output.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildKeyValue(string key, object value)
    {
        using var ms = new MemoryStream();
        var output   = new CodedOutputStream(ms);

        WriteTag(output, KeyValue_Key, WireFormat.WireType.LengthDelimited);
        output.WriteString(key);

        var valueBytes = BuildAnyValue(value);
        WriteTag(output, KeyValue_Value, WireFormat.WireType.LengthDelimited);
        output.WriteBytes(ByteString.CopyFrom(valueBytes));

        output.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildAnyValue(object? value)
    {
        using var ms = new MemoryStream();
        var output   = new CodedOutputStream(ms);

        switch (value)
        {
            case string s:
                WriteTag(output, AnyValue_StringValue, WireFormat.WireType.LengthDelimited);
                output.WriteString(s);
                break;
            case bool b:
                WriteTag(output, AnyValue_BoolValue, WireFormat.WireType.Varint);
                output.WriteBool(b);
                break;
            case int i:
                WriteTag(output, AnyValue_IntValue, WireFormat.WireType.Varint);
                output.WriteInt64(i);
                break;
            case long l:
                WriteTag(output, AnyValue_IntValue, WireFormat.WireType.Varint);
                output.WriteInt64(l);
                break;
            case double d:
                WriteTag(output, AnyValue_DoubleValue, WireFormat.WireType.Fixed64);
                output.WriteDouble(d);
                break;
            case float f:
                WriteTag(output, AnyValue_DoubleValue, WireFormat.WireType.Fixed64);
                output.WriteDouble(f);
                break;
            case decimal dec:
                WriteTag(output, AnyValue_DoubleValue, WireFormat.WireType.Fixed64);
                output.WriteDouble((double)dec);
                break;
            default:
                WriteTag(output, AnyValue_StringValue, WireFormat.WireType.LengthDelimited);
                output.WriteString(value?.ToString() ?? "");
                break;
        }

        output.Flush();
        return ms.ToArray();
    }

    private static byte[] BuildAnyValueString(string s)
    {
        using var ms = new MemoryStream();
        var output   = new CodedOutputStream(ms);
        WriteTag(output, AnyValue_StringValue, WireFormat.WireType.LengthDelimited);
        output.WriteString(s);
        output.Flush();
        return ms.ToArray();
    }

    private static void WriteTag(CodedOutputStream output, int fieldNumber, WireFormat.WireType wireType)
        => output.WriteRawTag((byte)WireFormat.MakeTag(fieldNumber, wireType));
}

/// <summary>Data transfer object — holds the fields for one OTLP log record.</summary>
internal sealed record OtlpLogRecordDto(
    ulong                              TimeUnixNano,
    OtlpSeverityNumber                 SeverityNumber,
    string                             SeverityText,
    string                             Body,
    IReadOnlyList<(string Key, object? Value)> Attributes
);
