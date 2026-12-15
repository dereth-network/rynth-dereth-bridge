// The bridge: a Dereth plugin in mirror mode on one side, a RynthLink client on the other.
//
// Dereth to Rynth, once per Dereth frame:
//   the frame's received messages      -> SERVER_MESSAGE (a late join's snapshot as a replay)
//   the frame's sent game actions      -> OWN_ACTION, for those the bridge didn't ask for
//   the frame facts                    -> POSE, SERVER_TIME, SELECTION, CAMERA
//   a claimed command                  -> COMMAND
//   the windows' area and input        -> UI_VIEW, UI_INPUT
// Rynth to Dereth, as Rynth asks:
//   SEND_ACTION(_TRACKED)              -> the typed action (GameActions); never bytes
//   KEY, AUTORUN, STOP, FACE, JUMP     -> nav.* (Movement)
//   SELECT, PRINT                      -> act.select, chat.print
//   UI_TEXTURE, UI_FRAME               -> ui.immediate.texture, ui.immediate.frame (Panels)
//   DRAW3D                             -> overlay.batch (World)
//
// Everything runs on the SDK's frame thread (OnFrame); the host's answers, which arrive on other
// threads, are queued and taken at the start of the next frame.

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RemotePlugin.Sdk;
using RynthLink;

namespace RynthLinkBridge;

public sealed class Bridge : IMirrorPlugin, IRynthClient
{
    public const string Version = "0.1.0";
    public const string PanelsCommand = "rui";

    /// <summary>The chat kinds Dereth's chat.print takes, by AC's chat type (0 to 26).</summary>
    public static readonly string[] ChatKinds =
    {
        "default", "all_channels", "speech", "tell", "tell_sent", "system", "combat", "magic", "channel", "channel_sent",
        "social", "social_sent", "emote", "advancement", "abuse", "help", "appraisal", "spellcasting", "allegiance",
        "fellowship", "world_broadcast", "combat_enemy", "combat_self", "recall", "craft", "salvaging", "error",
    };

    /// <summary>
    /// Sent game actions that are never an OWN_ACTION: movement and the connection's own, and the health
    /// query Dereth makes itself for whatever is selected.
    /// </summary>
    private static readonly HashSet<uint> NotOwnActions = new() { 0xF61B, 0xF61C, 0xF753, 0x01E9, 0x00A1, 0x01BF };

    private const long OwedMs = 15_000, PoseEveryMs = 50, PoseIdleMs = 1000, TimeEveryMs = 1000, CameraEveryMs = 50,
        ReconnectMs = 5000, SummaryEveryMs = 60_000;
    private const long HistoryLimitBytes = 64L * 1024 * 1024;

    private readonly BridgeConfig _config;
    private readonly Log _log;
    private readonly Stats _stats = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ConcurrentQueue<Action> _answers = new();
    private readonly Panels _panels = new();
    private readonly Movement _movement = new();
    private readonly Dictionary<long, Pending> _actions = new();
    private readonly Dictionary<uint, Queue<long>> _owed = new();
    private IMirrorHost? _host;
    private LinkClient? _link;
    private bool _claimed, _everConnected;
    private readonly HashSet<string> _claims = new(StringComparer.OrdinalIgnoreCase);
    private string _account = "";
    private long _lastConnectTry = long.MinValue / 2, _lastPose = long.MinValue / 2, _lastTime = long.MinValue / 2,
        _lastCamera = long.MinValue / 2, _lastSummary;
    private Place? _place, _sentPlace;
    private uint? _sentSelection;
    private uint _askedSelection;
    private float[]? _sentCamera;
    private Panels.Modifiers _modifiers;
    private bool _frameOut;
    private UiFrameData? _nextFrame;
    private bool _viewSent;
    private (float, float, float, bool) _sentView;
    private Draw3DData? _pendingShapes;
    private bool _drawsWorld, _drawsWindows;
    private bool _inWorld;
    private uint _player;
    /// <summary>The session's received messages, for a replay whenever Rynth is reached in the world.</summary>
    private readonly History _history = new(HistoryLimitBytes);
    private readonly HashSet<string> _toldOnce = new();

    private sealed record Pending(string Name, uint RynthType, string? HeldKind);

    /// <summary>Every message, frame and call as it crosses, one a line, when RYNTHLINK_TRACE names a file.</summary>
    private readonly TextWriter? _trace = OpenTrace();

    private static TextWriter? OpenTrace()
    {
        string? path = Environment.GetEnvironmentVariable("RYNTHLINK_TRACE");
        if (string.IsNullOrWhiteSpace(path)) return null;
        return new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
    }

    private void Trace(string line) => _trace?.WriteLine($"{Now / 1000.0:F3} {line}");

    private static string Hex(ReadOnlySpan<byte> b, int most = 24) => Convert.ToHexString(b.Slice(0, Math.Min(most, b.Length)));

    public Bridge(BridgeConfig config, Log log)
    {
        _config = config;
        _log = log;
        _panels.Visible = config.PanelsVisible;
    }

    public Stats Stats => _stats;
    private long Now => _clock.ElapsedMilliseconds;

    // ── Dereth's side ───────────────────────────────────────────────────────

    public void Start(IMirrorHost host)
    {
        _host = host;
        Welcome w = host.Welcome;
        _drawsWorld = w.Capability("overlay.world") != null;
        _drawsWindows = w.Capability("ui.immediate") != null;
        _inWorld = w.Session == "world";
        _log.Line($"Dereth: {w.HostName} {w.HostVersion}, api {w.Api}, session {w.Session}, feeds {string.Join(" ", w.Feeds)}, " +
                  $"facts {string.Join(" ", w.Facts)}, ui.immediate {(_drawsWindows ? "yes" : "no")}, overlay.world {(_drawsWorld ? "yes" : "no")}");
        CallThen("commands.add", PluginValue.Map(("verb", PanelsCommand), ("help", "/rui: show or hide Rynth's windows")), _ => { });
        _claims.Add(PanelsCommand);
        // The account's name, for Rynth's hello (never the password). Before the login Dereth doesn't know it
        // yet: the hello waits for it (AskAccount), the messages kept meanwhile.
        try
        {
            Task<CallResult> info = host.Call("session.info", PluginValue.EmptyMap);
            if (info.Wait(3000) && info.Result.IsOk) _account = info.Result.Value.GetString("account") ?? "";
        }
        catch (Exception ex) when (ex is AggregateException or ConnectionClosedException) { }
        _accountDeadline = Now + AccountWaitMs;
        if (_account.Length > 0) Connect(wait: true);
        else _log.Line("the account isn't known yet (before the login): Rynth is reached once it is");
    }

    /// <summary>How long the hello waits for the account's name before it goes without one.</summary>
    private const long AccountWaitMs = 60_000;
    private long _accountDeadline;
    private bool _askingAccount;

    /// <summary>True while the hello still waits for the account: asks Dereth again, one question at a time.</summary>
    private bool AwaitingAccount(long now)
    {
        if (_account.Length > 0 || _everConnected || now >= _accountDeadline) return false;
        if (_askingAccount) return true;
        _askingAccount = true;
        CallThen("session.info", PluginValue.EmptyMap, r =>
        {
            _askingAccount = false;
            if (r.IsOk && r.Value.GetString("account") is { Length: > 0 } account) _account = account;
        });
        return true;
    }

    public void OnFrame(IMirrorHost host, MirrorFrame frame)
    {
        _stats.Frames++;
        while (_answers.TryDequeue(out Action? a)) a();
        long now = Now;
        if ((_link == null || !_link.Connected) && now - _lastConnectTry >= ReconnectMs && !AwaitingAccount(now)) Connect(wait: false);
        if (_link is { Ready: true } && !_claimed) Claim();

        bool snapshot = frame.N == 0;
        if (snapshot) _log.Line($"Dereth's snapshot: {frame.Messages.Count} messages of the session so far");
        bool replay = snapshot && frame.Messages.Count > 0 && _link is { Ready: true } && _link.ReplayBegin();
        if (replay) _stats.Replays++;
        foreach (GameMessage m in frame.Messages)
        {
            if (m.Direction == MessageDirection.Received) Received(m.Data, snapshot);
            else Sent(m.Data);
        }
        if (replay)
        {
            _link!.ReplayEnd();
            _log.Line($"replayed {frame.Messages.Count} messages to Rynth");
        }
        else if (snapshot && frame.Messages.Count > 0)
        {
            _log.Line("Rynth isn't reached yet: the snapshot is kept to replay when it is");
        }

        Facts(frame.Facts, now);
        foreach (HostEvent e in frame.Events) Event(e);

        _link?.Poll();
        if (_link is { Connected: false })
        {
            _log.Line($"Rynth's link closed: {_link.CloseReason}");
            Print($"[RynthLink] lost rynth-host ({_link.CloseReason}); trying again every {ReconnectMs / 1000} s.");
            _movement.Forget();
            CallThen("ui.immediate.frame", PluginValue.Map(("frame", PluginValue.Map(("windows", PluginValue.EmptyList))), ("data", Array.Empty<byte>())), _ => { });
            CallThen("overlay.batch", PluginValue.Map(("batch", PluginValue.Null)), _ => { });
            _link.Dispose();
            _link = null;
            _claimed = false;
        }
        ExpireOwed(now);
        if (now - _lastSummary >= SummaryEveryMs)
        {
            _lastSummary = now;
            _log.Line(_stats.Summary(now / 1000.0));
        }
    }

    private void Received(ReadOnlyMemory<byte> data, bool snapshot)
    {
        _stats.Received++;
        data = WithEnvelope(data);
        ReadOnlySpan<byte> m = data.Span;
        Trace($"recv {m.Length} {Hex(m)}");
        if (m.Length >= 4)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(m);
            if (type == 0xF7B0 && m.Length >= 16 && !snapshot)
            {
                uint ev = BinaryPrimitives.ReadUInt32LittleEndian(m.Slice(12));
                if (ev == 0x01AD) _stats.Kills++;        // the killer's notice: "You killed ..."
                else if (ev == 0x01AC) _stats.Deaths++;  // the victim's
            }
            else if (type == 0xF746)                      // the player's creation: in the world
            {
                _inWorld = true;
                if (m.Length >= 8) _player = BinaryPrimitives.ReadUInt32LittleEndian(m.Slice(4));
            }
            else if (type == 0xF653 || type == 0xF658) _inWorld = false;   // logged off, or the character list
        }
        if (_history.Add(m))
            _log.Line("the history kept for Rynth passed its bound and was dropped: until the next login, Rynth reached in the world will ask for a relog");
        // Not before Rynth's hello is answered: a Rynth reached again (rynth-host restarted) is sent the session as a
        // replay first, this message included, and only then the live stream.
        if (_link is { Connected: true } && _claimed) _link.ServerMessage(m);
    }

    /// <summary>
    /// A game event as it crossed the wire: in its ordered-event envelope (0xF7B0, the player, a sequence,
    /// the event's type). Dereth's stream gives the player's description (0x0013) with its own type
    /// first and no envelope; it gets one here, as RynthLink's SERVER_MESSAGE is the whole message.
    /// </summary>
    private ReadOnlyMemory<byte> WithEnvelope(ReadOnlyMemory<byte> message)
    {
        if (message.Length < 4) return message;
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(message.Span);
        if (IsTopLevel(type)) return message;
        _stats.Unwrapped++;
        if (TellOnce("unwrapped " + type)) _log.Line($"game event 0x{type:X4} came without its envelope: given one");
        byte[] whole = new byte[message.Length + 12];
        BinaryPrimitives.WriteUInt32LittleEndian(whole, 0xF7B0);
        BinaryPrimitives.WriteUInt32LittleEndian(whole.AsSpan(4), _player);
        message.Span.CopyTo(whole.AsSpan(12));
        return whole;
    }

    /// <summary>A message of its own, not a game event: 0xF000 and up, the property, skill, attribute and vital updates, speech and emotes, stack sizes, removals.</summary>
    public static bool IsTopLevel(uint type)
        => type >= 0xF000 || type is >= 0x02CD and <= 0x02E9
           || type is 0x0024 or 0x0197 or 0x019E or 0x01E0 or 0x01E2 or 0x02BB or 0x02BC;

    /// <summary>A message the client sent: a game action the bridge didn't ask for is Rynth's OWN_ACTION.</summary>
    private void Sent(ReadOnlyMemory<byte> data)
    {
        _stats.Sent++;
        ReadOnlySpan<byte> m = data.Span;
        Trace($"sent {m.Length} {Hex(m)}");
        if (m.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(m) != 0xF7B1) return;
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(m.Slice(8));
        if (NotOwnActions.Contains(type)) return;
        if (_owed.TryGetValue(GameActions.Kind(type), out Queue<long>? owed) && owed.Count > 0)
        {
            owed.Dequeue();
            _stats.OursSeen++;
            return;
        }
        if (_link is not { Ready: true }) return;
        _stats.OwnActions++;
        _link.OwnAction(type, m.Slice(12));
    }

    private void Facts(PluginValue facts, long now)
    {
        Place? place = World.ReadPlace(facts);
        if (place != null) _place = place;
        if (_link is not { Connected: true } || !_claimed) return;
        if (_place is { } p && (p != _sentPlace && now - _lastPose >= PoseEveryMs || now - _lastPose >= PoseIdleMs))
        {
            var (qw, qx, qy, qz) = World.Rotation(p.Heading);
            _link.Pose(p.Cell, p.X, p.Y, p.Z, qw, qx, qy, qz, onGround: true);
            _sentPlace = p;
            _lastPose = now;
            _stats.Poses++;
        }
        if (now - _lastTime >= TimeEveryMs && facts.TryGet("time", out PluginValue t) && t["server"].Kind is ValueKind.Integer or ValueKind.Number
            && t["server"].AsDouble() > 0)
        {
            _link.ServerTime(t["server"].AsDouble());
            _lastTime = now;
        }
        if (facts.TryGet("selection", out PluginValue sel))
        {
            uint s = sel.Kind == ValueKind.Integer ? sel.AsUInt32() : 0;
            if (s != _sentSelection)
            {
                _sentSelection = s;
                // The client's selection moved, and not to what Rynth asked for: the player picked it.
                if (s != _askedSelection)
                {
                    _askedSelection = s;
                    _link.Selection(s);
                }
            }
        }
        if (now - _lastCamera >= CameraEveryMs && World.Camera(facts, _place) is { } cam)
        {
            if (_sentCamera == null || !Same(_sentCamera, cam.Matrix))
            {
                _link.Camera(cam.Landblock, cam.Matrix, cam.Width, cam.Height);
                _sentCamera = cam.Matrix;
                _lastCamera = now;
                _stats.Cameras++;
            }
        }
        if (_pendingShapes != null && _place != null) SendShapes();
    }

    private static bool Same(float[] a, float[] b)
    {
        for (int i = 0; i < a.Length; i++)
            if (Math.Abs(a[i] - b[i]) > 1e-4f) return false;
        return true;
    }

    private void Event(HostEvent e)
    {
        switch (e.Name)
        {
            case "command":
                Command(e.Data.GetString("name") ?? "", e.Data.GetString("args") ?? "");
                break;
            case "ui.immediate.screen":
                _panels.Screen(e.Data);
                SendView();
                break;
            case "ui.immediate.input":
                if (_link is { Ready: true } && _panels.Visible)
                {
                    _panels.Input(_link, e.Data, ref _modifiers);
                    _stats.Inputs++;
                }
                break;
            case "action.completed" when e.Data["id"].Kind == ValueKind.Integer:
                Settled(e.Data["id"].AsInt64(), null);
                break;
            case "action.failed" when e.Data["id"].Kind == ValueKind.Integer:
                Settled(e.Data["id"].AsInt64(), e.Data.GetString("reason") ?? "");
                break;
        }
    }

    private void Command(string verb, string args)
    {
        if (verb.Equals(PanelsCommand, StringComparison.OrdinalIgnoreCase))
        {
            _panels.Visible = !_panels.Visible;
            SendView();
            if (!_panels.Visible) SendEmptyFrame();
            Print($"[RynthLink] Rynth's windows {(_panels.Visible ? "shown" : "hidden")} (/{PanelsCommand} again to {(_panels.Visible ? "hide" : "show")} them).");
            return;
        }
        string line = "/" + verb + (args.Length > 0 ? " " + args : "");
        Trace($"command {line}");
        if (_link is not { Ready: true })
        {
            Print("[RynthLink] rynth-host isn't connected: " + line + " went nowhere.");
            return;
        }
        if (_link.TryCommand(line)) _stats.Commands++;
        else Print("[RynthLink] not a Rynth command: " + line);
    }

    private void SendView()
    {
        if (_link is not { Ready: true } || !_panels.HasScreen) return;
        var v = _panels.View();
        if (_viewSent && v == _sentView) return;
        _link.UiView(v.Width, v.Height, v.Scale, v.Visible);
        _sentView = v;
        _viewSent = true;
        _log.Line($"panels: {v.Width}x{v.Height} at {v.Scale}, {(v.Visible ? "shown" : "hidden")}");
    }

    private void SendEmptyFrame()
        => CallThen("ui.immediate.frame", PluginValue.Map(("frame", PluginValue.Map(("windows", PluginValue.EmptyList))), ("data", Array.Empty<byte>())), _ => { });

    // ── Rynth's link ────────────────────────────────────────────────────────

    private void Connect(bool wait)
    {
        _lastConnectTry = Now;
        string discovery = _config.DiscoveryPath;
        if (!File.Exists(discovery))
        {
            if (TellOnce("no-discovery")) Print($"[RynthLink] rynth-host isn't running (no {discovery}); start it and this connects within {ReconnectMs / 1000} s.");
            return;
        }
        try
        {
            _link = LinkClient.Connect(this, $"Dereth (rynthlink-bridge {Version})", _account, _config.DatDir,
                _config.Capabilities, discovery, _config.Plugins);
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException
                                      or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            _link = null;
            if (TellOnce("connect-failed")) Print($"[RynthLink] couldn't reach rynth-host ({ex.Message}); trying again every {ReconnectMs / 1000} s.");
            _log.Line($"connect failed: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        _toldOnce.Remove("no-discovery");
        _toldOnce.Remove("connect-failed");
        _log.Line($"connected to rynth-host ({discovery}); asked for plugins: {(_config.Plugins.Count > 0 ? string.Join(" ", _config.Plugins) : "none beyond the bot")}");
        if (!wait) return;
        var until = Now + 5000;
        while (!_link.Ready && _link.Connected && Now < until)
        {
            _link.Poll();
            Thread.Sleep(10);
        }
        if (_link.Ready) Claim();
    }

    /// <summary>Once Rynth said hello: its words are claimed, the panels told, and any kept history replayed.</summary>
    private void Claim()
    {
        LinkClient link = _link!;
        _claimed = true;
        foreach (string prefix in link.CommandPrefixes)
        {
            string verb = prefix.TrimStart('/');
            if (verb.Length == 0 || !_claims.Add(verb)) continue;
            CallThen("commands.add", PluginValue.Map(("verb", verb), ("help", $"/{verb}: Rynth (through rynth-host)")), r =>
            {
                if (!r.IsOk) _log.Line($"/{verb} couldn't be claimed: {r.ErrorKind} {r.ErrorText}");
            });
        }
        _log.Line($"Rynth said hello: plugins {string.Join(" ", link.Plugins)}; could also run {string.Join(" ", link.OptionalPlugins)}; " +
                  $"features {string.Join(" ", link.Features)}; commands {string.Join(" ", link.CommandPrefixes)}");
        Print($"[RynthLink] connected to rynth-host: {string.Join(", ", link.Plugins)}. Commands: {string.Join(" ", link.CommandPrefixes)}; /{PanelsCommand} shows or hides Rynth's windows.");
        _viewSent = false;
        SendView();
        // Reached in the world, at first or after rynth-host restarted, Rynth is sent the session so far as a replay.
        // At first and before the world, the session's start goes on as it is, as it does to a Rynth that takes no
        // replay; a Rynth reached again takes the history only as a replay.
        bool first = !_everConnected;
        if (_history.Count > 0 && (first || _inWorld))
        {
            bool replay = _inWorld && link.ReplayBegin();
            if (!first && !replay)
                _log.Line("Rynth takes no replay: it asks for a relog");
            else
            {
                foreach (byte[] m in _history.Messages) link.ServerMessage(m);
                if (replay)
                {
                    link.ReplayEnd();
                    _stats.Replays++;
                }
                _log.Line($"{(replay ? "replayed" : "passed on")} the {_history.Count} messages of the session so far ({_history.Bytes} bytes)");
            }
        }
        else if (_everConnected && _inWorld && _history.Lost)
            _log.Line("the session's history outgrew its bound: Rynth asks for a relog");
        _everConnected = true;
    }

    // ── what Rynth asks for (IRynthClient), on the frame thread inside Poll ─

    public void SendAction(uint actionType, ReadOnlySpan<byte> payload) => Execute(actionType, payload);

    public ActionStatus SendActionTracked(uint actionType, ReadOnlySpan<byte> payload, out uint code)
    {
        code = 0;
        return Execute(actionType, payload) ? ActionStatus.Accepted : ActionStatus.Refused;
    }

    /// <summary>The action as typed contract calls; false when it can't be read or Dereth has no such action.</summary>
    private bool Execute(uint type, ReadOnlySpan<byte> payload)
    {
        DecodedAction d = GameActions.Decode(type, payload);
        Trace($"rynth action 0x{type:X4} {Hex(payload)} -> {(d.Refused ? "refused: " + d.Refusal : string.Join("; ", d.Calls.Select(c => c.Name + " " + c.Args)))}");
        _stats.Count(_stats.Requested, $"0x{type:X4}");
        if (d.Refused)
        {
            _stats.Count(_stats.Refused, d.Refusal!);
            if (TellOnce("refused " + type)) _log.Line($"refused: {d.Refusal}");
            return false;
        }
        if (d.Note != null && TellOnce("note " + type)) _log.Line($"0x{type:X4}: {d.Note}");
        foreach (ContractCall c in d.Calls)
        {
            if (c.Op == "act.request" || c.Op == "chat.send") Owe(type);
            Call(c, type, null);
        }
        return true;
    }

    public void Print(uint chatType, string text)
    {
        Trace($"rynth print {chatType}: {text}");
        if (_config.LogChat) _log.Line($"[chat {chatType}] {text}");
        CallThen("chat.print", PluginValue.Map(("text", text), ("style", chatType < ChatKinds.Length ? ChatKinds[chatType] : "default")), _ => { });
    }

    public void Key(uint motion, bool down, bool run) => Calls(_movement.Key(motion, down, run), down ? Movement.Kind(motion) : null);
    public void AutoRun(bool on) => Calls(_movement.AutoRun(on), null);
    public void Stop() => Calls(_movement.Stop(), null);
    public void Face(float headingDegrees) => Calls(Movement.Face(headingDegrees), null);
    public void Jump(float extent, float vx, float vy, float vz) => Calls(Movement.Jump(extent, vx, vy), null);

    public void Select(uint objectId)
    {
        _askedSelection = objectId;
        Call(objectId == 0 ? GameActions.Act("act.clear_selection") : GameActions.Act("act.select", ("id", objectId)), 0, null);
    }

    public void UiTexture(ulong id, int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (!_drawsWindows) return;
        if (width > Panels.MaxTextureSide || height > Panels.MaxTextureSide)
        {
            if (TellOnce("texture-size")) _log.Line($"a texture of {width}x{height} is larger than Dereth draws ({Panels.MaxTextureSide} a side)");
            return;
        }
        long dereth = _panels.TextureFor(id);
        _stats.Textures++;
        const int MaxCall = 12 * 1024 * 1024;
        if (rgba.Length <= MaxCall)
        {
            CallThen("ui.immediate.texture", PluginValue.Map(("id", dereth), ("width", width), ("height", height), ("pixels", rgba.ToArray())), TextureAnswer);
            return;
        }
        // Too large for one call: made cleared, then filled in bands of rows.
        CallThen("ui.immediate.texture", PluginValue.Map(("id", dereth), ("width", width), ("height", height), ("pixels", PluginValue.Null)), TextureAnswer);
        int rows = Math.Max(1, MaxCall / (width * 4));
        for (int y = 0; y < height; y += rows)
        {
            int h = Math.Min(rows, height - y);
            byte[] band = rgba.Slice(y * width * 4, h * width * 4).ToArray();
            CallThen("ui.immediate.texture", PluginValue.Map(("id", dereth), ("width", 0), ("height", 0),
                ("region", PluginValue.List(0, y, width, h)), ("pixels", band)), TextureAnswer);
        }
    }

    private void TextureAnswer(CallResult r)
    {
        if (!r.IsOk && TellOnce("texture " + r.ErrorText)) _log.Line($"Dereth refused a texture: {r.ErrorKind} {r.ErrorText}");
    }

    public void UiTextureDestroy(ulong id)
    {
        if (_panels.Released(id) is long dereth && dereth != 1)
            CallThen("ui.immediate.release", PluginValue.Map(("id", dereth)), _ => { });
    }

    public void UiFrame(UiFrameData frame)
    {
        if (!_drawsWindows) return;
        _stats.UiFrames++;
        _nextFrame = frame;
        SendFrame();
    }

    /// <summary>The newest of Rynth's frames, once Dereth has answered the last: a slow host skips frames, never queues them.</summary>
    private void SendFrame()
    {
        if (_frameOut || _nextFrame == null || _host == null) return;
        PluginValue args = _panels.Frame(_nextFrame);
        _nextFrame = null;
        _frameOut = true;
        _stats.FramesDrawn++;
        CallThen("ui.immediate.frame", args, r =>
        {
            _frameOut = false;
            if (!r.IsOk)
            {
                _stats.Count(_stats.CallErrors, $"ui.immediate.frame: {r.ErrorKind}");
                if (TellOnce("frame " + r.ErrorText)) _log.Line($"Dereth refused a frame of Rynth's windows: {r.ErrorKind} {r.ErrorText}");
            }
            SendFrame();
        });
    }

    public void Draw3D(Draw3DData shapes)
    {
        if (!_drawsWorld) return;
        _pendingShapes = shapes;
        if (_place != null) SendShapes();
    }

    private void SendShapes()
    {
        Draw3DData d = _pendingShapes!;
        _pendingShapes = null;
        _stats.ShapeBatches++;
        CallThen("overlay.batch", PluginValue.Map(("batch", World.Batch(d, _place))), r =>
        {
            if (!r.IsOk && TellOnce("batch " + r.ErrorText)) _log.Line($"Dereth refused Rynth's shapes in the world: {r.ErrorKind} {r.ErrorText}");
        });
    }

    // ── calls and their ends ────────────────────────────────────────────────

    private void Calls(IReadOnlyList<ContractCall> calls, string? holds)
    {
        foreach (ContractCall c in calls) Call(c, 0, c.Name == "nav.motion" ? holds : null);
    }

    private void Call(ContractCall c, uint rynthType, string? holds)
    {
        string name = c.Name;
        _stats.Count(_stats.Calls, name);
        CallThen(c.Op, c.Args, r =>
        {
            if (r.IsOk && r.Value.Kind == ValueKind.Integer && c.Op == "act.request")
            {
                long id = r.Value.AsInt64();
                _actions[id] = new Pending(name, rynthType, holds);
                if (holds != null) _movement.Holding(holds, id);
            }
            else if (!r.IsOk)
            {
                _stats.Count(_stats.CallErrors, $"{name}: {r.ErrorKind}");
                if (TellOnce($"err {name} {r.ErrorKind}")) _log.Line($"Dereth refused {name}: {r.ErrorKind} {r.ErrorText}");
                if (rynthType != 0) Unowe(rynthType);
            }
        });
    }

    private void Settled(long id, string? failure)
    {
        if (!_actions.Remove(id, out Pending? p)) return;
        if (failure == null) _stats.Completed++;
        else
        {
            _stats.Count(_stats.Failed, $"{p.Name}: {Reason(failure)}");
            // Nothing went to the server: no sent action will answer this one's debt.
            if (p.RynthType != 0 && NeverSent(failure)) Unowe(p.RynthType);
        }
        foreach (ContractCall c in _movement.Ended(p.Name, id)) Call(c, 0, null);
    }

    /// <summary>The host's own refusals, its queue's and the world's: nothing went to the server.</summary>
    private static bool NeverSent(string reason)
        => !(reason.StartsWith("refused (0x", StringComparison.Ordinal) || reason.StartsWith("failed (0x", StringComparison.Ordinal) || reason == "timeout");

    private static string Reason(string why)
        => why.StartsWith("refused (0x", StringComparison.Ordinal) || why.StartsWith("failed (0x", StringComparison.Ordinal) ? why : why.Split(':')[0];

    /// <summary>The client will send an action of this kind for one Rynth asked for: not Rynth's OWN_ACTION when it does.</summary>
    private void Owe(uint type)
    {
        uint kind = GameActions.Sends(type);
        if (!_owed.TryGetValue(kind, out Queue<long>? q)) _owed[kind] = q = new Queue<long>();
        q.Enqueue(Now + OwedMs);
    }

    private void Unowe(uint type)
    {
        if (_owed.TryGetValue(GameActions.Sends(type), out Queue<long>? q) && q.Count > 0) q.Dequeue();
    }

    private void ExpireOwed(long now)
    {
        foreach (Queue<long> q in _owed.Values)
            while (q.Count > 0 && q.Peek() < now) q.Dequeue();
    }

    private void CallThen(string op, PluginValue args, Action<CallResult> then)
    {
        if (_host == null) return;
        _host.Call(op, args).ContinueWith(t => _answers.Enqueue(() =>
            then(t.IsCompletedSuccessfully ? t.Result : CallResult.Error("failed", t.Exception?.InnerException?.Message ?? "cancelled"))),
            TaskScheduler.Default);
    }

    private void Print(string text) => CallThen("chat.print", PluginValue.Map(("text", text), ("style", "system")), _ => { });

    private bool TellOnce(string key) => _toldOnce.Add(key);

    /// <summary>The run ended: Rynth's session ends with the link.</summary>
    public void Close()
    {
        _link?.Dispose();
        _link = null;
        _log.Line(_stats.Summary(Now / 1000.0));
    }
}
