using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Ev = RemotePlugin.Sdk.Events;
using M = RemotePlugin.Sdk.Messages;

namespace RemotePlugin.Sdk;

/// <summary>The host as an in-frame plugin sees it during one entry.</summary>
public interface IInFrameHost
{
    /// <summary>The host's welcome.</summary>
    Welcome Welcome { get; }

    /// <summary>The entry this host serves.</summary>
    long Entry { get; }

    /// <summary>True once the host has said <c>over</c>: every later call answers <c>late</c>.</summary>
    bool IsOver { get; }

    /// <summary>
    /// Calls an operation and waits for its answer. Only on the entry's own thread, while the entry
    /// runs. Throws <see cref="HostCallException"/> when the host answers an error.
    /// </summary>
    PluginValue Call(string op, PluginValue args);

    /// <summary>As <see cref="Call"/>, with an error answered as a value instead of thrown.</summary>
    CallResult TryCall(string op, PluginValue args);
}

/// <summary>
/// A plugin the host runs in its frame, as it runs a compiled one: <see cref="Init"/> once, then
/// <see cref="Deliver"/> for each event it hears. An exception out of either is the entry's error.
/// </summary>
public interface IInFramePlugin
{
    /// <summary>What a Lua plugin's entry file does at its top: subscribe, claim commands, declare windows.</summary>
    void Init(IInFrameHost host);

    /// <summary>One event, with the data a Lua handler receives. The answer is <c>null</c> for most events; for <c>plugin.unload</c> it is the state the next load receives.</summary>
    PluginValue Deliver(IInFrameHost host, string name, PluginValue data);
}

/// <summary>The host as a mirror plugin sees it. Safe to use from any thread.</summary>
public interface IMirrorHost
{
    Welcome Welcome { get; }

    /// <summary>
    /// Sends a call now, on the calling thread; the host takes it at its next plugin point and answers
    /// as of that frame. The task completes as soon as the result arrives, even while
    /// <see cref="IMirrorPlugin.OnFrame"/> runs and before the frames read ahead of it are delivered, or
    /// fails with <see cref="ConnectionClosedException"/> when the connection ends first. Its
    /// continuations never run on the SDK's reader thread.
    /// </summary>
    Task<CallResult> Call(string op, PluginValue args);
}

/// <summary>A plugin that keeps its own copy of the game from each frame's messages and facts.</summary>
public interface IMirrorPlugin
{
    /// <summary>Once, after the welcome and before the first frame: subscribe, claim commands.</summary>
    void Start(IMirrorHost host);

    /// <summary>
    /// One host frame, or several merged into one when they waited behind a slow call of this
    /// (<see cref="MirrorOptions.MergeFrames"/>). A host frame the host sent in pieces always arrives
    /// whole. In <see cref="Pace.Lockstep"/> the host waits until this returns.
    /// </summary>
    void OnFrame(IMirrorHost host, MirrorFrame frame);
}

/// <summary>How a mirror run treats frames that arrive faster than <see cref="IMirrorPlugin.OnFrame"/> takes them.</summary>
public sealed class MirrorOptions
{
    /// <summary>The default bound: 128 MiB, four of the largest frames the binding allows, and far more than a busy world entry's burst.</summary>
    public const long DefaultMaxQueuedBytes = 128L * 1024 * 1024;

    /// <summary>
    /// True (the default): frames that queued up while <c>OnFrame</c> ran arrive as one, their
    /// messages and events in order, the latest facts and the latest <c>n</c>; in
    /// <see cref="Pace.Lockstep"/>, its <c>frame-done</c> names that <c>n</c>. False: every host frame
    /// arrives as the host sent it. Either way, a host frame sent in pieces arrives as one.
    /// </summary>
    public bool MergeFrames { get; set; } = true;

    /// <summary>
    /// The most bytes of frames (as they were on the wire) that may wait for <c>OnFrame</c>, a host
    /// frame sent in pieces counted as all of its pieces. A frame that would pass it ends the run as
    /// <see cref="SessionEndKind.Backlog"/> and closes the connection.
    /// </summary>
    public long MaxQueuedBytes { get; set; } = DefaultMaxQueuedBytes;
}

public enum MessageDirection
{
    Received,
    Sent,
}

/// <summary>One game message as its bytes, reassembled, its type first and any envelope kept.</summary>
public readonly record struct GameMessage(MessageDirection Direction, ReadOnlyMemory<byte> Data);

/// <summary>One event, as the contract's events page names it, with its data.</summary>
public readonly record struct HostEvent(string Name, PluginValue Data)
{
    /// <summary>
    /// The data as the record the frames' schema declares for this event (<see cref="Ev.EventData.Parse"/>):
    /// <c>case ChatLine line:</c>. An event the schema did not name is an <see cref="Ev.UnknownEvent"/>.
    /// </summary>
    /// <exception cref="Ev.EventShapeException">The data is not the shape the schema declares.</exception>
    public Ev.EventData Typed => Ev.EventData.Parse(Name, Data);
}

/// <summary>A mirror frame: what the client applied and sent, the events the plugin hears, and the frame facts.</summary>
public sealed class MirrorFrame
{
    /// <summary>
    /// The host frame's number. It rises but can jump: frames merged into one, by the host for a
    /// plugin that fell behind or by this SDK (<see cref="MirrorOptions.MergeFrames"/>), carry the
    /// latest one's number, and every message and event still arrives once.
    /// </summary>
    public long N { get; init; }
    public IReadOnlyList<GameMessage> Messages { get; init; } = Array.Empty<GameMessage>();
    public IReadOnlyList<HostEvent> Events { get; init; } = Array.Empty<HostEvent>();

    /// <summary>
    /// <see cref="Events"/> as the records the frames' schema declares, each parsed as it is enumerated:
    /// <c>frame.TypedEvents.OfType&lt;ChatLine&gt;()</c>.
    /// </summary>
    public IEnumerable<Ev.EventData> TypedEvents => Events.Select(e => e.Typed);
    /// <summary>The facts the host filled, keyed as the contract names them; <see cref="PluginValue.EmptyMap"/> without the feed.</summary>
    public PluginValue Facts { get; init; } = PluginValue.EmptyMap;

    /// <summary><c>time.local</c>: the host's frame clock in seconds.</summary>
    public double? LocalTime => Facts["time"].TryGet("local", out var v) && v.Kind is ValueKind.Integer or ValueKind.Number ? v.AsDouble() : null;

    /// <summary><c>time.server</c>: the game's clock, once synchronized.</summary>
    public double? ServerTime => Facts["time"].TryGet("server", out var v) && v.Kind is ValueKind.Integer or ValueKind.Number ? v.AsDouble() : null;

    /// <summary><c>selection</c>: the selected object's id, or null.</summary>
    public uint? Selection => Facts.TryGet("selection", out var v) && v.Kind == ValueKind.Integer ? v.AsUInt32() : null;

    /// <summary>A <c>frame</c> message; <paramref name="more"/> says the host frame goes on in the next one.</summary>
    internal static MirrorFrame Parse(PluginValue m, out bool more)
    {
        long n = RequireField(m, "n");
        more = false;
        if (m.TryGet("more", out var mo))
        {
            more = mo.Kind == ValueKind.Bool ? mo.AsBool() : throw new ProtocolException("A frame's \"more\" is true or false.");
        }
        var messages = new List<GameMessage>();
        if (m.TryGet("messages", out var list))
        {
            if (list.Kind != ValueKind.List)
            {
                throw new ProtocolException("A frame's \"messages\" is a list.");
            }
            foreach (var item in list.AsList())
            {
                var dir = item.GetString("dir") switch
                {
                    M.DirReceived => MessageDirection.Received,
                    M.DirSent => MessageDirection.Sent,
                    var other => throw new ProtocolException($"A frame message's \"dir\" is \"{other}\"."),
                };
                var data = item["data"];
                if (data.Kind != ValueKind.Bytes)
                {
                    throw new ProtocolException("A frame message's \"data\" is bytes.");
                }
                messages.Add(new GameMessage(dir, data.AsBytes()));
            }
        }
        var events = new List<HostEvent>();
        if (m.TryGet("events", out var evs))
        {
            if (evs.Kind != ValueKind.List)
            {
                throw new ProtocolException("A frame's \"events\" is a list.");
            }
            foreach (var e in evs.AsList())
            {
                events.Add(new HostEvent(RequireEventName(e), e["data"]));
            }
        }
        var facts = m.TryGet("facts", out var f) && f.Kind == ValueKind.Map ? f : PluginValue.EmptyMap;
        return new MirrorFrame { N = n, Messages = messages, Events = events, Facts = facts };
    }

    /// <summary>
    /// Consecutive frames as one: every message and event in order, the last frame's facts and <c>n</c>.
    /// The pieces of one host frame join the same way.
    /// </summary>
    internal static MirrorFrame Merge(IReadOnlyList<MirrorFrame> frames)
    {
        var messages = new List<GameMessage>();
        var events = new List<HostEvent>();
        foreach (var frame in frames)
        {
            messages.AddRange(frame.Messages);
            events.AddRange(frame.Events);
        }
        var last = frames[frames.Count - 1];
        return new MirrorFrame { N = last.N, Messages = messages, Events = events, Facts = last.Facts };
    }

    private static long RequireField(PluginValue m, string field) =>
        m.TryGet(field, out var v) && v.Kind == ValueKind.Integer ? v.AsInt64() : throw new ProtocolException($"A frame needs a whole-number \"{field}\".");

    // A frame's events carry no "t": they are not messages.
    private static string RequireEventName(PluginValue e) =>
        e.TryGet("event", out var v) && v.Kind == ValueKind.String ? v.AsString() : throw new ProtocolException("A frame's event needs a string \"event\".");
}

public enum SessionEndKind
{
    /// <summary>The host said <c>bye</c>.</summary>
    Bye,
    /// <summary>The connection closed without a <c>bye</c>.</summary>
    Closed,
    /// <summary>The host sent something that broke the protocol, or a frame past a limit; the SDK closed the connection.</summary>
    ProtocolError,
    /// <summary>The plugin cancelled the run.</summary>
    Cancelled,
    /// <summary>A mirror plugin fell behind: its waiting frames passed <see cref="MirrorOptions.MaxQueuedBytes"/>; the SDK closed the connection.</summary>
    Backlog,
}

/// <summary>Why a run ended.</summary>
public sealed record SessionEnd(SessionEndKind Kind, string Reason, Exception? Error = null);
