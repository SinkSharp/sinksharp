// Copyright 2026 SinkSharp Contributors
// Licensed under the Apache License, Version 2.0
//
// This file implements the OTLP wire format based on the opentelemetry-proto
// schemas (https://github.com/open-telemetry/opentelemetry-proto),
// Copyright 2019 OpenTelemetry Authors, Apache License 2.0.
// The implementation is written from scratch in C# using manual Protobuf
// varint encoding; no generated .proto code has been copied directly.
//
// Wire format: https://opentelemetry.io/docs/specs/otlp/
// Proto source: https://github.com/open-telemetry/opentelemetry-proto

using System.Text;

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

/// <summary>Data transfer object — holds the fields for one OTLP log record.</summary>
internal sealed record OtlpLogRecordDto(
    ulong                                      TimeUnixNano,
    OtlpSeverityNumber                         SeverityNumber,
    string                                     SeverityText,
    string                                     Body,
    IReadOnlyList<(string Key, object? Value)> Attributes
);

/// <summary>
/// Hand-rolled binary Protobuf serialiser for OTLP ExportLogsServiceRequest.
/// Uses manual varint encoding — does NOT use CodedOutputStream API — to avoid
/// any version-specific behaviour changes in Google.Protobuf (e.g. 3.36.x).
/// Wire format is identical to what the official proto compiler would produce.
/// </summary>
internal static class OtlpSerializer
{
    // ── Field numbers from opentelemetry-proto ────────────────────────────────
    private const int ExportRequest_ResourceLogs  = 1;
    private const int ResourceLogs_Resource       = 1;
    private const int ResourceLogs_ScopeLogs      = 2;
    private const int ScopeLogs_Scope             = 1;
    private const int ScopeLogs_LogRecords        = 2;
    private const int InstrumentationScope_Name   = 1;
    private const int Resource_Attributes         = 1;
    private const int LogRecord_TimeUnixNano      = 1;  // fixed64
    // NOTE: field 2 = observed_time_unix_nano (fixed64) — omitted, optional
    private const int LogRecord_SeverityNumber    = 2;  // enum (varint)  ← field 2 NOT 3
    private const int LogRecord_SeverityText      = 3;  // string         ← field 3 NOT 4
    // NOTE: field 4 is RESERVED in current opentelemetry-proto
    private const int LogRecord_Body              = 5;  // AnyValue (embedded message)
    private const int LogRecord_Attributes        = 6;  // repeated KeyValue
    private const int KeyValue_Key                = 1;  // string
    private const int KeyValue_Value              = 2;  // AnyValue (embedded message)
    private const int AnyValue_StringValue        = 1;  // oneof: string
    private const int AnyValue_BoolValue          = 2;  // oneof: bool
    private const int AnyValue_IntValue           = 3;  // oneof: int64
    private const int AnyValue_DoubleValue        = 4;  // oneof: double

    // ── Wire types ────────────────────────────────────────────────────────────
    private const int WireVarint         = 0;
    private const int WireFixed64        = 1;
    private const int WireLengthDelimited = 2;

    // ── Public entry point ────────────────────────────────────────────────────

    internal static byte[] Serialize(
        IReadOnlyList<OtlpLogRecordDto> records,
        IReadOnlyList<(string Key, object Value)> resourceAttrs)
    {
        var buf = new ProtoWriter();
        var resourceLogs = BuildResourceLogs(records, resourceAttrs);
        buf.WriteField(ExportRequest_ResourceLogs, WireLengthDelimited, resourceLogs);
        return buf.ToArray();
    }

    // ── Message builders ──────────────────────────────────────────────────────

    private static byte[] BuildResourceLogs(
        IReadOnlyList<OtlpLogRecordDto> records,
        IReadOnlyList<(string Key, object Value)> resourceAttrs)
    {
        var buf = new ProtoWriter();
        var resourceBytes = BuildResource(resourceAttrs);
        if (resourceBytes.Length > 0)
            buf.WriteField(ResourceLogs_Resource, WireLengthDelimited, resourceBytes);
        var scopeLogsBytes = BuildScopeLogs(records);
        buf.WriteField(ResourceLogs_ScopeLogs, WireLengthDelimited, scopeLogsBytes);
        return buf.ToArray();
    }

    private static byte[] BuildResource(IReadOnlyList<(string Key, object Value)> attrs)
    {
        var buf = new ProtoWriter();
        foreach (var (key, value) in attrs)
            buf.WriteField(Resource_Attributes, WireLengthDelimited, BuildKeyValue(key, value));
        return buf.ToArray();
    }

    private static byte[] BuildScopeLogs(IReadOnlyList<OtlpLogRecordDto> records)
    {
        var buf = new ProtoWriter();
        buf.WriteField(ScopeLogs_Scope, WireLengthDelimited, BuildScope());
        foreach (var record in records)
            buf.WriteField(ScopeLogs_LogRecords, WireLengthDelimited, BuildLogRecord(record));
        return buf.ToArray();
    }

    private static byte[] BuildScope()
    {
        var buf = new ProtoWriter();
        buf.WriteField(InstrumentationScope_Name, WireLengthDelimited,
            Encoding.UTF8.GetBytes("SinkSharp.Sinks.OpenTelemetry"));
        return buf.ToArray();
    }

    private static byte[] BuildLogRecord(OtlpLogRecordDto r)
    {
        var buf = new ProtoWriter();

        // field 1 — time_unix_nano (fixed64)
        if (r.TimeUnixNano != 0)
            buf.WriteFixed64Field(LogRecord_TimeUnixNano, r.TimeUnixNano);

        // field 3 — severity_number (enum = varint)
        if (r.SeverityNumber != OtlpSeverityNumber.Unspecified)
            buf.WriteVarintField(LogRecord_SeverityNumber, (ulong)(int)r.SeverityNumber);

        // field 4 — severity_text (string = length-delimited bytes)
        if (r.SeverityText.Length > 0)
            buf.WriteField(LogRecord_SeverityText, WireLengthDelimited,
                Encoding.UTF8.GetBytes(r.SeverityText));

        // field 5 — body (AnyValue embedded message)
        buf.WriteField(LogRecord_Body, WireLengthDelimited, BuildAnyValue(r.Body));

        // field 6 — attributes (repeated KeyValue)
        foreach (var (key, value) in r.Attributes)
        {
            if (value is null) continue;
            buf.WriteField(LogRecord_Attributes, WireLengthDelimited, BuildKeyValue(key, value));
        }

        return buf.ToArray();
    }

    private static byte[] BuildKeyValue(string key, object? value)
    {
        var buf = new ProtoWriter();
        buf.WriteField(KeyValue_Key, WireLengthDelimited, Encoding.UTF8.GetBytes(key));
        buf.WriteField(KeyValue_Value, WireLengthDelimited, BuildAnyValue(value));
        return buf.ToArray();
    }

    private static byte[] BuildAnyValue(object? value)
    {
        var buf = new ProtoWriter();
        switch (value)
        {
            case string s:
                buf.WriteField(AnyValue_StringValue, WireLengthDelimited,
                    Encoding.UTF8.GetBytes(s));
                break;
            case bool b:
                buf.WriteVarintField(AnyValue_BoolValue, b ? 1UL : 0UL);
                break;
            case int i:
                buf.WriteVarintField(AnyValue_IntValue, (ulong)(long)i);
                break;
            case long l:
                buf.WriteVarintField(AnyValue_IntValue, (ulong)l);
                break;
            case double d:
                buf.WriteFixed64Field(AnyValue_DoubleValue,
                    (ulong)BitConverter.DoubleToInt64Bits(d));
                break;
            case float f:
                buf.WriteFixed64Field(AnyValue_DoubleValue,
                    (ulong)BitConverter.DoubleToInt64Bits(f));
                break;
            case decimal dec:
                buf.WriteFixed64Field(AnyValue_DoubleValue,
                    (ulong)BitConverter.DoubleToInt64Bits((double)dec));
                break;
            default:
                buf.WriteField(AnyValue_StringValue, WireLengthDelimited,
                    Encoding.UTF8.GetBytes(value?.ToString() ?? ""));
                break;
        }
        return buf.ToArray();
    }

    // ── Low-level Protobuf writer ─────────────────────────────────────────────

    /// <summary>
    /// Minimal Protobuf byte writer using manual varint encoding.
    /// Does not depend on Google.Protobuf's CodedOutputStream so there are
    /// no API-version-specific edge cases.
    /// </summary>
    private struct ProtoWriter
    {
        private readonly List<byte> _bytes = new();

        public ProtoWriter() { }

        /// <summary>Writes a length-delimited field: tag + varint(len) + bytes.</summary>
        public void WriteField(int fieldNumber, int wireType, byte[] value)
        {
            WriteTag(fieldNumber, wireType);
            WriteVarint((ulong)value.Length);
            _bytes.AddRange(value);
        }

        /// <summary>Writes a varint field: tag + varint(value).</summary>
        public void WriteVarintField(int fieldNumber, ulong value)
        {
            WriteTag(fieldNumber, WireVarint);
            WriteVarint(value);
        }

        /// <summary>Writes a fixed64 field: tag + 8 bytes little-endian.</summary>
        public void WriteFixed64Field(int fieldNumber, ulong value)
        {
            WriteTag(fieldNumber, WireFixed64);
            _bytes.Add((byte)(value));
            _bytes.Add((byte)(value >> 8));
            _bytes.Add((byte)(value >> 16));
            _bytes.Add((byte)(value >> 24));
            _bytes.Add((byte)(value >> 32));
            _bytes.Add((byte)(value >> 40));
            _bytes.Add((byte)(value >> 48));
            _bytes.Add((byte)(value >> 56));
        }

        public byte[] ToArray() => _bytes.ToArray();

        private void WriteTag(int fieldNumber, int wireType)
            => WriteVarint((ulong)((fieldNumber << 3) | wireType));

        private void WriteVarint(ulong value)
        {
            while (value > 0x7F)
            {
                _bytes.Add((byte)((value & 0x7F) | 0x80));
                value >>= 7;
            }
            _bytes.Add((byte)value);
        }
    }
}
