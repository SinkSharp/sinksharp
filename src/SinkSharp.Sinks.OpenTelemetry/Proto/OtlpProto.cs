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

using System.Buffers;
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
///
/// Every nested message (ResourceLogs, ScopeLogs, LogRecord, KeyValue, AnyValue)
/// is built into its own <see cref="ProtoWriter"/> backed by a rented
/// <see cref="ArrayPool{T}"/> buffer, then embedded into its parent by copying
/// that buffer's live span directly — no intermediate byte[] is allocated and
/// thrown away per nested message, and the rented arrays are returned to the
/// pool as soon as each nested writer is disposed. The only byte[] allocated
/// for the whole call is the one <see cref="ProtoWriter.ToArray"/> at the very
/// end of <see cref="Serialize"/>, since HttpContent needs an owned array.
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
        using var buf = new ProtoWriter();
        using var resourceLogs = BuildResourceLogs(records, resourceAttrs);
        buf.WriteNestedField(ExportRequest_ResourceLogs, in resourceLogs);
        return buf.ToArray();
    }

    // ── Message builders ──────────────────────────────────────────────────────
    // Each of these returns an open ProtoWriter holding the built sub-message.
    // Callers embed it into their own writer with WriteNestedField and must
    // dispose it (via `using`) once embedded, which returns its rented buffer
    // to the pool.

    private static ProtoWriter BuildResourceLogs(
        IReadOnlyList<OtlpLogRecordDto> records,
        IReadOnlyList<(string Key, object Value)> resourceAttrs)
    {
        var buf = new ProtoWriter();
        using (var resource = BuildResource(resourceAttrs))
        {
            if (resource.Length > 0)
                buf.WriteNestedField(ResourceLogs_Resource, in resource);
        }
        using var scopeLogs = BuildScopeLogs(records);
        buf.WriteNestedField(ResourceLogs_ScopeLogs, in scopeLogs);
        return buf;
    }

    private static ProtoWriter BuildResource(IReadOnlyList<(string Key, object Value)> attrs)
    {
        var buf = new ProtoWriter();
        foreach (var (key, value) in attrs)
        {
            using var kv = BuildKeyValue(key, value);
            buf.WriteNestedField(Resource_Attributes, in kv);
        }
        return buf;
    }

    private static ProtoWriter BuildScopeLogs(IReadOnlyList<OtlpLogRecordDto> records)
    {
        var buf = new ProtoWriter();
        using (var scope = BuildScope())
            buf.WriteNestedField(ScopeLogs_Scope, in scope);
        foreach (var record in records)
        {
            using var logRecord = BuildLogRecord(record);
            buf.WriteNestedField(ScopeLogs_LogRecords, in logRecord);
        }
        return buf;
    }

    private static ProtoWriter BuildScope()
    {
        var buf = new ProtoWriter();
        buf.WriteStringField(InstrumentationScope_Name, "SinkSharp.Sinks.OpenTelemetry");
        return buf;
    }

    private static ProtoWriter BuildLogRecord(OtlpLogRecordDto r)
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
            buf.WriteStringField(LogRecord_SeverityText, r.SeverityText);

        // field 5 — body (AnyValue embedded message)
        using (var body = BuildAnyValue(r.Body))
            buf.WriteNestedField(LogRecord_Body, in body);

        // field 6 — attributes (repeated KeyValue)
        foreach (var (key, value) in r.Attributes)
        {
            if (value is null) continue;
            using var kv = BuildKeyValue(key, value);
            buf.WriteNestedField(LogRecord_Attributes, in kv);
        }

        return buf;
    }

    private static ProtoWriter BuildKeyValue(string key, object? value)
    {
        var buf = new ProtoWriter();
        buf.WriteStringField(KeyValue_Key, key);
        using var anyValue = BuildAnyValue(value);
        buf.WriteNestedField(KeyValue_Value, in anyValue);
        return buf;
    }

    private static ProtoWriter BuildAnyValue(object? value)
    {
        var buf = new ProtoWriter();
        switch (value)
        {
            case string s:
                buf.WriteStringField(AnyValue_StringValue, s);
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
                buf.WriteStringField(AnyValue_StringValue, value?.ToString() ?? "");
                break;
        }
        return buf;
    }

    // ── Low-level Protobuf writer ─────────────────────────────────────────────

    /// <summary>
    /// Minimal Protobuf byte writer using manual varint encoding, backed by a
    /// buffer rented from <see cref="ArrayPool{T}.Shared"/> instead of a
    /// <see cref="List{T}"/> of bytes. Growth copies into a larger rented
    /// buffer and returns the old one to the pool, same doubling strategy as
    /// List&lt;T&gt; but without leaving a fresh, ungrown array behind for the
    /// GC every time one of these is constructed (every nested message in the
    /// OTLP tree constructs one). Does not depend on Google.Protobuf's
    /// CodedOutputStream API so there are no API-version-specific edge cases.
    /// Must be disposed (via `using`) to return its rented buffer to the pool.
    /// </summary>
    private struct ProtoWriter : IDisposable
    {
        private const int InitialCapacity = 64;

        private byte[] _buffer;
        private int    _length;

        public ProtoWriter()
        {
            _buffer = ArrayPool<byte>.Shared.Rent(InitialCapacity);
            _length = 0;
        }

        public readonly int Length => _length;

        /// <summary>The written bytes so far, as a span over the live rented buffer.
        /// Valid only until the next write (which may grow and swap the buffer)
        /// or until this writer is disposed.</summary>
        public readonly ReadOnlySpan<byte> Span => _buffer.AsSpan(0, _length);

        /// <summary>Writes a length-delimited field embedding another writer's
        /// built message: tag + varint(len) + bytes, copied directly from the
        /// nested writer's live span (no intermediate byte[] allocation).</summary>
        public void WriteNestedField(int fieldNumber, in ProtoWriter nested)
        {
            WriteTag(fieldNumber, WireLengthDelimited);
            WriteVarint((ulong)nested.Length);
            Append(nested.Span);
        }

        /// <summary>Writes a length-delimited string field: tag + varint(len) +
        /// UTF-8 bytes, encoded directly into this writer's buffer (no
        /// intermediate byte[] from Encoding.UTF8.GetBytes(string)).</summary>
        public void WriteStringField(int fieldNumber, string value)
        {
            WriteTag(fieldNumber, WireLengthDelimited);
            int byteCount = Encoding.UTF8.GetByteCount(value);
            WriteVarint((ulong)byteCount);
            EnsureCapacity(byteCount);
            int written = Encoding.UTF8.GetBytes(value, _buffer.AsSpan(_length));
            _length += written;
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
            EnsureCapacity(8);
            _buffer[_length++] = (byte)(value);
            _buffer[_length++] = (byte)(value >> 8);
            _buffer[_length++] = (byte)(value >> 16);
            _buffer[_length++] = (byte)(value >> 24);
            _buffer[_length++] = (byte)(value >> 32);
            _buffer[_length++] = (byte)(value >> 40);
            _buffer[_length++] = (byte)(value >> 48);
            _buffer[_length++] = (byte)(value >> 56);
        }

        public readonly byte[] ToArray() => Span.ToArray();

        public void Dispose()
        {
            if (_buffer.Length != 0)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = Array.Empty<byte>();
                _length = 0;
            }
        }

        private void WriteTag(int fieldNumber, int wireType)
            => WriteVarint((ulong)((fieldNumber << 3) | wireType));

        private void WriteVarint(ulong value)
        {
            EnsureCapacity(10); // max varint length for a 64-bit value
            while (value > 0x7F)
            {
                _buffer[_length++] = (byte)((value & 0x7F) | 0x80);
                value >>= 7;
            }
            _buffer[_length++] = (byte)value;
        }

        private void Append(ReadOnlySpan<byte> bytes)
        {
            EnsureCapacity(bytes.Length);
            bytes.CopyTo(_buffer.AsSpan(_length));
            _length += bytes.Length;
        }

        private void EnsureCapacity(int additional)
        {
            if (_length + additional <= _buffer.Length) return;
            int newSize = Math.Max(_buffer.Length * 2, _length + additional);
            byte[] newBuffer = ArrayPool<byte>.Shared.Rent(newSize);
            Array.Copy(_buffer, newBuffer, _length);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = newBuffer;
        }
    }
}
