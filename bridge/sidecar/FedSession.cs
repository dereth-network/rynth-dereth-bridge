// ============================================================================
//  rynth-sidecar - FedSession.cs
//  RynthCore's game session (GameSession) fed by another client, the mirror form:
//
//    in   Received(m)  every message the client received, in the order it applied them;
//         Sent(m)      every message the client sent;
//         Facts(f)     once a frame, what the wire doesn't say: the game clock, the
//                      selection, the player's place, and the window (its size, the
//                      camera, the radar) where the host draws one;
//         ChatLine()   each line the client's chat window prints, as it prints it;
//         Animating    whether the client's body still plays a motion it was given, as the
//                      host last answered (game.player.animating); null where it doesn't say;
//    out  one WorldRequest per game action the host asks for, to the sink: the action is read
//         back from the payload RynthCore built for it (Requests.Read), so the client makes it
//         with its own typed action, never as bytes.
//
//  The world model is RynthCore's own WorldState, given the same messages the UDP session
//  would give it, so everything the host derives from them (busy count, use-done and
//  error sequences, enchantment times, confirmations, the vendor, trades, training) is the
//  same. Nothing moves the player here: the player's place is the client's, from the facts
//  (or, with none, from the positions it reported to the server).
//
//  The chat the plugins hear is the client's chat window, line by line. The host's own
//  bridge also prints a line for the world model's transient notices, its refusals that carry
//  only a code, and each evade; the client prints those too, so its copy of each is dropped here.
//
//  A game event may come with its ordered-event envelope or with its own type first; the world
//  model is given the envelope either way (WithEnvelope).
//
//  The session state follows the messages: the character list puts it at character
//  select, PlayerCreate in the world, the server's log-off reply logging out.
//
//  Single-threaded: every call comes from the sidecar's frame thread.
// ============================================================================

using System.Buffers.Binary;
using RynthCore.Engine.Compatibility;
using RynthCore.Headless.Host;
using RynthCore.Headless.Messages;
using RynthCore.Headless.Net;
using RynthCore.Headless.Session;
using RynthCore.Headless.World;
using RynthCore.PluginSdk.Net;

namespace RynthSidecar;

/// <summary>One frame's facts. Null: the host said nothing about it this frame.</summary>
/// <param name="Screen">The window, the camera and the radar, on a host that draws a window; null where it draws none.</param>
public sealed record FrameFacts(double? LocalTime, double? ServerTime, uint? Selection, WorldPosition? Place, ScreenView? Screen = null);

public sealed class FedSession : GameSession
{
    /// <summary>How long a line the host derived itself waits for the client's copy of it.</summary>
    public const long DerivedLineMs = 3000;

    private readonly IRequestSink _sink;

    private double _serverTime;
    private long _serverTimeAtMs;
    private uint? _factSelection;
    private uint _hostSelection;
    private bool _announcing;
    private bool _placeFromFacts;
    private readonly List<(string Text, long At)> _derived = new();

    public FedSession(Func<long> nowMs, IRequestSink sink) : base(nowMs)
    {
        _sink = sink;
        // The host's bridge prints these itself (HostBridge): the client's copy of each is dropped (ChatLine).
        World.TransientMessage += t => Derived(t);
        World.InventoryFailed += (_, code) => Derived(RetailErrorText.For(code));
        World.Error += (code, text) => { if (text.Length == 0) Derived(RetailErrorText.For(code)); };
        World.Combat += c =>
        {
            if (c.Name.Length == 0) return;
            if (c.EventType == WorldEvent.EvasionAttacker) Derived($"{c.Name} evaded your attack.");
            else if (c.EventType == WorldEvent.EvasionDefender) Derived($"You evaded {c.Name}!");
        };
    }

    // ── state ───────────────────────────────────────────────────────────────

    public string Account { get; private set; } = "";
    public IReadOnlyList<(uint Id, string Name)> Characters { get; private set; } = Array.Empty<(uint, string)>();
    public override double ServerTimeNow => _serverTime <= 0 ? 0 : _serverTime + (NowMs - _serverTimeAtMs) / 1000.0;

    /// <summary>The host the plugins run in: the client's own selection becomes its selection.</summary>
    public HostContext? Host { get; set; }

    public event Action<uint>? WorldPicked;

    /// <summary>The player selected something in the client themselves (not what a plugin asked for).</summary>
    public event Action<uint>? PlayerSelected;

    /// <summary>
    /// The world's name as the host knows it (session.info's), for a sidecar that attached after the server named the
    /// world: the message stream carries the name once, as the connection starts. Kept only while the stream hasn't
    /// named it.
    /// </summary>
    public void HostNamed(string? world)
    {
        if (WorldName.Length == 0 && !string.IsNullOrWhiteSpace(world)) WorldName = world.Trim();
    }

    /// <summary>
    /// The account the player logged in with, as the host knows it (session.info's), for a sidecar that attached
    /// after the character list named it. Kept only while the stream hasn't named it.
    /// </summary>
    public void HostAccount(string? account)
    {
        if (Account.Length == 0 && !string.IsNullOrWhiteSpace(account)) Account = account.Trim();
    }

    /// <summary>The host's world.picked: the player picked <paramref name="obj"/> in the world for the plugins.</summary>
    public void Picked(uint obj) => WorldPicked?.Invoke(obj);

    public long ReceivedCount { get; private set; }
    public long SentCount { get; private set; }

    // ── in ──────────────────────────────────────────────────────────────────

    /// <summary>A message the client received (opcode first, a game event with its header).</summary>
    public void Received(ReadOnlyMemory<byte> message)
    {
        message = WithEnvelope(message);
        if (!ServerMessage.TryFromWire(message.Span, out ServerMessage msg)) return;
        ReceivedCount++;
        RaiseRawMessage(msg.Opcode, message);
        World.Apply(msg);
        ReadOnlySpan<byte> b = msg.Body;
        switch (msg.Opcode)
        {
            case Opcode.CharacterList:
                if (LoginMessages.TryParseCharacterList(b, out CharacterListData list))
                {
                    Account = list.Account;
                    Characters = list.Characters.Select(c => (c.Id, c.Name)).ToList();
                }
                SetState(SessionState.CharacterSelect);
                break;
            case Opcode.ServerName:
                if (LoginMessages.TryParseServerName(b, out _, out _, out string world)) WorldName = world;
                break;
            case Opcode.PlayerCreate:
                SetState(SessionState.InWorld);
                break;
            case Opcode.CharacterLogOff:
                SetState(SessionState.LoggingOut);
                break;
            case Opcode.AccountBoot:
                SetState(SessionState.Closed);
                break;
        }
    }

    /// <summary>
    /// A game event as the world model reads it: in its ordered-event envelope (0xF7B0, the
    /// recipient, a sequence, the event's type). A host may hand one over with its own type first
    /// and no envelope; it gets one here (the player as recipient, sequence 0). A message whose type
    /// is a top-level message's (0xF000 and up, the property, skill, attribute and vital updates,
    /// speech and emotes, stack sizes, removals) is left as it is.
    /// </summary>
    public ReadOnlyMemory<byte> WithEnvelope(ReadOnlyMemory<byte> message)
    {
        if (message.Length < 4) return message;
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(message.Span);
        if (IsTopLevel(type)) return message;
        UnwrappedEvents++;
        byte[] whole = new byte[message.Length + 12];
        BinaryPrimitives.WriteUInt32LittleEndian(whole, ServerMessage.GameEventOpcode);
        BinaryPrimitives.WriteUInt32LittleEndian(whole.AsSpan(4), World.Player.Id);
        message.Span.CopyTo(whole.AsSpan(12));
        return whole;
    }

    public static bool IsTopLevel(uint type)
        => type >= 0xF000 || PropertyWire.IsPropertyUpdateOpcode(type) || (type >= 0x02DB && type <= 0x02E9)
           || type is WorldOpcode.InventoryRemoveObject or WorldOpcode.SetStackSize or 0x019E
              or Opcode.HearEmote or Opcode.HearSoulEmote or Opcode.HearSpeech or Opcode.HearRangedSpeech;

    /// <summary>Game events that came without their envelope and were given one.</summary>
    public long UnwrappedEvents { get; private set; }

    /// <summary>A message the client sent (opcode first, a game action with its header).</summary>
    public void Sent(ReadOnlyMemory<byte> message)
    {
        ReadOnlySpan<byte> m = message.Span;
        if (m.Length < 4) return;
        SentCount++;
        uint opcode = BinaryPrimitives.ReadUInt32LittleEndian(m);
        switch (opcode)
        {
            case Opcode.CharacterEnterWorldRequest:
            case Opcode.CharacterEnterWorld:
                if (State == SessionState.CharacterSelect) SetState(SessionState.EnteringWorld);
                break;
            case Opcode.CharacterLogOff:
                if (State == SessionState.InWorld) SetState(SessionState.LoggingOut);
                break;
            case Opcode.GameAction when !_placeFromFacts && m.Length >= 12 + 32
                                        && BinaryPrimitives.ReadUInt32LittleEndian(m.Slice(8)) == ActionType.AutonomousPosition:
                // No place facts from this host: the position the client reported is the best there is.
                if (World.PlayerObject is { } me) me.Position = ReadPosition(m.Slice(12));
                break;
        }
    }

    /// <summary>The frame's facts, after its messages.</summary>
    public void Facts(FrameFacts f)
    {
        if (f.ServerTime is double st && st > 0)
        {
            _serverTime = st;
            _serverTimeAtMs = NowMs;
        }
        if (f.Place is { } place)
        {
            _placeFromFacts = true;
            if (World.PlayerObject is { } me) me.Position = place;
        }
        if (f.Selection is uint sel && sel != _factSelection)
        {
            _factSelection = sel;
            // The client's selection moved, and not to what a plugin asked for: the player picked it.
            if (sel != _hostSelection)
            {
                _hostSelection = sel;
                _announcing = true;
                try { Host?.ActSetSelected(sel); }
                finally { _announcing = false; }
                PlayerSelected?.Invoke(sel);
            }
        }
        if (f.Screen != null) Screen = f.Screen;
    }

    /// <summary>The client's window as the frame facts last told it (its size, the camera, the radar); null before any.</summary>
    public ScreenView? Screen { get; private set; }

    /// <summary>
    /// Whether the client's body still plays a motion it was given, as the host last answered; null where the host
    /// doesn't say (one without the read, or no answer yet). The plugins' cast gate is busy while it is true, as
    /// the engine's reads the client's motion queue.
    /// </summary>
    public bool? Animating { get; set; }

    /// <summary>
    /// The client says the character is in the world: for a source that joined after the server's
    /// PlayerCreate, the player's id from the client, as PlayerCreate would have given it.
    /// </summary>
    public void EnteredWorld(uint playerId)
    {
        if (playerId == 0 || State == SessionState.InWorld) return;
        if (World.Player.Id == 0)
        {
            World.Player.Id = playerId;
            World.OnPlayerKnown();
        }
        SetState(SessionState.InWorld);
    }

    /// <summary>A line of the client's chat window, as it printed it.</summary>
    public void ChatLine(uint chatType, string text)
    {
        if (TookDerived(text)) return;
        // The session's chat comes from the server's messages; the client's printed line is handed over as the
        // server's own message for a line of text and its kind (0xF7E0).
        byte[] body = new WireWriter(16 + text.Length).U32(Opcode.ServerMessage).String16L(text).U32(chatType).ToArray();
        if (ServerMessage.TryFromWire(body, out ServerMessage msg)) ReadChat(msg);
    }

    private void Derived(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        long now = NowMs;
        _derived.RemoveAll(d => now - d.At > DerivedLineMs);
        _derived.Add((text, now));
    }

    private bool TookDerived(string text)
    {
        long now = NowMs;
        int i = _derived.FindIndex(d => now - d.At <= DerivedLineMs && d.Text == text);
        if (i < 0) return false;
        _derived.RemoveAt(i);
        DerivedLinesDropped++;
        return true;
    }

    /// <summary>The client's lines dropped because the host's bridge had already printed them.</summary>
    public long DerivedLinesDropped { get; private set; }

    /// <summary>The host went away.</summary>
    public void Closed() => SetState(SessionState.Closed);

    private static WorldPosition ReadPosition(ReadOnlySpan<byte> p) => new(
        BinaryPrimitives.ReadUInt32LittleEndian(p),
        BinaryPrimitives.ReadSingleLittleEndian(p.Slice(4)), BinaryPrimitives.ReadSingleLittleEndian(p.Slice(8)),
        BinaryPrimitives.ReadSingleLittleEndian(p.Slice(12)), BinaryPrimitives.ReadSingleLittleEndian(p.Slice(16)),
        BinaryPrimitives.ReadSingleLittleEndian(p.Slice(20)), BinaryPrimitives.ReadSingleLittleEndian(p.Slice(24)),
        BinaryPrimitives.ReadSingleLittleEndian(p.Slice(28)));

    /// <summary>A place as the contract gives it (degrees clockwise from north) as a rotation about Z, as the headless walker makes one.</summary>
    public static WorldPosition PlaceFromHeading(uint cell, float x, float y, float z, float headingDegrees)
    {
        float yaw = -headingDegrees * MathF.PI / 180f;
        return new WorldPosition(cell, x, y, z, MathF.Cos(yaw / 2), 0, 0, MathF.Sin(yaw / 2));
    }

    // ── out: requests ───────────────────────────────────────────────────────

    private void Ask(string op, params (string, object?)[] args) => _sink.Request(WorldRequest.Of(op, args));

    /// <summary>Every game action the host asks for, read back into the request it stands for.</summary>
    protected override void SendAction(uint type, ReadOnlySpan<byte> payload)
    {
        WorldRequest? r = Requests.Read(type, payload, out string? why);
        _sink.Request(r ?? WorldRequest.Of("Unread", ("type", type), ("why", why ?? "")));
    }

    public override void SetAutoRun(bool on) => Ask("SetAutoRun", ("on", on));

    public override bool SetDriveMotion(uint motion, bool on, bool run = true)
    {
        if (motion is not (MotionCommand.WalkForward or MotionCommand.RunForward or MotionCommand.WalkBackwards or MotionCommand.TurnRight
            or MotionCommand.TurnLeft or MotionCommand.SideStepRight or MotionCommand.SideStepLeft or MotionCommand.Ready)) return false;
        Ask("SetDriveMotion", ("motion", motion), ("on", on), ("run", run));
        return true;
    }

    public override void StopCompletely() => Ask("StopCompletely");

    public override void FaceHeading(float headingDegrees)
    {
        if (!float.IsFinite(headingDegrees)) return;
        Ask("FaceHeading", ("heading", headingDegrees));
        // Plugins read the heading straight back (the engine writes it directly); the client's next place replaces it.
        if (World.PlayerObject is { Position: { } p } me)
            me.Position = ClientSession.WithHeading(p, headingDegrees * MathF.PI / 180f);
    }

    public override void Jump(float extent, float vx, float vy, float vz) => Ask("Jump", ("extent", extent), ("vx", vx), ("vy", vy), ("vz", vz));

    // ── what the player sees: the client's own screen ──────────────────────

    internal override bool HasChatWindow => true;

    internal override void ShowChat(string text, int chatType) => Ask("Print", ("text", text), ("chatType", chatType));

    internal override void ShowSelection(uint objectId)
    {
        if (_announcing) return;   // the host taking the client's own selection: nothing to ask for
        _hostSelection = objectId;
        Ask("Select", ("obj", objectId));
    }

    /// <summary>A line no plugin took and the host can't send as a game action (a chat channel, a reply): the client's chat sends it.</summary>
    public void SendChatLine(string line) => Ask("SendChatLine", ("line", line));
}
