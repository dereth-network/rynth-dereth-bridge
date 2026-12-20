// ============================================================================
//  rynth-sidecar - MirrorLink.cs
//  The sidecar's side of the plugin contract in mirror mode, on the .NET client
//  (RemotePlugin.Sdk). Its hello asks for the raw messages, the frame facts and the chat
//  window's lines; once at the start it claims the commands Rynth's plugins parse. Then, for each frame the host sends:
//
//    1. the answers to earlier calls, and the outcomes of earlier actions;
//    2. the frame's messages into the fed session, received then sent, in order;
//    3. the frame's facts (game clock, selection, the player's place);
//    4. its events: chat lines to the chat window, claimed commands to the chat bar;
//    5. the host tick: plugin events, the plugins' Tick, the status files.
//
//  Once a frame, with no earlier ask still out, it asks the host whether the character's body still
//  plays a motion it was given (game.player.animating) for the plugins' cast gate; the answer
//  is the next frame's.
//
//  Every request the plugins' actions become goes out as soon as it is made, as the
//  contract calls ContractActions names (most through `act.request`); its result (the
//  action's id, or an error) and its end (`action.completed`, `action.failed`) come back
//  later and are counted. A use or a cast the host never sent (refused by its own checks,
//  its queue or the world's policy) gives back the busy count it took, as the server's
//  use-done would have.
//
//  The spell bar's "Casting X" line, and its refusals of a cast before anything is sent: the host
//  prints them for a plugin's cast too, naming the action that caused them; the sidecar keeps those
//  of its own casts from the plugins (IsOwnCastLine).
//
//  The run lock: a plugin here holds autorun on while it steers with turn keys and turns to
//  headings. The host keeps a plugin's own run lock through its nav.face, and lets go of it when
//  its held key's or jump's movement ends; so when one of those ends while the plugin still wants
//  to run, the lock is asked for again.
//
//  Everything runs on the SDK's frame thread, the one that calls OnFrame: results that
//  arrive on other threads are queued and taken at the next frame.
// ============================================================================

using System.Collections.Concurrent;
using RemotePlugin.Sdk;
using RynthCore.Headless.Messages;
using RynthCore.Headless.Session;

namespace RynthSidecar;

public sealed class MirrorLink : IMirrorPlugin, IRequestSink
{
    /// <summary>The feed that carries each line the client prints, as chat.line events.</summary>
    public const string ChatLinesFeed = "chat.lines";

    private readonly FedSession? _fed;
    private readonly IReadOnlyList<string> _claims;
    private readonly ConcurrentQueue<Action> _answers = new();
    private readonly Dictionary<long, (string Name, WorldRequest Request)> _actions = new();
    private IMirrorHost? _host;
    private bool _autoRun;
    private string? _heldKey;          // the movement key a plugin holds, which a nav.motion holds for it
    private long _heldAction = -1;     // that nav.motion's action id, once answered
    private WorldRequest? _heldRequest;
    /// <summary>The ids the host gave the sidecar's latest casts, oldest first, and the same as a set.</summary>
    private readonly Queue<long> _ownCastOrder = new();
    private readonly HashSet<long> _ownCastIds = new();
    /// <summary>The most of the sidecar's casts whose lines are still recognised: a cast's lines come in the
    /// frame after it goes out, so only the latest ever matter.</summary>
    public const int OwnCastsKept = 64;
    private readonly Dictionary<long, Action<bool, string>> _ownActions = new();
    private readonly Dictionary<long, Action<bool, string, PluginValue>> _ownValued = new();

    /// <summary>Each frame event the link doesn't handle itself, for the sidecar's other parts (the faces' contract).</summary>
    public event Action<HostEvent>? OtherEvent;

    /// <summary>The frame facts of the last frame.</summary>
    public PluginValue Facts { get; private set; } = PluginValue.Null;

    /// <summary>Requests the source made, by op; contract calls made, by op; their errors; requests with no call, by op and why.</summary>
    public readonly SortedDictionary<string, int> RequestCounts = new(StringComparer.Ordinal);
    public readonly SortedDictionary<string, int> CallCounts = new(StringComparer.Ordinal);
    public readonly SortedDictionary<string, int> ErrorCounts = new(StringComparer.Ordinal);
    public readonly SortedDictionary<string, int> FailedCounts = new(StringComparer.Ordinal);
    public readonly SortedDictionary<string, (int Count, string Why)> Unmapped = new(StringComparer.Ordinal);
    public int Completed { get; private set; }
    /// <summary>Key releases for a key the host isn't holding (nothing to stop), and repeats of a key already held.</summary>
    public int KeyNoOps { get; private set; }
    /// <summary>The client's "Casting X" status lines that answered the sidecar's own casts, kept from the plugins.</summary>
    public int OwnCastLines { get; private set; }
    /// <summary>Times the run lock was asked for again after one of the sidecar's own movements ended.</summary>
    public int RunLockRestored { get; private set; }
    public long Frames { get; private set; }
    public long Messages { get; private set; }
    public long ChatLines { get; private set; }
    /// <summary>The host's answers in, waiting for the next frame.</summary>
    public int AnswersWaiting => _answers.Count;

    private int _unanswered;
    /// <summary>Calls sent whose answers haven't come in yet.</summary>
    public int Unanswered => Volatile.Read(ref _unanswered);

    /// <summary>The host tick, after the frame is in the source.</summary>
    public Action<MirrorFrame>? Tick { get; set; }
    /// <summary>A claimed command the player typed, as the chat bar line.</summary>
    public Action<string>? Command { get; set; }
    /// <summary>A use or a cast that was never sent, and why.</summary>
    public Action<WorldRequest, string>? Unsent { get; set; }
    public Action<string>? Log { get; set; }
    /// <summary>Each message as it arrives (frame, direction, length, the first bytes), for diagnosing a host.</summary>
    public TextWriter? Trace { get; set; }

    public MirrorLink(FedSession? fed, IReadOnlyList<string> claims)
    {
        _fed = fed;
        _claims = claims;
    }

    public FedSession Fed => _fed ?? throw new InvalidOperationException("no source");

    /// <summary>The host, once the link has started.</summary>
    public IMirrorHost? Host => _host;

    public void Start(IMirrorHost host)
    {
        _host = host;
        // The chat window's lines come with the chat.lines feed; a host without it is asked for the event.
        if (!host.Welcome.Feeds.Contains(ChatLinesFeed)) Call("events.subscribe", PluginValue.Map(("event", "chat.line")), null);
        // The host's own word that the character is in the world, for a sidecar that missed PlayerCreate.
        Call("events.subscribe", PluginValue.Map(("event", "session.enter_world")), null);
        // The player's picks in the world, on a host with world.picks (others refuse the listening).
        Call("events.subscribe", PluginValue.Map(("event", "world.picked")), null);
        foreach (string verb in _claims)
            Call("commands.add", PluginValue.Map(("verb", verb), ("help", $"/{verb}: a Rynth plugin's command")), null);
        // The world's name and the account, for a sidecar that attached after the server named them (RynthInventory
        // and RynthOracle file a character under its world and account, and wait for the world).
        CallThen("session.info", PluginValue.EmptyMap, r =>
        {
            if (r.IsOk && r.Value.Kind == ValueKind.Map)
            {
                _fed?.HostNamed(r.Value.GetString("world"));
                _fed?.HostAccount(r.Value.GetString("account"));
            }
        });
    }

    /// <summary>Told each step of a frame (StallWatch).</summary>
    public Action<string>? Stage { get; set; }

    public void OnFrame(IMirrorHost host, MirrorFrame frame)
    {
        Frames++;
        if (Frames <= 3 || frame.N == 0)
            Log?.Invoke($"[mirror] frame {frame.N}: {frame.Messages.Count} messages, {frame.Events.Count} events (frame {Frames} here)");
        Stage?.Invoke($"frame {frame.N}: answers");
        while (_answers.TryDequeue(out Action? a)) a();
        Stage?.Invoke($"frame {frame.N}: {frame.Messages.Count} messages");
        FedSession fed = Fed;
        foreach (GameMessage m in frame.Messages)
        {
            Messages++;
            Trace?.WriteLine($"{frame.N}	{m.Direction}	{m.Data.Length}	{Convert.ToHexString(m.Data.Span.Slice(0, Math.Min(24, m.Data.Length)))}");
            if (m.Direction == MessageDirection.Received) fed.Received(m.Data);
            else fed.Sent(m.Data);
        }
        Stage?.Invoke($"frame {frame.N}: facts and {frame.Events.Count} events");
        Facts = frame.Facts;
        fed.Facts(ReadFacts(frame));
        AskAnimating(fed);
        foreach (HostEvent e in frame.Events)
        {
            if (Trace != null && e.Name != "chat.line") Trace.WriteLine($"{frame.N}	event	{e.Name}	{e.Data}");
            switch (e.Name)
            {
                case "chat.line":
                {
                    ChatLines++;
                    uint type = e.Data["type"].Kind == ValueKind.Integer ? e.Data["type"].AsUInt32() : 0;
                    string text = ChatText(e.Data);
                    long? action = e.Data["action"].Kind == ValueKind.Integer ? e.Data["action"].AsInt64() : null;
                    if (IsOwnCastLine(type, text, action)) { OwnCastLines++; break; }
                    fed.ChatLine(type, text);
                    break;
                }
                case "world.picked" when e.Data["object"].Kind == ValueKind.Integer:
                    fed.Picked(e.Data["object"].AsUInt32());
                    break;
                case "session.enter_world" when e.Data["id"].Kind == ValueKind.Integer:
                    fed.EnteredWorld(e.Data["id"].AsUInt32());
                    break;
                case "command":
                {
                    string args = e.Data.GetString("args") ?? "";
                    Command?.Invoke("/" + (e.Data.GetString("name") ?? "") + (args.Length > 0 ? " " + args : ""));
                    break;
                }
                case "action.completed" when e.Data["id"].Kind == ValueKind.Integer && _ownValued.Remove(e.Data["id"].AsInt64(), out var valued):
                    valued(true, "", e.Data["value"]);
                    break;
                case "action.failed" when e.Data["id"].Kind == ValueKind.Integer && _ownValued.Remove(e.Data["id"].AsInt64(), out var valuedFailed):
                    valuedFailed(false, Reason(e.Data.GetString("reason") ?? ""), PluginValue.Null);
                    break;
                case "action.completed" when e.Data["id"].Kind == ValueKind.Integer && _ownActions.Remove(e.Data["id"].AsInt64(), out var ownDone):
                    ownDone(true, "");
                    break;
                case "action.failed" when e.Data["id"].Kind == ValueKind.Integer && _ownActions.Remove(e.Data["id"].AsInt64(), out var ownFailed):
                    ownFailed(false, Reason(e.Data.GetString("reason") ?? ""));
                    break;
                case "action.completed":
                    if (e.Data["id"].Kind == ValueKind.Integer && _actions.Remove(e.Data["id"].AsInt64(), out var done))
                    {
                        Completed++;
                        HeldKeyEnded(e.Data["id"].AsInt64(), timedOut: true);
                        MovementEnded(done.Name);
                    }
                    break;
                case "action.failed":
                    if (e.Data["id"].Kind == ValueKind.Integer && _actions.Remove(e.Data["id"].AsInt64(), out var failed))
                    {
                        string why = e.Data.GetString("reason") ?? "";
                        Bump(FailedCounts, $"{failed.Name} ({failed.Request.Op}): {Reason(why)}");
                        if (NeverSent(why) && TakesBusy(failed.Request)) Unsent?.Invoke(failed.Request, why);
                        HeldKeyEnded(e.Data["id"].AsInt64(), timedOut: false);
                        MovementEnded(failed.Name);
                    }
                    break;
                default:
                    OtherEvent?.Invoke(e);
                    break;
            }
        }
        Tick?.Invoke(frame);
    }

    private bool _askingAnimating;

    /// <summary>
    /// Asks the host whether the character's body still plays a motion it was given, unless an ask is still out; the
    /// answer goes to the fed session at the next frame (null where the host has no such read). Not counted as a
    /// call: it is the sidecar's own reading, every frame.
    /// </summary>
    private void AskAnimating(FedSession fed)
    {
        if (_host == null || _askingAnimating) return;
        _askingAnimating = true;
        _host.Call("player.get", PluginValue.Map(("field", "animating"))).ContinueWith(t => _answers.Enqueue(() =>
        {
            _askingAnimating = false;
            fed.Animating = t.IsCompletedSuccessfully && t.Result.IsOk && t.Result.Value.Kind == ValueKind.Bool
                ? t.Result.Value.AsBool() : null;
        }), TaskScheduler.Default);
    }

    /// <summary>The line as the chat window prints it, without the optional timestamp prefix the host gives apart.</summary>
    public static string ChatText(PluginValue line) => line.GetString("text") ?? "";

    public static FrameFacts ReadFacts(MirrorFrame frame)
    {
        PluginValue facts = frame.Facts;
        uint? selection = facts.TryGet("selection", out PluginValue sel) ? (sel.Kind == ValueKind.Integer ? sel.AsUInt32() : 0u) : null;
        WorldPosition? place = null;
        if (facts.TryGet("player_place", out PluginValue p) && p.Kind == ValueKind.Map && p["cell"].Kind == ValueKind.Integer)
        {
            float F(string k) => p[k].Kind is ValueKind.Integer or ValueKind.Number ? (float)p[k].AsDouble() : 0f;
            uint cell = p["cell"].AsUInt32();
            place = p.ContainsKey("qw")
                ? new WorldPosition(cell, F("x"), F("y"), F("z"), F("qw"), F("qx"), F("qy"), F("qz"))
                : FedSession.PlaceFromHeading(cell, F("x"), F("y"), F("z"), F("heading"));
        }
        return new FrameFacts(frame.LocalTime, frame.ServerTime, selection, place, ReadScreen(facts));
    }

    /// <summary>
    /// The window, the camera and the radar the facts tell, on a host that draws a window (one that fills
    /// <c>window</c>); null otherwise. A camera or a radar the host has none of is null within it.
    /// </summary>
    public static ScreenView? ReadScreen(PluginValue facts)
    {
        static bool Num(PluginValue v) => v.Kind is ValueKind.Integer or ValueKind.Number;
        static int I(PluginValue m, string k) => Num(m[k]) ? (int)m[k].AsDouble() : 0;
        if (!facts.TryGet("window", out PluginValue w) || w.Kind != ValueKind.Map) return null;
        CameraView? camera = null;
        if (facts.TryGet("camera", out PluginValue c) && c.Kind == ValueKind.Map)
        {
            double[]? M(string k) => c[k].Kind == ValueKind.List && c[k].AsList().Count == 16 && c[k].AsList().All(Num)
                ? c[k].AsList().Select(n => n.AsDouble()).ToArray() : null;
            PluginValue vp = c["viewport"];
            if (M("view") is { } view && M("projection") is { } projection && vp.Kind == ValueKind.Map)
                camera = new CameraView(view, projection, I(vp, "x"), I(vp, "y"), I(vp, "width"), I(vp, "height"));
        }
        RadarBox? radar = facts.TryGet("radar", out PluginValue r) && r.Kind == ValueKind.Map
            ? new RadarBox(I(r, "x"), I(r, "y"), I(r, "width"), I(r, "height")) : null;
        return new ScreenView(I(w, "width"), I(w, "height"), camera, radar);
    }

    // ── requests out ────────────────────────────────────────────────────────

    public void Request(WorldRequest r)
    {
        Bump(RequestCounts, r.Op);
        if (r.Op == "SetAutoRun") _autoRun = r.Bool("on");
        else if (r.Op == "StopCompletely") { _autoRun = false; _heldKey = null; }
        else if (r.Op == "SetDriveMotion" && HeldKey(r)) return;
        ContractActions.Mapping m = ContractActions.Map(r);
        if (m.Calls.Count == 0)
        {
            bool first = !Unmapped.TryGetValue(r.Op, out var u);
            Unmapped[r.Op] = (u.Count + 1, m.Gap ?? "");
            if (first) Log?.Invoke($"[mirror] {r.Op} has no contract call: {m.Gap}");
            return;
        }
        foreach (var (op, args) in m.Calls) Call(op, args, r);
    }

    private void Call(string op, PluginValue args, WorldRequest? r)
    {
        string name = op == "act.request" ? args.GetString("action") ?? op : op;
        Bump(CallCounts, name);
        if (_host == null)
        {
            Bump(ErrorCounts, $"{name}: not connected");
            return;
        }
        Interlocked.Increment(ref _unanswered);
        _host.Call(op, args).ContinueWith(t =>
        {
            _answers.Enqueue(() => Answered(name, r, t));
            Interlocked.Decrement(ref _unanswered);
        }, TaskScheduler.Default);
    }

    /// <summary>A call of the sidecar's own (not a plugin's request); its answer is handed to <paramref name="then"/> on the frame thread, at the next frame.</summary>
    public void CallThen(string op, PluginValue args, Action<CallResult> then)
    {
        Bump(CallCounts, op);
        if (_host == null)
        {
            Bump(ErrorCounts, $"{op}: not connected");
            then(CallResult.Error("not_connected", "not connected"));
            return;
        }
        Interlocked.Increment(ref _unanswered);
        _host.Call(op, args).ContinueWith(t =>
        {
            _answers.Enqueue(() =>
                then(t.IsCompletedSuccessfully ? t.Result : CallResult.Error("failed", t.Exception?.InnerException?.Message ?? "cancelled")));
            Interlocked.Decrement(ref _unanswered);
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// An action of the sidecar's own (act.request): <paramref name="done"/> is told on the frame thread whether
    /// it completed, and why not, once the host says. One the host refuses at the call goes to
    /// <paramref name="refused"/> with its reason, when given, else to <paramref name="done"/>.
    /// </summary>
    public void ActThen(string action, PluginValue args, Action<bool, string> done, Action<string>? refused = null) =>
        CallThen("act.request", PluginValue.Map(("action", action), ("args", args)), res =>
        {
            if (res.IsOk && res.Value.Kind == ValueKind.Integer) _ownActions[res.Value.AsInt64()] = done;
            else if (refused != null) refused(res.ErrorText ?? res.ErrorKind ?? "refused");
            else done(false, res.ErrorText ?? res.ErrorKind ?? "refused");
        });

    /// <summary>
    /// As <see cref="ActThen"/>, with the value the action settled with (action.completed's <c>value</c>: a key the
    /// player pressed, say; nil for most). A refusal at the call settles it at once as failed.
    /// </summary>
    public void ActValueThen(string action, PluginValue args, Action<bool, string, PluginValue> done) =>
        CallThen("act.request", PluginValue.Map(("action", action), ("args", args)), res =>
        {
            if (res.IsOk && res.Value.Kind == ValueKind.Integer) _ownValued[res.Value.AsInt64()] = done;
            else done(false, res.ErrorText ?? res.ErrorKind ?? "refused", PluginValue.Null);
        });

    private void Answered(string name, WorldRequest? r, Task<CallResult> t)
    {
        if (!t.IsCompletedSuccessfully)
        {
            Bump(ErrorCounts, $"{name}: {t.Exception?.InnerException?.GetType().Name ?? "cancelled"}");
            return;
        }
        CallResult res = t.Result;
        if (!res.IsOk)
        {
            Bump(ErrorCounts, $"{name}: {res.ErrorKind}");
            Log?.Invoke($"[mirror] {name} for {r}: {res.ErrorKind}: {res.ErrorText}");
            if (r != null && TakesBusy(r)) Unsent?.Invoke(r, res.ErrorKind ?? "");
            return;
        }
        if (r != null && res.Value.Kind == ValueKind.Integer)
        {
            _actions[res.Value.AsInt64()] = (name, r);
            if (r.Op == "Cast") NoteOwnCast(res.Value.AsInt64());
            if (name == "nav.motion" && ReferenceEquals(r, _heldRequest)) _heldAction = res.Value.AsInt64();
        }
    }

    /// <summary>
    /// The plugin's run lock outlives its turns. A plugin here steers a running character by holding
    /// a turn key or turning to a heading, and lets go of neither the run; the host keeps the run lock
    /// a plugin set through its nav.face, but lets go of it when a held key's or a jump's movement
    /// ends. So the lock is asked for again then, while the plugin still wants it.
    /// </summary>
    private void MovementEnded(string name)
    {
        if (!_autoRun || name is not ("nav.motion" or "nav.jump")) return;
        RunLockRestored++;
        Call("act.request", PluginValue.Map(("action", "nav.autorun"), ("args", PluginValue.Map(("on", true)))), null);
    }

    /// <summary>
    /// A movement key held or let go (the session's SetDriveMotion). The contract holds a key with a
    /// movement of its own (nav.motion with no time) until nav.release lets that control go; so a key
    /// is held once however often the plugin presses it, and let go only if it is held. Ready (no
    /// key) lets go of the run lock and of the key, as the session's drive does.
    /// True: handled here (the request needs nothing more).
    /// </summary>
    private bool HeldKey(WorldRequest r)
    {
        string? kind = ContractActions.MotionKind(r.U32("motion"));
        bool on = r.Bool("on");
        if (kind == null)
        {
            if (!on) { KeyNoOps++; return true; }
            _autoRun = false;
            _heldKey = null;
            Call("act.request", Act("nav.stop"), r);
            Call("act.request", Act("nav.autorun", ("on", false)), r);
            return true;
        }
        if (on)
        {
            if (_heldKey == kind) { KeyNoOps++; return true; }
            _heldKey = kind;
            HoldKey(r);
            return true;
        }
        if (_heldKey != kind) { KeyNoOps++; return true; }
        _heldKey = null;
        _heldAction = -1;
        Call("act.request", Act("nav.release", ("kind", kind)), r);
        return true;
    }

    private void HoldKey(WorldRequest r)
    {
        _heldRequest = r;
        _heldAction = -1;
        Call("act.request", Act("nav.motion", ("kind", _heldKey!), ("walk", !r.Bool("run"))), r);
    }

    /// <summary>The motion that held a key ended (let go, or interrupted, stopped or replaced): the key is no longer held.</summary>
    private void HeldKeyEnded(long id, bool timedOut)
    {
        if (id != _heldAction) return;
        _heldAction = -1;
        _heldKey = null;
    }

    private static PluginValue Act(string action, params (string Key, PluginValue Value)[] args)
        => PluginValue.Map(("action", action), ("args", PluginValue.Map(args)));

    /// <summary>The client's refusals of a cast before anything is sent, by how they begin.</summary>
    public static readonly string[] CastRefusals =
    {
        "This spell cannot be cast on ",
        "You must select a suitable target before casting this spell",
        "You do not have all of this spell's components",
    };

    private void NoteOwnCast(long id)
    {
        if (!_ownCastIds.Add(id)) return;
        _ownCastOrder.Enqueue(id);
        while (_ownCastOrder.Count > OwnCastsKept) _ownCastIds.Remove(_ownCastOrder.Dequeue());
    }

    /// <summary>
    /// A line the client printed for one of the sidecar's own casts: its status line "Casting X" (type 26), or
    /// its refusal of the cast before anything was sent (no target fit for the spell, no target, components
    /// missing). The host casts as the spell bar does, and the spell bar prints them; the engine Rynth's
    /// plugins know casts for a plugin without its checks or its lines, and RynthAi takes the line for the
    /// player casting by hand (and holds off for 3 s). The host names the action that caused a line it printed
    /// (chat.line's action), and only such a line: one naming the id of a cast the sidecar made is its own. A
    /// server's line, and a line of the player's own cast, name none.
    /// </summary>
    private bool IsOwnCastLine(uint type, string text, long? action)
    {
        if (action is not long id || !_ownCastIds.Contains(id)) return false;
        if (type == 26 && text.StartsWith("Casting ", StringComparison.Ordinal)) return true;
        return CastRefusals.Any(r => text.StartsWith(r, StringComparison.Ordinal));
    }

    private static bool TakesBusy(WorldRequest r) => r.Op is "Use" or "UseOn" or "Cast" or "VendorBuy" or "VendorSell";

    /// <summary>The host's own refusals, its queue's and the world's: nothing went to the server, so no use-done will come.</summary>
    private static bool NeverSent(string reason)
        => !(reason.StartsWith("refused (0x", StringComparison.Ordinal) || reason.StartsWith("failed (0x", StringComparison.Ordinal) || reason == "timeout");

    private static string Reason(string why) => why.StartsWith("refused (0x", StringComparison.Ordinal) || why.StartsWith("failed (0x", StringComparison.Ordinal) ? why : why.Split(':')[0];

    private static void Bump(SortedDictionary<string, int> d, string key) => d[key] = d.TryGetValue(key, out int n) ? n + 1 : 1;
}
