// ============================================================================
//  rynth-sidecar - TapSource.cs
//  The UDP session as the host's world source, with every request written down on its way
//  through: a decorator over ClientSession. What the session does is unchanged (each
//  request is sent as the session sends it); the recorder takes this frame's requests at
//  the end of each tick.
// ============================================================================

using RynthCore.Headless.Session;
using RynthCore.Headless.World;

namespace RynthSidecar;

public sealed class TapSource : IWorldSource
{
    private readonly ClientSession _s;
    private readonly IRequestSink _sink;

    public TapSource(ClientSession session, IRequestSink sink)
    {
        _s = session;
        _sink = sink;
    }

    public ClientSession Inner => _s;

    public SessionState State => _s.State;
    public WorldState World => _s.World;
    public string WorldName => _s.WorldName;
    public long NowMs => _s.NowMs;
    public double ServerTimeNow => _s.ServerTimeNow;
    public float MoveSpeed => _s.MoveSpeed;

    public event Action<uint, ReadOnlyMemory<byte>>? RawMessage { add => _s.RawMessage += value; remove => _s.RawMessage -= value; }
    public event Action<SessionState>? StateChanged { add => _s.StateChanged += value; remove => _s.StateChanged -= value; }
    public event Action<ChatLine>? Chat { add => _s.Chat += value; remove => _s.Chat -= value; }

    private void Ask(string op, params (string, object?)[] args) => _sink.Request(WorldRequest.Of(op, args));

    public void Use(uint obj) { Ask("Use", ("obj", obj)); _s.Use(obj); }
    public void UseOn(uint source, uint target) { Ask("UseOn", ("source", source), ("target", target)); _s.UseOn(source, target); }
    public void Identify(uint obj) { Ask("Identify", ("obj", obj)); _s.Identify(obj); }
    public void QueryHealth(uint obj) { Ask("QueryHealth", ("obj", obj)); _s.QueryHealth(obj); }
    public void SetCombatMode(uint mode) { Ask("SetCombatMode", ("mode", mode)); _s.SetCombatMode(mode); }
    public void Cast(uint spell, uint target) { Ask("Cast", ("spell", spell), ("target", target)); _s.Cast(spell, target); }
    public void MeleeAttack(uint target, uint height, float power) { Ask("MeleeAttack", ("target", target), ("height", height), ("power", power)); _s.MeleeAttack(target, height, power); }
    public void MissileAttack(uint target, uint height, float accuracy) { Ask("MissileAttack", ("target", target), ("height", height), ("accuracy", accuracy)); _s.MissileAttack(target, height, accuracy); }
    public void CancelAttack() { Ask("CancelAttack"); _s.CancelAttack(); }
    public void MoveItem(uint item, uint container, int placement) { Ask("MoveItem", ("item", item), ("container", container), ("placement", placement)); _s.MoveItem(item, container, placement); }
    public void Wield(uint item, uint equipMask) { Ask("Wield", ("item", item), ("mask", equipMask)); _s.Wield(item, equipMask); }
    public void Drop(uint item) { Ask("Drop", ("item", item)); _s.Drop(item); }
    public void Salvage(uint tool, IReadOnlyList<uint> items) { Ask("Salvage", ("tool", tool), ("items", items.ToArray())); _s.Salvage(tool, items); }
    public void Give(uint target, uint item, int amount) { Ask("Give", ("target", target), ("item", item), ("amount", amount)); _s.Give(target, item, amount); }
    public void Merge(uint from, uint to, int amount) { Ask("Merge", ("from", from), ("to", to), ("amount", amount)); _s.Merge(from, to, amount); }
    public void Split(uint stack, uint container, int placement, int amount) { Ask("Split", ("stack", stack), ("container", container), ("placement", placement), ("amount", amount)); _s.Split(stack, container, placement, amount); }
    public void StopViewing(uint container) { Ask("StopViewing", ("container", container)); _s.StopViewing(container); }
    public void ConfirmationResponse(uint type, uint context, bool accept) { Ask("ConfirmationResponse", ("type", type), ("context", context), ("accept", accept)); _s.ConfirmationResponse(type, context, accept); }
    public void Say(string text) { Ask("Say", ("text", text)); _s.Say(text); }
    public void Tell(string target, string message) { Ask("Tell", ("target", target), ("message", message)); _s.Tell(target, message); }
    public void Emote(string text) { Ask("Emote", ("text", text)); _s.Emote(text); }
    public void SoulEmote(string text) { Ask("SoulEmote", ("text", text)); _s.SoulEmote(text); }
    public void SetAutoRun(bool on) { Ask("SetAutoRun", ("on", on)); _s.SetAutoRun(on); }
    public bool SetDriveMotion(uint motion, bool on, bool run = true) { Ask("SetDriveMotion", ("motion", motion), ("on", on), ("run", run)); return _s.SetDriveMotion(motion, on, run); }
    public void StopCompletely() { Ask("StopCompletely"); _s.StopCompletely(); }
    public void FaceHeading(float headingDegrees) { Ask("FaceHeading", ("heading", headingDegrees)); _s.FaceHeading(headingDegrees); }
    public void Jump(float extent, float vx, float vy, float vz) { Ask("Jump", ("extent", extent), ("vx", vx), ("vy", vy), ("vz", vz)); _s.Jump(extent, vx, vy, vz); }

    // The UDP session has no client beside it: the host's own selection and chat window, and its routing.
    public void Select(uint obj) => Ask("Select", ("obj", obj));
    public void Print(string text, int chatType) => Ask("Print", ("text", text), ("chatType", chatType));
    public bool SendChatLine(string line) => false;
    public bool Forget(uint id) { Ask("Forget", ("obj", id)); return _s.World.ForgetObject(id); }
}
