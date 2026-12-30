// ============================================================================
//  rynth-sidecar - BridgeTable.cs
//  The plugin API table the sidecar's plugins get: RynthCore's own (HostApi.Build), with the
//  entries this host answers otherwise written over it before the first plugin loads. The
//  host's PluginHost builds its table at its first load unless it has one; the sidecar hands it
//  this one instead (Install), so nothing of RynthCore's is changed for it.
//
//  What is written over RynthCore's (HostSlots, below, and the windows' and keys' own):
//    - the client's screen: GetViewportSize, WorldToScreen and GetRadarRect from the frame
//      facts' window (the client draws the world, not RynthCore's camera);
//    - the cast slot: CastSpell queues a cast for the next drain, held while the client's body
//      still plays a motion, as RynthCore's engine holds it; GetCastBusyState is busy while the
//      body plays one too, and IsPlayerReady is false while it does;
//    - the account the client logged in with (GetAccountName);
//    - the client's chat for a line no plugin took and the host can't send itself (a channel,
//      a reply): InvokeChatParser hands it to the client's chat;
//    - a raise's ranks, which the client raises one at a time, and the trainer's own refusals
//      (Raise, TrainSkill);
//    - the sticky confirmation arm (v97's flag on ArmConfirmation, outcome 5);
//    - entries RynthCore's headless host leaves empty: the server's last health reading
//      (GetMonsterHealth), whole server messages (SetServerMessageInterest), the server list
//      (GetServerStateJson: none known), VTank (GetVTankState: none), the player's picks
//      (GetPlayerPick), a creature's assessed attributes (GetCreatureAttributes), the game's
//      pages (AcPanel), the camera (CameraAction), the world's light (SetAmbientLightFloor,
//      GetAmbientLight) and the character's titles (GetCharacterTitles).
//  Left empty, so that a plugin does what it did before them: RequestFellowshipUpdates and
//  SendTellById, which RynthCore's host fills but Dereth's contract has no call for (RynthAi then asks
//  for the Fellowship panel to be open, RynthLua tells by name), and Nav3DAddMesh and
//  HoldContainerOpen, as in RynthCore's host.
//  The windows (PluginWindows.Fill) answer the drawing entries: the theme, the fonts, the
//  drawers, the icons, the panel entries, the script windows and the drops; the shortcut bar
//  and keys (ShortcutsAndKeys.Fill) the toolbar's and bindings' five.
//
//  Every entry here runs on the plugins' thread (the sidecar's frame thread); each catches
//  what it throws, as an exception crossing into a plugin ends the process.
// ============================================================================

using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using RynthCore.Headless.Host;
using RynthCore.Headless.Session;
using RynthCore.PluginSdk;
using RynthCore.PluginSdk.Net;

namespace RynthSidecar;

/// <summary>The client's own pages, by the names its interface gives them (inventory, character, spellbook, effects,
/// map, social, quests, character_info, options, help).</summary>
public interface IRetailPanels
{
    /// <summary>1 open, 0 closed, -1 the interface has no such page (or can't tell yet).</summary>
    int IsOpen(string page);

    /// <summary>Opens (true), closes (false) or toggles (null) a page; false when it was refused (no such page, or no
    /// player's gesture behind it).</summary>
    bool Request(string page, bool? open);
}

/// <summary>The client's camera, worked as its keys work it.</summary>
public interface IClientCamera
{
    /// <summary>
    /// Presses (<paramref name="pressed"/>) or lets go of one of the camera's controls, by the engine's numbers: 0 the
    /// default view, 1 turn left, 2 turn right, 3 raise, 4 lower, 5 closer, 6 farther, 7 first person. False when it
    /// couldn't be asked.
    /// </summary>
    bool Work(int action, bool pressed);
}

/// <summary>The light the client draws the world with.</summary>
public interface IWorldLight
{
    /// <summary>Sets the floor under the world's ambient light, 0x00RRGGBB (0: none). False when the client draws no
    /// world light (the floor is still asked for).</summary>
    bool SetFloor(uint rgb);

    /// <summary>The ambient light without the floor and with it (0xAARRGGBB); false when the client draws no world
    /// light (then both are 0).</summary>
    bool TryGet(out uint client, out uint applied);
}

public sealed unsafe class BridgeTable
{
    private static readonly FieldInfo? TableField =
        typeof(PluginHost).GetField("_api", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>The table the plugins get, RynthCore's to begin with.</summary>
    public RynthCoreApiNative* Api { get; }

    /// <summary>RynthCore's own entries, as it built them, for the entries here that go on to it.</summary>
    public RynthCoreApiNative Upstream { get; }

    public BridgeTable()
    {
        Api = HostApi.Build();
        Upstream = *Api;
    }

    /// <summary>
    /// The host's table is this one, before its first plugin loads (the plugins copy it when they start). The host
    /// frees it when it is disposed. Throws when this RynthCore keeps its table elsewhere: the sidecar can't serve its
    /// plugins then.
    /// </summary>
    public void Install(PluginHost host)
    {
        if (TableField == null || TableField.FieldType != typeof(RynthCoreApiNative*))
            throw new InvalidOperationException("this RynthCore's PluginHost keeps no _api table: the bridge's table can't be given to it");
        if (host.Plugins.Count > 0) throw new InvalidOperationException("the bridge's table must be given before the first plugin loads");
        Api->ImGuiContext = host.ImGuiContext;
        TableField.SetValue(host, Pointer.Box(Api, typeof(RynthCoreApiNative*)));
    }

    /// <summary>
    /// A plugin host for <paramref name="ctx"/> over <paramref name="fed"/>, with this table given to it: the entries
    /// the sidecar answers (<paramref name="slots"/>, set up by <paramref name="configure"/>), the windows' when
    /// there are windows, and <paramref name="fill"/>'s.
    /// </summary>
    public static PluginHost Host(HostContext ctx, FedSession fed, out HostSlots slots, PluginWindows? windows = null,
        Action<BridgeTable>? fill = null, Action<HostSlots>? configure = null)
    {
        fed.Host = ctx;
        var plugins = new PluginHost(ctx);
        var table = new BridgeTable();
        slots = new HostSlots(fed, ctx, table) { Account = ctx.AccountName, Log = ctx.Log, Plugins = plugins };
        configure?.Invoke(slots);
        windows?.Fill(table, plugins);
        fill?.Invoke(table);
        table.Install(plugins);
        return plugins;
    }

    /// <summary>The table a host has (for the tests), null before its first load.</summary>
    public static RynthCoreApiNative* Of(PluginHost host) =>
        TableField?.GetValue(host) is { } boxed ? (RynthCoreApiNative*)Pointer.Unbox(boxed) : null;
}

/// <summary>
/// The table's entries the sidecar answers for one character's host (BridgeTable's list), with what they keep. The
/// entries are static, as the API is: each finds its character's slots by the host context being called, as
/// RynthCore's own entries find their context.
/// </summary>
public sealed unsafe class HostSlots
{
    /// <summary>The longest a queued cast waits for the body's motion before it is dropped (RynthCore's engine).</summary>
    public const long CastDeferMaxMs = 3_000;

    /// <summary>A cast that waited longer than this before it went is noted as late.</summary>
    public const long LateCastLogMs = 1_000;

    /// <summary>OR'ed into ArmConfirmation's minPercent: the sticky arm (v97).</summary>
    public const int ConfirmArmLeaveBelow = 0x100;

    /// <summary>GetLastConfirmation's outcome for a prompt the sticky arm answered.</summary>
    public const int ConfirmAcceptedSticky = 5;

    private static readonly ConditionalWeakTable<HostContext, HostSlots> ByContext = new();
    private static volatile HostSlots? _live;

    private readonly FedSession _fed;
    private readonly HostContext _ctx;
    private readonly RynthCoreApiNative _upstream;

    public HostSlots(FedSession fed, HostContext ctx, BridgeTable table)
    {
        _fed = fed;
        _ctx = ctx;
        _upstream = table.Upstream;
        ByContext.AddOrUpdate(ctx, this);
        _live = this;
        fed.RawMessage += OnRawMessage;
        fed.WorldPicked += obj => Pick(obj, 2);
        fed.PlayerSelected += obj => Pick(obj, 1);
        fed.StateChanged += s =>
        {
            if (s == SessionState.InWorld) return;
            _castPending = false;
            _sticky = false;
        };
        Fill(table.Api);
    }

    /// <summary>The account the plugins read; the config's until the client names the player's.</summary>
    public string Account { get; set; } = "";

    /// <summary>The client's own pages, for AcPanel.</summary>
    public IRetailPanels? Panels { get; set; }

    /// <summary>The client's camera, for CameraAction.</summary>
    public IClientCamera? Camera { get; set; }

    /// <summary>The client's world light, for SetAmbientLightFloor and GetAmbientLight.</summary>
    public IWorldLight? Light { get; set; }

    /// <summary>Called with one line for each thing worth a note in the log.</summary>
    public Action<string>? Log { get; set; }

    private void Fill(RynthCoreApiNative* api)
    {
        // RynthCore's drawing entries draw with its own panels' code (RynthCore.HostUi), which only rynth-host's
        // panels set up: none of them here unless the sidecar's windows answer them (PluginWindows.Fill).
        api->SetPanelOpenFn = api->PanelDragWithLastItemFn = api->SetPanelPopOutFn = api->PanelTextSizeFn = IntPtr.Zero;
        api->GetUiColorFn = api->GetUiFontFn = api->RenderSettingsDrawerFn = api->PanelScaleFn = IntPtr.Zero;
        api->UiSubmitFn = api->UiPollEventsFn = api->UiGetInfoFn = api->GetIconTextureFn = IntPtr.Zero;
        api->CreateTextureFn = api->ReleaseTextureFn = IntPtr.Zero;
        // Game actions Dereth's contract has no call for: filled, they would answer "sent" and nothing would be.
        api->RequestFellowshipUpdatesFn = api->SendTellByIdFn = IntPtr.Zero;
        api->GetAccountNameFn = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr>)&GetAccountName;
        api->GetViewportSizeFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint*, uint*, int>)&GetViewportSize;
        api->WorldToScreenFn = (IntPtr)(delegate* unmanaged[Cdecl]<float, float, float, float*, float*, int>)&WorldToScreen;
        api->GetRadarRectFn = (IntPtr)(delegate* unmanaged[Cdecl]<int*, int*, int*, int*, int>)&GetRadarRect;
        api->CastSpellFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint, int, int>)&CastSpell;
        api->GetCastBusyStateFn = (IntPtr)(delegate* unmanaged[Cdecl]<int>)&GetCastBusyState;
        api->IsPlayerReadyFn = (IntPtr)(delegate* unmanaged[Cdecl]<int>)&IsPlayerReady;
        api->InvokeChatParserFn = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int>)&InvokeChatParser;
        api->RaiseFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint, uint, uint, long, long*, int>)&RaiseSlot;
        api->TrainSkillFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint, int, int>)&TrainSkillSlot;
        api->ArmConfirmationFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint, int, int, int>)&ArmConfirmation;
        api->GetLastConfirmationFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint*, uint*, int*, int*, int*, int>)&GetLastConfirmation;
        api->GetMonsterHealthFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint, float*, uint*, int>)&GetMonsterHealth;
        api->SetServerMessageInterestFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint*, int, uint*, int, int>)&SetServerMessageInterest;
        api->GetServerStateJsonFn = (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int>)&GetServerStateJson;
        api->GetVTankStateFn = (IntPtr)(delegate* unmanaged[Cdecl]<int*, int>)&GetVTankState;
        api->GetPlayerPickFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint*, uint*, int>)&GetPlayerPick;
        api->GetCreatureAttributesFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint, uint*, uint*, int>)&GetCreatureAttributes;
        api->AcPanelFn = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int>)&AcPanel;
        api->CameraActionFn = (IntPtr)(delegate* unmanaged[Cdecl]<int, int, int>)&CameraAction;
        api->SetAmbientLightFloorFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint, int>)&SetAmbientLightFloor;
        api->GetAmbientLightFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint*, uint*, int>)&GetAmbientLight;
        api->GetCharacterTitlesFn = (IntPtr)(delegate* unmanaged[Cdecl]<uint*, int, uint*, int>)&GetCharacterTitles;
    }

    private static T Run<T>(Func<HostSlots, T> f, T fallback)
    {
        try
        {
            HostSlots? s = HostContext.Current is { } c && ByContext.TryGetValue(c, out HostSlots? mine) ? mine : _live;
            return s == null ? fallback : f(s);
        }
        catch (Exception e)
        {
            try { _live?.Log?.Invoke($"[host] a table entry threw {e.GetType().Name}: {e.Message}"); } catch { }
            return fallback;
        }
    }

    private bool InWorld => _fed.State == SessionState.InWorld && _ctx.World.Player.Id != 0;

    // ── the account ─────────────────────────────────────────────────────────

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetAccountName() => Run(s => HostContext.Ansi(1, s.Account.Length > 0 ? s.Account : s._ctx.AccountName), IntPtr.Zero);

    // ── the client's screen ─────────────────────────────────────────────────

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetViewportSize(uint* width, uint* height) => Run(s =>
    {
        if (s._fed.Screen is not { } v || width == null || height == null) return 0;
        (int w, int h) = v.Camera is { } cam ? (cam.Width, cam.Height) : (v.Width, v.Height);
        if (w <= 0 || h <= 0) return 0;
        *width = (uint)w;
        *height = (uint)h;
        return 1;
    }, 0);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int WorldToScreen(float x, float y, float z, float* sx, float* sy) => Run(s =>
    {
        if (sx == null || sy == null) return 0;
        *sx = *sy = 0f;
        if (s._fed.Screen?.Camera is not { } cam || !cam.Project(x, y, z, out float px, out float py)) return 0;
        *sx = px;
        *sy = py;
        return 1;
    }, 0);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetRadarRect(int* x0, int* y0, int* x1, int* y1) => Run(s =>
    {
        if (s._fed.Screen?.Radar is not { } r || x0 == null || y0 == null || x1 == null || y1 == null) return 0;
        *x0 = r.X;
        *y0 = r.Y;
        *x1 = r.X + r.Width;
        *y1 = r.Y + r.Height;
        return 1;
    }, 0);

    // ── the cast slot ───────────────────────────────────────────────────────
    // RynthCore's own engine behavior, not the client's: the client sends a cast the moment it is asked; RynthCore's
    // engine queues a plugin's cast into one slot, and its game-tick drain holds it while the player's motion queue is
    // not empty. So here: a cast is queued into one slot (a second while one waits is refused, so the plugin asks
    // again), drained at the start of each frame's tick and again right after the plugins' tick (a cast a plugin asks
    // for with nothing to wait for goes in the tick it was decided), held while the client's body still plays a motion
    // and dropped, noted, once it has waited CastDeferMaxMs. Leaving the world empties it.

    private bool _castPending;
    private uint _castTarget;
    private int _castSpell;
    private long _castQueuedAt;

    /// <summary>Casts dropped after waiting CastDeferMaxMs for the body's motion.</summary>
    public long CastDeferDropCount { get; private set; }

    /// <summary>Whether a cast waits in the slot.</summary>
    public bool CastPending => _castPending;

    /// <summary>
    /// Queues a cast for the slot's next drain: false, with nothing changed, out of the world or while another cast
    /// waits, so the caller asks again.
    /// </summary>
    public bool QueueCast(uint target, int spellId)
    {
        if (!InWorld || spellId <= 0 || _castPending) return false;
        (_castTarget, _castSpell, _castQueuedAt, _castPending) = (target, spellId, _fed.NowMs, true);
        return true;
    }

    /// <summary>At the start of a tick and after the plugins' tick: the queued cast goes, unless the body still moves.</summary>
    public void DrainCast()
    {
        if (!_castPending) return;
        long age = _fed.NowMs - _castQueuedAt;
        if (_fed.Animating == true)
        {
            if (age <= CastDeferMaxMs) return;
            _castPending = false;
            CastDeferDropCount++;
            Log?.Invoke($"[act] dropped CastSpell({_castSpell}) behind a gesture {age} ms");
            return;
        }
        _castPending = false;
        if (age > LateCastLogMs) Log?.Invoke($"[act] ran late CastSpell({_castSpell}) {age} ms");
        using (_ctx.Enter()) _ctx.ActCast(_castTarget, _castSpell);
    }

    /// <summary>1 while a cast waits for its UseDone or the client's body still plays a motion it was given.</summary>
    public int CastBusy => _ctx.CastBusyState == 1 || _fed.Animating == true ? 1 : 0;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int CastSpell(uint target, int spellId) => Run(s => s.QueueCast(target, spellId) ? 1 : 0, 0);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetCastBusyState() => Run(s => s.CastBusy, 0);

    /// <summary>The player can act: RynthCore's own answer, and not while the client's body still plays a motion.</summary>
    public bool PlayerReady => _ctx.PlayerReady && _fed.Animating != true;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int IsPlayerReady() => Run(s => s.PlayerReady ? 1 : 0, 0);

    // ── chat lines, raises and confirmations: RynthCore's own, with the client's part ──

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int InvokeChatParser(IntPtr text) => Run(s =>
    {
        string? line = text != IntPtr.Zero ? Marshal.PtrToStringUni(text) : null;
        return s.Invoke(line) ? 1 : 0;
    }, 0);

    /// <summary>
    /// A line as the chat bar takes it: RynthCore's host first (the plugins, its commands, what it sends as a game
    /// action); a line it can't send (a channel, a reply) goes to the client's chat, which can.
    /// </summary>
    public bool Invoke(string? text)
    {
        if (_ctx.ActInvokeChatParser(text)) return true;
        string line = (text ?? "").Trim();
        if (line.Length == 0 || !InWorld) return false;
        if (RynthCore.Headless.Host.Actions.ChatLineRouter.Route(line).Kind != RynthCore.Headless.Host.Actions.ChatRouteKind.Unsupported) return false;
        if (line.StartsWith("/rc", StringComparison.OrdinalIgnoreCase) && (line.Length == 3 || line[3] == ' ')) return false;
        _fed.SendChatLine(line);
        return true;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int RaiseSlot(uint kind, uint stype, uint ranks, long expectedXp, long* xpSent) =>
        Run(s => s.RaiseInto(kind, stype, ranks, expectedXp, xpSent), (int)RaiseResult.SendFailed);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int TrainSkillSlot(uint stype, int expectedCredits) => Run(s => s.TrainSkill(stype, expectedCredits), (int)RaiseResult.SendFailed);

    /// <summary>
    /// The trainer the raises and trains go through (the contract's, a rank at a time): while one of its raises is
    /// under way the host is Busy, and with no player's gesture behind it a raise can't be sent, as the client's own
    /// raise needs the player. Null: RynthCore's own answers alone.
    /// </summary>
    public Trainer? Trainer { get; set; }

    /// <summary>The trainer's answer before RynthCore's host is asked: Busy, SendFailed, or null to go on.</summary>
    private int? TrainerRefuses() =>
        Trainer == null ? null : Trainer.InFlight ? (int)RaiseResult.Busy : !Trainer.Ready ? (int)RaiseResult.SendFailed : null;

    /// <summary>RynthCore's Raise, as a plugin's (and the faces' raise buttons): a RaiseResult.</summary>
    public int Raise(uint kind, uint stype, uint ranks, long expectedXp) => RaiseInto(kind, stype, ranks, expectedXp, null);

    private int RaiseInto(uint kind, uint stype, uint ranks, long expectedXp, long* xpSent)
    {
        if (TrainerRefuses() is int no) return no;
        Requests.PendingRanks = ranks;
        try
        {
            long sent = 0;
            using (_ctx.Enter())
                return ((delegate* unmanaged[Cdecl]<uint, uint, uint, long, long*, int>)_upstream.RaiseFn)(kind, stype, ranks, expectedXp,
                    xpSent != null ? xpSent : &sent);
        }
        finally { Requests.PendingRanks = 0; }
    }

    /// <summary>RynthCore's TrainSkill, as a plugin's: a RaiseResult.</summary>
    public int TrainSkill(uint stype, int expectedCredits)
    {
        if (TrainerRefuses() is int no) return no;
        using (_ctx.Enter()) return ((delegate* unmanaged[Cdecl]<uint, int, int>)_upstream.TrainSkillFn)(stype, expectedCredits);
    }

    // The sticky arm (v97), which RynthCore's headless host doesn't have: its own slot beside the one-shot arm, which
    // goes first. It answers Yes to a prompt of its type at its minimum, leaves one below it (or without a percent) to
    // the client, and stays armed until it times out or is disarmed.
    private bool _sticky;
    private uint _stickyType;
    private int _stickyMin;
    private long _stickyUntil;
    private int _stickySeq;

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int ArmConfirmation(uint type, int minPercent, int timeoutMs) => Run(s =>
    {
        if (minPercent < 0 || (minPercent & ConfirmArmLeaveBelow) == 0)
            return ((delegate* unmanaged[Cdecl]<uint, int, int, int>)s._upstream.ArmConfirmationFn)(type, minPercent, timeoutMs);
        return s.ArmSticky(type, minPercent & ~ConfirmArmLeaveBelow, timeoutMs);
    }, 0);

    /// <summary>The sticky arm: 1 armed or disarmed, -3 bad arguments.</summary>
    public int ArmSticky(uint type, int min, int timeoutMs)
    {
        if (timeoutMs <= 0) { _sticky = false; return 1; }
        if (type == 0 || min < 1 || min > 100 || timeoutMs > HostContext.ConfirmationMaxTimeoutMs) return -3;
        (_sticky, _stickyType, _stickyMin, _stickyUntil) = (true, type, min, _fed.NowMs + timeoutMs);
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetLastConfirmation(uint* type, uint* contextId, int* percent, int* outcome, int* ageMs) => Run(s =>
    {
        int seq = s._ctx.LastConfirmation(out uint t, out uint c, out int pct, out int oc, out int age);
        if (seq != 0 && seq == s._stickySeq) oc = ConfirmAcceptedSticky;
        if (type != null) *type = t;
        if (contextId != null) *contextId = c;
        if (percent != null) *percent = pct;
        if (outcome != null) *outcome = oc;
        if (ageMs != null) *ageMs = age;
        return seq;
    }, 0);

    /// <summary>After the host read a prompt: the sticky arm answers one the one-shot left.</summary>
    private void StickyPrompt()
    {
        int seq = _ctx.LastConfirmation(out uint type, out uint context, out int percent, out int outcome, out _);
        if (!_sticky || outcome != HostContext.ConfirmShown || type != _stickyType) return;
        if (_fed.NowMs > _stickyUntil) { _sticky = false; return; }
        if (percent < _stickyMin || !InWorld) return;
        _fed.ConfirmationResponse(type, context, true);
        _stickySeq = seq;
        Log?.Invoke($"[host] confirmation type {type} ctx 0x{context:X8} percent {percent}: answered yes (sticky)");
    }

    // ── what the server said that RynthCore's host doesn't keep ────────────

    private const uint GameEventOpcode = 0xF7B0, UpdateHealthEvent = 0x01C0, IdentifyEvent = 0x00C9,
        ConfirmationRequestEvent = 0x0274, CharacterTitleEvent = 0x0029, UpdateTitleEvent = 0x002B;

    private readonly Dictionary<uint, (float Ratio, long AtMs)> _health = new();
    private readonly Dictionary<uint, (uint[] Values, uint EnchantBits)> _attributes = new();
    private readonly List<uint> _titles = new();
    private uint _displayTitle;
    private bool _titlesKnown;

    private void OnRawMessage(uint opcode, ReadOnlyMemory<byte> message)
    {
        try
        {
            ServerMessagesFor(opcode, message);
            if (opcode != GameEventOpcode || message.Length < 16) return;
            ReadOnlySpan<byte> m = message.Span;
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(m.Slice(12));
            ReadOnlySpan<byte> body = m.Slice(16);
            switch (type)
            {
                case UpdateHealthEvent when body.Length >= 8:
                    _health[BinaryPrimitives.ReadUInt32LittleEndian(body)] =
                        (Math.Clamp(BinaryPrimitives.ReadSingleLittleEndian(body.Slice(4)), 0f, 1f), _fed.NowMs);
                    break;
                case IdentifyEvent:
                    if (CreatureProfile.TryRead(m.Slice(12), out uint id, out uint[]? values, out uint bits) && values != null)
                        _attributes[id] = (values, bits);
                    break;
                case ConfirmationRequestEvent:
                    StickyPrompt();
                    break;
                case CharacterTitleEvent:
                {
                    var r = new NetReader(body);
                    if (r.U32(out _) && r.U32(out uint display) && r.U32(out uint n) && n <= (uint)body.Length / 4)
                    {
                        var book = new List<uint>((int)n);
                        for (uint i = 0; i < n && r.U32(out uint t); i++) book.Add(t);
                        _titles.Clear();
                        _titles.AddRange(book);
                        _displayTitle = display;
                        _titlesKnown = true;
                    }
                    break;
                }
                case UpdateTitleEvent:
                {
                    var r = new NetReader(body);
                    if (r.U32(out uint added) && r.U32(out uint setDisplay))
                    {
                        if (!_titles.Contains(added)) _titles.Add(added);
                        if (setDisplay != 0) _displayTitle = added;
                    }
                    break;
                }
            }
        }
        catch (Exception e)
        {
            Log?.Invoke($"[host] reading a server message for the table: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>The server's last health reading of an object (UpdateHealth, 0..1) and its age in ms.</summary>
    public bool TryGetHealthReading(uint id, out float ratio, out uint ageMs)
    {
        if (_health.TryGetValue(id, out var r))
        {
            ratio = r.Ratio;
            ageMs = (uint)Math.Clamp(_fed.NowMs - r.AtMs, 0, uint.MaxValue - 1);
            return true;
        }
        ratio = -1f;
        ageMs = uint.MaxValue;
        return false;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetMonsterHealth(uint id, float* ratio, uint* ageMs)
    {
        float r = -1f;
        uint age = uint.MaxValue;
        int ok = Run(s => s.TryGetHealthReading(id, out r, out age) ? 1 : 0, 0);
        if (ok == 0) { r = -1f; age = uint.MaxValue; }
        if (ratio != null) *ratio = r;
        if (ageMs != null) *ageMs = age;
        return ok;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetCreatureAttributes(uint id, uint* values, uint* enchantBits) => Run(s =>
    {
        if (!s._attributes.TryGetValue(id, out var a)) return 0;
        if (values != null) for (int i = 0; i < 6; i++) values[i] = a.Values[i];
        if (enchantBits != null) *enchantBits = a.EnchantBits;
        return 1;
    }, 0);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetCharacterTitles(uint* ids, int maxCount, uint* currentTitle) => Run(s =>
    {
        if (!s._titlesKnown) return -1;
        if (currentTitle != null) *currentTitle = s._displayTitle;
        if (ids != null)
            for (int i = 0; i < Math.Min(s._titles.Count, maxCount); i++) ids[i] = s._titles[i];
        return s._titles.Count;
    }, -1);

    // ── whole server messages, for the plugins that ask ────────────────────
    // As the engine keeps them (v78): opcodes and game event types are 16-bit; opcode 0xFFFFFFFF is every message,
    // opcode 0xF7B0 every game event (otherwise only the listed event types). Each goes to the plugin's
    // RynthPluginOnServerMessage with its body after the opcode, at the next delivery (before the plugins' tick).

    private sealed class Wants
    {
        public readonly HashSet<uint> Opcodes = new(), Events = new();
        public bool All, AllEvents;
        public bool Want(uint opcode, uint eventType) =>
            All || (opcode == GameEventOpcode ? AllEvents || Events.Contains(eventType) : Opcodes.Contains(opcode));
    }

    private readonly Dictionary<string, Wants> _wants = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(uint Opcode, uint EventType, byte[] Body)> _serverMessages = new();

    /// <summary>The plugin host whose plugins are called (set by the rig).</summary>
    public PluginHost? Plugins { get; set; }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int SetServerMessageInterest(uint* opcodes, int opcodeCount, uint* gameEvents, int eventCount)
    {
        if (opcodeCount < 0 || eventCount < 0 || opcodeCount > 4096 || eventCount > 4096) return -3;
        if ((opcodeCount > 0 && opcodes == null) || (eventCount > 0 && gameEvents == null)) return -3;
        var ops = new ReadOnlySpan<uint>(opcodes, opcodeCount).ToArray();
        var evs = new ReadOnlySpan<uint>(gameEvents, eventCount).ToArray();
        return Run(s => s.Interest(PluginCalls.Calling, ops, evs), -1);
    }

    /// <summary>
    /// 1 streaming, 0 no RynthPluginOnServerMessage export, -1 no plugin is being called, -3 bad arguments. A plugin
    /// that asks from its Init isn't listed by the host yet: its set is kept by its name, and goes to it once it is.
    /// </summary>
    public int Interest(string? plugin, uint[] opcodes, uint[] events)
    {
        if (plugin == null) return -1;
        if (opcodes.Length == 0 && events.Length == 0)
        {
            _wants.Remove(plugin);
            return 1;
        }
        PluginHost.Plugin? p = Plugins?.Plugins.FirstOrDefault(x => x.Name.Equals(plugin, StringComparison.OrdinalIgnoreCase));
        if (p != null && p.Export("RynthPluginOnServerMessage") == IntPtr.Zero) return 0;
        var w = new Wants();
        foreach (uint op in opcodes)
        {
            if (op == 0xFFFFFFFF) { w.All = true; continue; }
            if (op > 0xFFFF) return -3;
            if (op == GameEventOpcode) w.AllEvents = true;
            w.Opcodes.Add(op);
        }
        foreach (uint ev in events)
        {
            if (ev > 0xFFFF) return -3;
            w.Events.Add(ev);
        }
        _wants[plugin] = w;
        Log?.Invoke($"[host] {plugin} wants server messages: {opcodes.Length} opcode(s), {events.Length} game event(s)");
        return 1;
    }

    private void ServerMessagesFor(uint opcode, ReadOnlyMemory<byte> message)
    {
        if (_wants.Count == 0 || message.Length < 4) return;
        ReadOnlySpan<byte> body = message.Span[4..];
        uint eventType = opcode == GameEventOpcode && body.Length >= 12 ? BinaryPrimitives.ReadUInt32LittleEndian(body[8..]) : 0;
        if (_wants.Values.Any(w => w.Want(opcode, eventType))) _serverMessages.Enqueue((opcode, eventType, body.ToArray()));
    }

    /// <summary>Before the plugins' tick: the server messages each plugin asked for, in order.</summary>
    public void DeliverServerMessages()
    {
        if (Plugins == null) { _serverMessages.Clear(); return; }
        while (_serverMessages.TryDequeue(out var m))
            foreach (PluginHost.Plugin p in Plugins.LivePlugins())
            {
                if (!_wants.TryGetValue(p.Name, out Wants? w) || !w.Want(m.Opcode, m.EventType)) continue;
                IntPtr fn = p.Export("RynthPluginOnServerMessage");
                if (fn == IntPtr.Zero) continue;
                PluginCalls.Call(Plugins, p, () =>
                {
                    fixed (byte* data = m.Body)
                        ((delegate* unmanaged[Cdecl]<uint, byte*, int, void>)fn)(m.Opcode, data, m.Body.Length);
                });
            }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetServerStateJson(byte* buffer, int capacity)
    {
        byte[]? json = Run(s => ServerStateJson(s._fed.WorldName), null);
        if (json == null) return -1;
        if (buffer != null && json.Length < capacity)
        {
            json.CopyTo(new Span<byte>(buffer, capacity));
            buffer[json.Length] = 0;
        }
        return json.Length;
    }

    /// <summary>The engine's server list (schema 1) for a host that knows no servers: none active.</summary>
    public static byte[] ServerStateJson(string? world)
    {
        using var stream = new MemoryStream(256);
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("schema", 1);
            w.WriteNumber("revision", 1);
            w.WriteString("host", "");
            w.WriteString("world", world ?? "");
            w.WriteString("pick", "auto");
            w.WriteString("active", "");
            w.WriteString("activeName", "");
            w.WriteString("activePlugin", "");
            w.WriteStartArray("servers");
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>No watch, no macro: 0, and the sequence never moves.</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetVTankState(int* sequence)
    {
        if (sequence != null) *sequence = 0;
        return 0;
    }

    // ── the player's picks ──────────────────────────────────────────────────
    // Kind 1, a selection of the player's own (the client's selection moved, not to what a plugin asked for); kind 2, a
    // pick in the world for the plugins (the client's key for it), which leaves the selection.

    private int _pickSeq;
    private uint _pickObject, _pickKind;

    /// <summary>The player picked <paramref name="obj"/> (kind 1 a selection of their own, 2 a pick in the world).</summary>
    public void Pick(uint obj, uint kind)
    {
        if (obj == 0) return;
        _pickSeq++;
        _pickObject = obj;
        _pickKind = kind;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetPlayerPick(uint* objectId, uint* kind) => Run(s =>
    {
        if (objectId != null) *objectId = s._pickObject;
        if (kind != null) *kind = s._pickKind;
        return s._pickSeq;
    }, 0);

    // ── the client's pages, camera and light ───────────────────────────────

    /// <summary>The client's page for each of AC's panel ids (RynthAcPanel); the others have none here.</summary>
    public static string? PageOfAcPanel(int id) => id switch
    {
        3 => "character_info",
        4 or 5 => "effects",
        7 => "inventory",
        10 => "options",
        11 => "character",
        12 => "social",
        13 => "spellbook",
        14 => "help",
        16 => "map",
        25 => "quests",
        _ => null,
    };

    /// <summary>op 0 asks (1 open, 0 closed, -1 none), 1 toggles, 2 opens, 3 closes (1 queued, -1 refused).</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int AcPanel(int id, int op) => Run(s =>
    {
        if (op is < 0 or > 3 || PageOfAcPanel(id) is not string page || s.Panels is not { } panels) return -1;
        if (op == 0) return panels.IsOpen(page);
        return panels.Request(page, op switch { 2 => true, 3 => false, _ => null }) ? 1 : -1;
    }, -1);

    /// <summary>v99: 1 queued, 0 not available, -1 a bad action.</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int CameraAction(int action, int pressed)
    {
        if (action is < 0 or > 7) return -1;
        return Run(s => s.Camera is { } camera && camera.Work(action, pressed != 0) ? 1 : 0, 0);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int SetAmbientLightFloor(uint rgb) => Run(s => s.Light is { } light && light.SetFloor(rgb & 0x00FFFFFFu) ? 1 : 0, 0);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int GetAmbientLight(uint* client, uint* applied)
    {
        uint c0 = 0, a0 = 0;
        int live = Run(s => s.Light is { } light && light.TryGet(out c0, out a0) ? 1 : 0, 0);
        if (live == 0) c0 = a0 = 0;
        if (client != null) *client = c0;
        if (applied != null) *applied = a0;
        return live;
    }

    /// <summary>As the engine does when its plugins unload: a plugin that is gone never leaves the world lit.</summary>
    public void Unloaded()
    {
        try { Light?.SetFloor(0); }
        catch { }
        if (_live == this) _live = null;
    }
}

/// <summary>
/// A creature's six attributes and its enchantment bits from an identify reply's creature profile (game event 0xC9,
/// from the event type on), as RynthCore's IdentifyDetailsReader reads the sections before it.
/// </summary>
public static class CreatureProfile
{
    private const uint IdInt = 0x0001, IdBool = 0x0002, IdFloat = 0x0004, IdString = 0x0008, IdSpellBook = 0x0010,
        IdArmor = 0x0080, IdCreature = 0x0100, IdDid = 0x1000, IdInt64 = 0x2000;

    /// <summary>False unless a successful assess with a creature profile that shows the attributes.</summary>
    public static bool TryRead(ReadOnlySpan<byte> msg, out uint id, out uint[]? values, out uint enchantBits)
    {
        id = 0;
        values = null;
        enchantBits = 0;
        var r = new NetReader(msg);
        if (!r.U32(out uint type) || type != 0xC9) return false;
        if (!r.U32(out id) || !r.U32(out uint f) || !r.U32(out uint success) || id == 0 || success == 0) return false;
        if ((f & IdInt) != 0 && !SkipTable(ref r, 8)) return false;
        if ((f & IdInt64) != 0 && !SkipTable(ref r, 12)) return false;
        if ((f & IdBool) != 0 && !SkipTable(ref r, 8)) return false;
        if ((f & IdFloat) != 0 && !SkipTable(ref r, 12)) return false;
        if ((f & IdString) != 0)
        {
            if (!r.TableCount(out int n, 6)) return false;
            for (int i = 0; i < n; i++)
                if (!r.U32(out _) || !r.String16L(out _)) return false;
        }
        if ((f & IdDid) != 0 && !SkipTable(ref r, 8)) return false;
        if ((f & IdSpellBook) != 0 && (!r.ListCount(out int spells, 4) || !r.Skip(spells * 4))) return false;
        if ((f & IdArmor) != 0 && !r.Skip(32)) return false;
        if ((f & IdCreature) == 0) return false;
        if (!r.U32(out uint cp) || !r.U32(out _) || !r.U32(out _) || (cp & 0x8) == 0) return false;
        var a = new uint[6];
        for (int i = 0; i < 6; i++)
            if (!r.U32(out a[i])) return false;
        if (!r.Skip(16)) return false;
        if ((cp & 0x1) != 0 && r.U16(out ushort highlights) && r.U16(out ushort colors))
            enchantBits = highlights | (uint)colors << 16;
        values = a;
        return true;
    }

    private static bool SkipTable(ref NetReader r, int entrySize) => r.TableCount(out int n, entrySize) && r.Skip(n * entrySize);
}
