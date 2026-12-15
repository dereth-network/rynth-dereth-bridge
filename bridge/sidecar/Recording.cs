// ============================================================================
//  rynth-sidecar - Recording.cs
//  A recorded session: JSON lines, a header and then one line per host tick, holding what a
//  mirror-mode host would send for that frame and what the source was asked for in it:
//
//    { "n", "t" (the session clock, ms), "server" (server time, s), "sel" (the selection),
//      "place" (the player's place, exact, or null), "recv" and "sent" (the whole messages,
//      base64, in order), "chat" ([type, text] as the chat window printed them),
//      "reqs" ([{ "op", "args" }], the requests the plugins' actions became),
//      "digest" (the world model's digest at the end of the tick) }
//
//  Empty lists are left out. Nothing secret is in it: the login request (which carries the
//  password) is a packet of its own, not a message, and never reaches the tap.
// ============================================================================

using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using RynthCore.Headless.Messages;

namespace RynthSidecar;

public sealed class RecordedFrame
{
    public long N;
    public long T;
    public double Server;
    public uint Selection;
    public WorldPosition? Place;
    public readonly List<byte[]> Received = new();
    public readonly List<byte[]> Sent = new();
    public readonly List<(uint Type, string Text)> Chat = new();
    /// <summary>Requests, as their op and their arguments' JSON.</summary>
    public readonly List<(string Op, string ArgsJson)> Requests = new();
    public string? Digest;
}

public sealed class RecordingWriter : IDisposable
{
    public const string Format = "rynth-sidecar-recording/1";
    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Stream _out;

    public RecordingWriter(string path, IEnumerable<(string Key, string Value)> header)
    {
        _out = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        var buf = new ArrayBufferWriter<byte>();
        using (var j = new Utf8JsonWriter(buf, Options))
        {
            j.WriteStartObject();
            j.WriteString("format", Format);
            foreach (var (k, v) in header) j.WriteString(k, v);
            j.WriteEndObject();
        }
        Line(buf);
    }

    public void Write(RecordedFrame f, IReadOnlyList<WorldRequest> requests)
    {
        var buf = new ArrayBufferWriter<byte>(4096);
        using (var j = new Utf8JsonWriter(buf, Options))
        {
            j.WriteStartObject();
            j.WriteNumber("n", f.N);
            j.WriteNumber("t", f.T);
            j.WriteNumber("server", f.Server);
            j.WriteNumber("sel", f.Selection);
            if (f.Place is { } p) WorldDump.WritePosition(j, "place", p); else j.WriteNull("place");
            Blobs(j, "recv", f.Received);
            Blobs(j, "sent", f.Sent);
            if (f.Chat.Count > 0)
            {
                j.WriteStartArray("chat");
                foreach (var (type, text) in f.Chat) { j.WriteStartArray(); j.WriteNumberValue(type); j.WriteStringValue(text); j.WriteEndArray(); }
                j.WriteEndArray();
            }
            if (requests.Count > 0)
            {
                j.WriteStartArray("reqs");
                foreach (WorldRequest r in requests) WriteRequest(j, r);
                j.WriteEndArray();
            }
            if (f.Digest != null) j.WriteString("digest", f.Digest);
            j.WriteEndObject();
        }
        Line(buf);
    }

    public static void WriteRequest(Utf8JsonWriter j, WorldRequest r)
    {
        j.WriteStartObject();
        j.WriteString("op", r.Op);
        j.WriteStartObject("args");
        foreach (var (k, v) in r.Args)
        {
            j.WritePropertyName(k);
            switch (v)
            {
                case null: j.WriteNullValue(); break;
                case bool b: j.WriteBooleanValue(b); break;
                case string s: j.WriteStringValue(s); break;
                case uint u: j.WriteNumberValue(u); break;
                case int i: j.WriteNumberValue(i); break;
                case float x: j.WriteNumberValue(x); break;
                case double d: j.WriteNumberValue(d); break;
                case IEnumerable<uint> list:
                    j.WriteStartArray();
                    foreach (uint e in list) j.WriteNumberValue(e);
                    j.WriteEndArray();
                    break;
                default: j.WriteStringValue(v.ToString()); break;
            }
        }
        j.WriteEndObject();
        j.WriteEndObject();
    }

    private static void Blobs(Utf8JsonWriter j, string name, List<byte[]> blobs)
    {
        if (blobs.Count == 0) return;
        j.WriteStartArray(name);
        foreach (byte[] b in blobs) j.WriteBase64StringValue(b);
        j.WriteEndArray();
    }

    private void Line(ArrayBufferWriter<byte> buf)
    {
        _out.Write(buf.WrittenSpan);
        _out.WriteByte((byte)'\n');
    }

    public void Flush() => _out.Flush();
    public void Dispose() => _out.Dispose();
}

public static class RecordingReader
{
    /// <summary>The header's fields, then every frame in order.</summary>
    public static (Dictionary<string, string> Header, List<RecordedFrame> Frames) Read(string path)
    {
        var header = new Dictionary<string, string>();
        var frames = new List<RecordedFrame>();
        bool first = true;
        foreach (string line in File.ReadLines(path))
        {
            if (line.Length == 0) continue;
            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement e = doc.RootElement;
            if (first)
            {
                first = false;
                if (!e.TryGetProperty("format", out JsonElement fmt) || fmt.GetString() != RecordingWriter.Format)
                    throw new InvalidDataException($"{path} is not a {RecordingWriter.Format} recording");
                foreach (JsonProperty p in e.EnumerateObject()) header[p.Name] = p.Value.ToString();
                continue;
            }
            frames.Add(Frame(e));
        }
        return (header, frames);
    }

    private static RecordedFrame Frame(JsonElement e)
    {
        var f = new RecordedFrame
        {
            N = e.GetProperty("n").GetInt64(),
            T = e.GetProperty("t").GetInt64(),
            Server = e.GetProperty("server").GetDouble(),
            Selection = e.GetProperty("sel").GetUInt32(),
        };
        if (e.TryGetProperty("place", out JsonElement p) && p.ValueKind == JsonValueKind.Object)
            f.Place = new WorldPosition(p.GetProperty("cell").GetUInt32(), p.GetProperty("x").GetSingle(), p.GetProperty("y").GetSingle(),
                p.GetProperty("z").GetSingle(), p.GetProperty("qw").GetSingle(), p.GetProperty("qx").GetSingle(),
                p.GetProperty("qy").GetSingle(), p.GetProperty("qz").GetSingle());
        if (e.TryGetProperty("recv", out JsonElement r)) foreach (JsonElement b in r.EnumerateArray()) f.Received.Add(b.GetBytesFromBase64());
        if (e.TryGetProperty("sent", out JsonElement s)) foreach (JsonElement b in s.EnumerateArray()) f.Sent.Add(b.GetBytesFromBase64());
        if (e.TryGetProperty("chat", out JsonElement c))
            foreach (JsonElement line in c.EnumerateArray()) f.Chat.Add((line[0].GetUInt32(), line[1].GetString() ?? ""));
        if (e.TryGetProperty("reqs", out JsonElement q))
            foreach (JsonElement req in q.EnumerateArray()) f.Requests.Add((req.GetProperty("op").GetString() ?? "", req.GetProperty("args").GetRawText()));
        if (e.TryGetProperty("digest", out JsonElement d)) f.Digest = d.GetString();
        return f;
    }
}
