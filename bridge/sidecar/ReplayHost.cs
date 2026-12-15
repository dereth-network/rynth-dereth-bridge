// ============================================================================
//  rynth-sidecar - ReplayHost.cs
//  `rynth-sidecar replay-host --recording <file> --endpoint-file <file> [options]`: the host
//  side of the plugin contract in mirror mode, playing a recording instead of a game.
//
//  It listens on a named pipe for this user only (nothing on the network), writes the
//  endpoint file ({ endpoint, token, host, pid }) a client discovers it by, takes one
//  client's hello (the token, mirror mode), welcomes it, and sends one frame per recorded
//  tick, as a client in mirror mode would:
//
//    messages  the tick's received messages in order, then those sent the tick before;
//    events    the chat window's lines (`chat.line`, the chat.lines feed);
//    facts     time (local, server), selection, player_place (exact, with its rotation).
//
//  In lockstep it waits for each frame-done; at --speed 1 it keeps the recording's pace,
//  at 0 it sends as fast as the client takes them. Every call the client makes is answered
//  (an action's id for `act.request`, null otherwise) and written to the calls log; with
//  `--selection requested` the selection fact follows the client's `act.select` requests,
//  as a client's selection would, instead of the recording's. At the end it says bye.
// ============================================================================

using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RemotePlugin.Sdk;
using RynthCore.Headless.Messages;

namespace RynthSidecar;

public static class ReplayHost
{
    private const int PipeBuffer = 1 << 20;

    public sealed record Options(string Recording, string EndpointFile, double Speed, bool RequestedSelection, string CallsLog, long MaxFrames);

    public static int Run(Options o)
    {
        var (header, frames) = RecordingReader.Read(o.Recording);
        if (o.MaxFrames > 0 && frames.Count > o.MaxFrames) frames = frames.Take((int)o.MaxFrames).ToList();
        Console.WriteLine($"replay-host: {frames.Count} frames from {o.Recording} ({string.Join(", ", header.Select(kv => kv.Key + "=" + kv.Value))})");

        string pipe = $"rynth-replay-{Environment.ProcessId}";
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, PipeBuffer, PipeBuffer);
        WriteEndpointFile(o.EndpointFile, "pipe:" + pipe, token);
        Console.WriteLine($"replay-host: listening on pipe:{pipe}; endpoint file {o.EndpointFile}");
        server.WaitForConnection();

        var reader = new FrameReader(server);
        RawFrame? first = reader.Read();
        if (first == null) { Console.Error.WriteLine("replay-host: the client closed before its hello"); return 1; }
        PluginValue hello = JsonCodec.Decode(first.Json.Span, first.Attachments);
        if (Messages.TypeOf(hello) != Messages.Hello
            || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hello.GetString("token") ?? ""), Encoding.ASCII.GetBytes(token)))
        {
            Console.Error.WriteLine("replay-host: a hello without the token; closing");
            return 1;
        }
        // One writer: a write that waits for the client to read never holds up reading its calls
        // (the client may be writing a call while it waits for an answer).
        var outbox = new System.Collections.Concurrent.BlockingCollection<byte[]>(boundedCapacity: 256);
        bool writeFailed = false;
        var writer = new Thread(() =>
        {
            try
            {
                foreach (byte[] bytes in outbox.GetConsumingEnumerable())
                {
                    server.Write(bytes, 0, bytes.Length);
                    server.Flush();
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { writeFailed = true; }
        }) { IsBackground = true, Name = "replay-host writer" };
        writer.Start();
        void Send(PluginValue m)
        {
            if (writeFailed) throw new IOException("the client stopped reading");
            outbox.Add(JsonCodec.Encode(m).ToBytes());
        }
        if (hello.GetString("mode") != Messages.ModeMirror)
        {
            Send(Messages.Make(Messages.Refused, ("reason", "this host offers mirror mode only")));
            outbox.CompleteAdding();
            writer.Join(TimeSpan.FromSeconds(5));
            return 1;
        }
        bool lockstep = hello.GetString("pace") == Messages.PaceLockstep;
        string pluginId = hello["plugin"].GetString("id") ?? "";
        Send(Messages.Make(Messages.Welcome,
            ("protocol", 1), ("api", "0.7"), ("game", "dereth"),
            ("host", PluginValue.Map(("name", "rynth-replay-host"), ("version", "0.1.0"))),
            ("plugin", PluginValue.Map(("id", pluginId))),
            ("capabilities", PluginValue.Map(("core", "full"), ("messages", "full"))),
            ("ops", "all"), ("unavailable", PluginValue.EmptyList), ("extensions", PluginValue.EmptyMap),
            ("feeds", PluginValue.List(Messages.FeedMessagesRaw, Messages.FeedFrameFacts, MirrorLink.ChatLinesFeed)),
            ("facts", PluginValue.List("time", "selection", "player_place")),
            ("limits", PluginValue.Map(("entry_ms", 4.0), ("load_entries", 25), ("frame_entries", 2))),
            ("mode", Messages.ModeMirror), ("pace", lockstep ? Messages.PaceLockstep : Messages.PaceFree), ("session", "pregame")));
        Console.WriteLine($"replay-host: welcomed {pluginId} ({(lockstep ? "lockstep" : "free")}, speed {o.Speed})");

        // The client's side: its calls (answered at once) and its frame-dones.
        using var calls = o.CallsLog.Length > 0 ? new StreamWriter(o.CallsLog) : null;
        var callCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        long currentFrame = 0, nextAction = 1;
        uint requestedSelection = 0;
        var frameDone = new SemaphoreSlim(0);
        bool closed = false;
        var readThread = new Thread(() =>
        {
            try
            {
                while (reader.Read() is { } raw)
                {
                    PluginValue m = JsonCodec.Decode(raw.Json.Span, raw.Attachments);
                    string type = Messages.TypeOf(m);
                    if (type == Messages.FrameDone) { frameDone.Release(); continue; }
                    if (type != Messages.Call) continue;
                    long id = Messages.RequireInt(m, "id");
                    string op = Messages.RequireString(m, "op");
                    PluginValue args = m["args"];
                    string name = op == "act.request" ? args.GetString("action") ?? op : op;
                    lock (callCounts)
                    {
                        callCounts[name] = callCounts.TryGetValue(name, out int c) ? c + 1 : 1;
                        calls?.WriteLine($"{Interlocked.Read(ref currentFrame)}\t{op}\t{Encoding.UTF8.GetString(JsonCodec.Encode(args).Json.Span)}");
                    }
                    PluginValue answer = PluginValue.Null;
                    if (op == "act.request")
                    {
                        answer = Interlocked.Increment(ref nextAction) - 1;
                        if (name == "act.select" && args["args"]["id"].Kind == ValueKind.Integer)
                            Volatile.Write(ref requestedSelection, args["args"]["id"].AsUInt32());
                    }
                    Send(Messages.Make(Messages.Result, ("id", id), ("ok", answer)));
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or ProtocolException or InvalidOperationException) { }
            closed = true;
            frameDone.Release(1000);
        }) { IsBackground = true, Name = "replay-host reader" };
        readThread.Start();

        var clock = Stopwatch.StartNew();
        long t0 = frames.Count > 0 ? frames[0].T : 0;
        List<byte[]> sentBefore = new();
        int sent = 0;
        foreach (RecordedFrame f in frames)
        {
            if (closed) break;
            if (o.Speed > 0)
            {
                long due = (long)((f.T - t0) / o.Speed);
                long wait = due - clock.ElapsedMilliseconds;
                if (wait > 0) Thread.Sleep((int)Math.Min(wait, 1000));
            }
            Interlocked.Exchange(ref currentFrame, f.N);
            var messages = f.Received.Select(b => PluginValue.Map(("dir", Messages.DirReceived), ("data", b)))
                .Concat(sentBefore.Select(b => PluginValue.Map(("dir", Messages.DirSent), ("data", b))));
            var events = f.Chat.Select((c, i) => PluginValue.Map(("event", "chat.line"),
                ("data", PluginValue.Map(("line", i + 1), ("text", c.Text), ("kind", ContractActions.Kind((int)c.Type)), ("type", c.Type)))));
            uint sel = o.RequestedSelection ? Volatile.Read(ref requestedSelection) : f.Selection;
            var facts = PluginValue.Map(
                ("time", PluginValue.Map(("local", f.T / 1000.0), ("server", f.Server))),
                ("selection", sel == 0 ? PluginValue.Null : sel),
                ("player_place", f.Place is { } p ? Place(p) : PluginValue.Null));
            try
            {
                Send(Messages.Make(Messages.Frame, ("n", f.N), ("messages", PluginValue.List(messages)), ("events", PluginValue.List(events)), ("facts", facts)));
            }
            catch (IOException) { break; }
            sentBefore = f.Sent.ToList();
            sent++;
            if (lockstep && !frameDone.Wait(TimeSpan.FromMinutes(2)))
            {
                Console.Error.WriteLine($"replay-host: no frame-done for frame {f.N} in 2 minutes; stopping");
                break;
            }
        }
        try { Send(Messages.Make(Messages.Bye, ("reason", "the recording is over"))); } catch (IOException) { }
        outbox.CompleteAdding();
        writer.Join(TimeSpan.FromSeconds(30));
        readThread.Join(TimeSpan.FromSeconds(30));
        lock (callCounts)
        {
            Console.WriteLine($"replay-host: sent {sent} of {frames.Count} frames in {clock.Elapsed.TotalSeconds:F1} s; calls by op or action:");
            foreach (var (k, v) in callCounts) Console.WriteLine($"  {k}\t{v}");
        }
        try { File.Delete(o.EndpointFile); } catch (IOException) { }
        return sent == frames.Count ? 0 : 1;
    }

    private static PluginValue Place(WorldPosition p) => PluginValue.Map(
        ("cell", p.Cell), ("x", (double)p.X), ("y", (double)p.Y), ("z", (double)p.Z),
        ("heading", (double)RynthCore.Headless.Session.ClientSession.HeadingDegrees(p)),
        ("qw", (double)p.Qw), ("qx", (double)p.Qx), ("qy", (double)p.Qy), ("qz", (double)p.Qz));

    private static void WriteEndpointFile(string path, string endpoint, string token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        using (var s = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        using (var j = new Utf8JsonWriter(s))
        {
            j.WriteStartObject();
            j.WriteString("endpoint", endpoint);
            j.WriteString("token", token);
            j.WriteString("host", "rynth-replay-host");
            j.WriteNumber("pid", Environment.ProcessId);
            j.WriteEndObject();
        }
        File.Move(tmp, path, overwrite: true);
    }
}
