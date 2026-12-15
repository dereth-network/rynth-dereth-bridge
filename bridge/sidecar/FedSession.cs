// ============================================================================
//  rynth-sidecar - FedSession.cs
//  A world source fed by another client (IWorldSource, the mirror form):
//
//    in   Received(m)  every message the client received, in the order it applied them;
//         Sent(m)      every message the client sent;
//         Facts(f)     once a frame, what the wire doesn't say: the game clock, the
//                      selection, the player's place, and the window (its size, the
//                      camera, the radar) where the host draws one;
//         ChatLine()   each line the client's chat window prints, as it prints it;
//         Animating    whether the client's body still plays a motion it was given, as the
//                      host last answered (game.player.animating); null where it doesn't say;
//    out  one WorldRequest per plugin action, to the sink; the open vendor through its desk
//         (VendorDesk), when one is given.
//
//  The world model is RynthCore's own WorldState, given the same messages the UDP session
//  would give it, so everything the host derives from them (busy count, use-done and
//  error sequences, enchantment times, confirmations) is the same. Nothing is ever sent
//  raw and nothing moves the player here: the player's place is the client's, from the
//  facts (or, with none, from the positions it reported to the server).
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
using RynthCore.Headless.Messages;
using RynthCore.Headless.Session;
using RynthCore.Headless.World;
using RynthCore.PluginSdk.Net;

namespace RynthSidecar;

/// <summary>One frame's facts. Null: the host said nothing about it this frame.</summary>
/// <param name="Screen">The window, the camera and the radar, on a host that draws a window; null where it draws none.</param>
public sealed record FrameFacts(double? LocalTime, double? ServerTime, uint? Selection, WorldPosition? Place, ScreenView? Screen = null);

public sealed class FedSession : IWorldSource
{
    private readonly Func<long> _now;
    private readonly IRequestSink _sink;

    private double _serverTime;
    private long _serverTimeAtMs;
    private uint? _factSelection;
    private uint _hostSelection;
    private bool _announcing;
    private bool _placeFromFacts;

    public FedSession(Func<long> nowMs, IRequestSink sink)
    {
        _now = nowMs;
        _sink = sink;
        World = new WorldState(nowMs);
    }

    // ── IWorldSource: state ─────────────────────────────────────────────────

    public SessionState State { get; private set; } = SessionState.Connecting;
    public WorldState World { get; }
    public string WorldName { get; private set; } = "";
    public string Account { get; private set; } = "";
    public IReadOnlyList<(uint Id, string Name)> Characters { get; private set; } = Array.Empty<(uint, string)>();
    public long NowMs => _now();
    public double ServerTimeNow => _serverTime <= 0 ? 0 : _serverTime + (_now() - _serverTimeAtMs) / 1000.0;
    public float MoveSpeed => MotionCommand.RunSpeed * (World.PlayerRunRate ?? 1f);
    public bool PrintsChat => true;

    public event Action<uint, ReadOnlyMemory<byte>>? RawMessage;
    public event Action<SessionState>? StateChanged;
    public event Action<ChatLine>? Chat;
    public event Action<uint>? SelectionChanged;
    public event Action<uint>? WorldPicked;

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

    /// <summary>The client's camera, for the plugins' CameraAction (the sidecar's HostContract).</summary>
    public IClientCamera? Camera { get; set; }

    /// <summary>The client's world light, for the plugins' SetAmbientLightFloor and GetAmbientLight (the sidecar's
    /// HostContract).</summary>
    public IWorldLight? Light { get; set; }

    public long ReceivedCount { get; private set; }
    public long SentCount { get; private set; }

    // ── in ──────────────────────────────────────────────────────────────────

    /// <summary>A message the client received (opcode first, a game event with its header).</summary>
    public void Received(ReadOnlyMemory<byte> message)
    {
        message = WithEnvelope(message);
        if (!ServerMessage.TryFromWire(message.Span, out ServerMessage msg)) return;
        ReceivedCount++;
        RawMessage?.Invoke(msg.Opcode, message);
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
            _serverTimeAtMs = _now();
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
                try { SelectionChanged?.Invoke(sel); }
                finally { _announcing = false; }
            }
        }
        if (f.Screen != null) Screen = f.Screen;
    }

    /// <summary>The client's window as the frame facts last told it (its size, the camera, the radar); null before any.</summary>
    public ScreenView? Screen { get; private set; }

    /// <summary>
    /// Whether the client's body still plays a motion it was given, as the host last answered; null where the host
    /// doesn't say (one without the read, or no answer yet). The host's cast gate is busy while it is true, as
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
    public void ChatLine(uint chatType, string text) => Chat?.Invoke(new ChatLine(chatType, "", 0, text));

    /// <summary>The host went away.</summary>
    public void Closed() => SetState(SessionState.Closed);

    private void SetState(SessionState s)
    {
        if (State == s) return;
        State = s;
        StateChanged?.Invoke(s);
    }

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

    public void Use(uint obj) => Ask("Use", ("obj", obj));
    public void UseOn(uint source, uint target) => Ask("UseOn", ("source", source), ("target", target));
    public void Identify(uint obj) => Ask("Identify", ("obj", obj));
    public void QueryHealth(uint obj) => Ask("QueryHealth", ("obj", obj));
    public void SetCombatMode(uint mode) => Ask("SetCombatMode", ("mode", mode));
    public void Cast(uint spell, uint target) => Ask("Cast", ("spell", spell), ("target", target));
    public void MeleeAttack(uint target, uint height, float power) => Ask("MeleeAttack", ("target", target), ("height", height), ("power", power));
    public void MissileAttack(uint target, uint height, float accuracy) => Ask("MissileAttack", ("target", target), ("height", height), ("accuracy", accuracy));
    public void CancelAttack() => Ask("CancelAttack");
    public void MoveItem(uint item, uint container, int placement) => Ask("MoveItem", ("item", item), ("container", container), ("placement", placement));
    public void Wield(uint item, uint equipMask) => Ask("Wield", ("item", item), ("mask", equipMask));
    public void Drop(uint item) => Ask("Drop", ("item", item));
    public void Salvage(uint tool, IReadOnlyList<uint> items) => Ask("Salvage", ("tool", tool), ("items", items.ToArray()));
    public void Give(uint target, uint item, int amount) => Ask("Give", ("target", target), ("item", item), ("amount", amount));
    public void Merge(uint from, uint to, int amount) => Ask("Merge", ("from", from), ("to", to), ("amount", amount));
    public void Split(uint stack, uint container, int placement, int amount) => Ask("Split", ("stack", stack), ("container", container), ("placement", placement), ("amount", amount));
    public void StopViewing(uint container) => Ask("StopViewing", ("container", container));
    public void ConfirmationResponse(uint type, uint context, bool accept) => Ask("ConfirmationResponse", ("type", type), ("context", context), ("accept", accept));
    public void Say(string text) => Ask("Say", ("text", text));
    public void Tell(string target, string message) => Ask("Tell", ("target", target), ("message", message));
    public void Emote(string text) => Ask("Emote", ("text", text));
    public void SoulEmote(string text) => Ask("SoulEmote", ("text", text));
    public void SetAutoRun(bool on) => Ask("SetAutoRun", ("on", on));

    public bool SetDriveMotion(uint motion, bool on, bool run = true)
    {
        if (motion is not (MotionCommand.WalkForward or MotionCommand.RunForward or MotionCommand.WalkBackwards or MotionCommand.TurnRight
            or MotionCommand.TurnLeft or MotionCommand.SideStepRight or MotionCommand.SideStepLeft or MotionCommand.Ready)) return false;
        Ask("SetDriveMotion", ("motion", motion), ("on", on), ("run", run));
        return true;
    }

    public void StopCompletely() => Ask("StopCompletely");
    public void FaceHeading(float headingDegrees) => Ask("FaceHeading", ("heading", headingDegrees));
    public void Jump(float extent, float vx, float vy, float vz) => Ask("Jump", ("extent", extent), ("vx", vx), ("vy", vy), ("vz", vz));

    public void Select(uint obj)
    {
        if (_announcing) return;   // the host taking the client's own selection: nothing to ask for
        _hostSelection = obj;
        Ask("Select", ("obj", obj));
    }

    public void Print(string text, int chatType) => Ask("Print", ("text", text), ("chatType", chatType));

    public bool SendChatLine(string line)
    {
        Ask("SendChatLine", ("line", line));
        return true;
    }

    public bool Forget(uint id)
    {
        Ask("Forget", ("obj", id));
        return World.ForgetObject(id);
    }

    // ── vendors and trades between players: the host's, through the contract ──

    /// <summary>The open vendor, read and traded with through the contract (VendorDesk); null until one is given.</summary>
    public IVendorDesk? Vendors { get; set; }

    /// <summary>The client's own pages, for the plugins' AcPanel (the sidecar's HostContract).</summary>
    public IRetailPanels? Panels { get; set; }

    /// <summary>The plugins' Raise, through the contract (the sidecar's Trainer).</summary>
    public ITrainer? Trainer { get; set; }

    /// <summary>Each trade request is an action of the contract's (trade.open, trade.add and the rest).</summary>
    public bool Trades => true;

    public bool TradeOpen(uint target) => Asked("TradeOpen", ("target", target));
    public bool TradeAdd(uint item, uint slot) => Asked("TradeAdd", ("item", item), ("slot", slot));
    public bool TradeAccept() => Asked("TradeAccept");
    public bool TradeDecline() => Asked("TradeDecline");
    public bool TradeReset() => Asked("TradeReset");
    public bool TradeClose() => Asked("TradeClose");

    private bool Asked(string op, params (string, object?)[] args)
    {
        Ask(op, args);
        return true;
    }
}
