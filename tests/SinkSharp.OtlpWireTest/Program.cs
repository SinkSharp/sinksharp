// SinkSharp OTLP Wire Format Diagnostic Tool
// Sends a minimal log record via gRPC to port 4317 to verify encoding.
// Run: dotnet run  (requires: docker compose --profile grafana up -d)
using System.Text;
using System.Net.Http.Headers;

Console.WriteLine("=== OTLP Wire Format Test (gRPC port 4317) ===\n");

// ── ProtoWriter — same logic as OtlpProto.cs ─────────────────────────────────
static List<byte> WriteVarint(ulong value)
{
    var list = new List<byte>();
    while (value > 0x7F) { list.Add((byte)((value & 0x7F) | 0x80)); value >>= 7; }
    list.Add((byte)value);
    return list;
}

static byte[] WriteFieldLD(int fieldNumber, byte[] data)
{
    var tag = WriteVarint((ulong)((fieldNumber << 3) | 2));
    var len = WriteVarint((ulong)data.Length);
    return [..tag, ..len, ..data];
}

static byte[] WriteVarintField(int fieldNumber, ulong value)
    => [..WriteVarint((ulong)((fieldNumber << 3) | 0)), ..WriteVarint(value)];

static byte[] WriteFixed64Field(int fieldNumber, ulong value)
    => [..WriteVarint((ulong)((fieldNumber << 3) | 1)), ..BitConverter.GetBytes(value)];

// ── Build LogRecord ───────────────────────────────────────────────────────────
long timeNs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1_000_000L;

var logRecord = new List<byte>();
logRecord.AddRange(WriteFixed64Field(1, (ulong)timeNs));
logRecord.AddRange(WriteVarintField(3, 9));
logRecord.AddRange(WriteFieldLD(4, Encoding.UTF8.GetBytes("INFO")));
logRecord.AddRange(WriteFieldLD(5, WriteFieldLD(1, Encoding.UTF8.GetBytes("OTLP wire test from SinkSharp"))));

// ── Build ExportLogsServiceRequest ────────────────────────────────────────────
var scope        = WriteFieldLD(1, Encoding.UTF8.GetBytes("SinkSharp.OtlpWireTest"));
var scopeLogs    = new List<byte>();
scopeLogs.AddRange(WriteFieldLD(1, scope));
scopeLogs.AddRange(WriteFieldLD(2, logRecord.ToArray()));

var svcKv        = new List<byte>();
svcKv.AddRange(WriteFieldLD(1, Encoding.UTF8.GetBytes("service.name")));
svcKv.AddRange(WriteFieldLD(2, WriteFieldLD(1, Encoding.UTF8.GetBytes("SinkSharp.OtlpWireTest"))));
var resource     = WriteFieldLD(1, svcKv.ToArray());

var resourceLogs = new List<byte>();
resourceLogs.AddRange(WriteFieldLD(1, resource));
resourceLogs.AddRange(WriteFieldLD(2, scopeLogs.ToArray()));

var protoBytes   = WriteFieldLD(1, resourceLogs.ToArray());

Console.WriteLine($"Proto bytes ({protoBytes.Length} total):");
Console.WriteLine(string.Join(" ", protoBytes.Select(b => b.ToString("x2"))));
Console.WriteLine();

// ── Verify by parsing back ───────────────────────────────────────────────────
Console.WriteLine("LogRecord fields:");
var lr = logRecord.ToArray();
int i = 0;
while (i < lr.Length)
{
    ulong tv = 0; int sh = 0;
    while (true) { var b = lr[i++]; tv |= (ulong)(b & 0x7F) << sh; sh += 7; if ((b & 0x80) == 0) break; }
    int fn = (int)(tv >> 3), wt = (int)(tv & 7);
    string nm = fn switch { 1=>"time_unix_nano", 3=>"severity_number", 4=>"severity_text", 5=>"body", _=>$"field_{fn}" };
    if (wt == 1) { var v = BitConverter.ToUInt64(lr, i); i += 8; Console.WriteLine($"  [{fn}] {nm} fixed64={v}"); }
    else if (wt == 0) { ulong v=0; sh=0; while(true){var b=lr[i++];v|=(ulong)(b&0x7F)<<sh;sh+=7;if((b&0x80)==0)break;} Console.WriteLine($"  [{fn}] {nm} varint={v}"); }
    else if (wt == 2) { ulong ln=0; sh=0; while(true){var b=lr[i++];ln|=(ulong)(b&0x7F)<<sh;sh+=7;if((b&0x80)==0)break;} var d=lr[i..(i+(int)ln)];i+=(int)ln; Console.WriteLine($"  [{fn}] {nm} = {Encoding.UTF8.GetString(d)[..Math.Min(30,(int)ln)]}"); }
}

// ── Wrap in gRPC frame: [0x00][4-byte big-endian len][proto bytes] ────────────
var frame = new byte[5 + protoBytes.Length];
frame[0] = 0;
frame[1] = (byte)(protoBytes.Length >> 24);
frame[2] = (byte)(protoBytes.Length >> 16);
frame[3] = (byte)(protoBytes.Length >>  8);
frame[4] = (byte) protoBytes.Length;
protoBytes.CopyTo(frame, 5);

// ── Send via gRPC (HTTP/2) to port 4317 ──────────────────────────────────────
Console.WriteLine("\nSending via gRPC to http://localhost:4317 ...");

var handler = new SocketsHttpHandler { EnableMultipleHttp2Connections = true };
using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };

var content = new ByteArrayContent(frame);
content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc+proto");

var request = new HttpRequestMessage(HttpMethod.Post,
    "http://localhost:4317/opentelemetry.proto.collector.logs.v1.LogsService/Export")
{
    Version       = new Version(2, 0),
    VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
    Content       = content,
};
request.Headers.Add("te", "trailers");

try
{
    // ResponseHeadersRead allows us to read HTTP/2 trailing headers (grpc-status)
    var resp = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
    await resp.Content.LoadIntoBufferAsync(); // ensure trailers are received
    var body = await resp.Content.ReadAsStringAsync();

    Console.WriteLine($"Status: {(int)resp.StatusCode} {resp.StatusCode}");

    var grpcStatus = resp.TrailingHeaders.TryGetValues("grpc-status", out var vals)
        ? vals.FirstOrDefault() : null;

    // gRPC success: HTTP 200 + grpc-status=0 (or trailer absent = 0 by default)
    // HTTP 200 with empty body IS success in gRPC — empty body means no error
    bool success = resp.IsSuccessStatusCode &&
                   (grpcStatus == null || grpcStatus == "0");

    if (grpcStatus != null)
        Console.WriteLine($"grpc-status: {grpcStatus}");
    else
        Console.WriteLine("grpc-status: 0 (implicit — HTTP 200 + empty body = success)");

    Console.WriteLine(success
        ? "\n✅ SUCCESS — OTel Collector accepted the OTLP gRPC request"
        : $"\n❌ FAILED — grpc-status={grpcStatus}");
}
catch (HttpRequestException ex)
{
    Console.WriteLine($"Connection failed: {ex.Message}");
    Console.WriteLine("Make sure containers are running:");
    Console.WriteLine("  cd samples\\SinkSharp.OpenTelemetrySample");
    Console.WriteLine("  docker compose --profile grafana up -d");
}
