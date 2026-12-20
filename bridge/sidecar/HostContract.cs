// The faces' side of the plugin contract, over the sidecar's mirror link: the open vendor (the vendor desk's last
// vendor.info, read as the SDK's typed result), buying from it (vendor.buy), the game's own pages (retail_ui.pages,
// asked every second of the clock with one ask out at a time, and at once after an open or a close; retail_ui.open
// and close), and what the player carries on the pointer (the frame fact drag).
// It is also the plugins' AcPanel (the sidecar's IRetailPanels, HostSlots): a page opened or closed only while a player's
// gesture on the sidecar's windows or a command they typed is live (30 s, as the host's activation lasts), else
// refused at once, as the host would refuse it. And it is the plugins' world light (the sidecar's IWorldLight:
// SetAmbientLightFloor and GetAmbientLight): the floor is the host's world.light_floor, sent when it changes (and again
// when world.light says the host has none while ours is set), and the light is its world.light, asked every half second of the
// clock with one ask out at a time; a host without world.light (one that draws no world) answers each as not live.
// Everything runs on the link's frame thread.

using RemotePlugin.Sdk;
using RemotePlugin.Sdk.Results;
using RynthCore.Faces;
using RynthCore.Headless.Session;

namespace RynthSidecar;

public sealed class HostContract : IHostContract, IRetailPanels, IClientCamera, IWorldLight
{
    /// <summary>The contract's camera controls, by the engine's numbers (CameraAction's 0-7).</summary>
    public static readonly string[] CameraControls =
        { "default", "turn_left", "turn_right", "raise", "lower", "closer", "farther", "first_person" };

    /// <summary>A camera control asked of the host (ui.camera), as the plugins' CameraAction asks it.</summary>
    public bool Work(int action, bool pressed)
    {
        if (action < 0 || action >= CameraControls.Length) return false;
        _call("ui.camera", PluginValue.Map(("control", PluginValue.From(CameraControls[action])), ("pressed", PluginValue.From(pressed))), _ => { });
        return true;
    }

    /// <summary>How long a player's gesture lets the plugins open and close pages, as the host's activation lasts.</summary>
    public const long ActivationMs = 30_000;

    /// <summary>How often the game's pages are asked for again, by the clock: at most once in this long.</summary>
    public const long PagesEveryMs = 1_000;

    /// <summary>How often the world's light is asked for again, by the clock: at most once in this long.</summary>
    public const long LightEveryMs = 500;

    /// <summary>How long an ask for the world's light or the pages may go unanswered before it is asked again.</summary>
    public const long AnswerMaxMs = 5_000;

    private static readonly string[] Events = { "ui.dropped" };

    private readonly Action<string, PluginValue, Action<CallResult>> _call;
    private readonly Action<string, PluginValue, Action<bool, string>> _act;
    private readonly Func<PluginValue> _facts;
    private readonly VendorDesk _vendors;
    private Dictionary<string, bool> _pages = new();
    private bool _started;
    private PluginValue? _readFrom;
    private VendorFacts? _vendor;
    private bool _lightLive;
    private uint _lightClient, _lightApplied;
    // The last ask for the world's light, and for the pages: when, which one, and whether it is still out.
    private long _lightAskedMs = long.MinValue / 2, _pagesAskedMs = long.MinValue / 2;
    private int _lightAsk, _pagesAsk;
    private bool _lightAsking, _pagesAsking;
    // The floor the host has from us (0 none); FloorUnknown after a world.light_floor failed.
    private const uint FloorUnknown = uint.MaxValue;
    private uint _floorSent;

    private readonly Func<long> _nowMs;
    private long _gestureAtMs = long.MinValue / 2;

    public HostContract(MirrorLink link, VendorDesk vendors, Func<long>? nowMs = null)
        : this(link.CallThen, (a, args, done) => link.ActThen(a, args, done), () => link.Facts, vendors, nowMs)
    {
    }

    /// <param name="call">A call of the contract, its answer handed back on the frame thread.</param>
    /// <param name="act">An action through act.request, told whether it completed.</param>
    /// <param name="facts">The last frame's facts.</param>
    public HostContract(Action<string, PluginValue, Action<CallResult>> call, Action<string, PluginValue, Action<bool, string>> act,
        Func<PluginValue> facts, VendorDesk vendors, Func<long>? nowMs = null)
    {
        _call = call;
        _act = act;
        _facts = facts;
        _vendors = vendors;
        _nowMs = nowMs ?? (() => Environment.TickCount64);
    }

    /// <summary>A player's gesture: a press, a key, typed text or a paste on the sidecar's windows, or a typed command.</summary>
    public void NoteGesture() => _gestureAtMs = _nowMs();

    /// <summary>Whether a ui.immediate.input event is a gesture (not a move, a wheel or a focus change).</summary>
    public static bool IsGesture(PluginValue input) => input.GetString("kind") switch
    {
        "down" or "text" or "paste" => true,
        "key" => input["down"].Kind == ValueKind.Bool && input["down"].AsBool(),
        _ => false,
    };

    /// <summary>A player's gesture is live.</summary>
    public bool Activated => _nowMs() - _gestureAtMs <= ActivationMs;

    int IRetailPanels.IsOpen(string page) => _pages.TryGetValue(page, out bool open) ? (open ? 1 : 0) : -1;

    bool IRetailPanels.Request(string page, bool? open)
    {
        if (!_pages.TryGetValue(page, out bool now) || !Activated) return false;
        return SetPage(page, open ?? !now);
    }

    /// <summary>The open vendor, as the desk last read it (the same answer read once).</summary>
    public VendorFacts? Vendor
    {
        get
        {
            PluginValue? answer = _vendors.Answer;
            if (!ReferenceEquals(answer, _readFrom))
            {
                _readFrom = answer;
                _vendor = answer is { } a ? ReadVendor(a) : null;
            }
            return _vendor;
        }
    }

    public IReadOnlyDictionary<string, bool> Pages => _pages;

    public uint Dragging => Drag(_facts());

    /// <summary>Once connected: the drops on the faces, and the pages.</summary>
    private void Start()
    {
        _started = true;
        foreach (string e in Events) _call("events.subscribe", PluginValue.Map(("event", PluginValue.From(e))), _ => { });
        AskPages();
        AskLight();
    }

    /// <summary>Each frame of the link, after its events: the pages and the world's light now and then.</summary>
    public void OnFrame()
    {
        if (!_started)
        {
            Start();
            return;
        }
        // By the clock, not by frames (a host's frame rate is its own): once the last ask has been answered and
        // its period has passed since it was asked, or once that ask has gone AnswerMaxMs unanswered.
        long now = _nowMs();
        if (Due(now - _pagesAskedMs, _pagesAsking, PagesEveryMs)) AskPages();
        if (Due(now - _lightAskedMs, _lightAsking, LightEveryMs)) AskLight();
    }

    private static bool Due(long since, bool asking, long every) => since >= (asking ? AnswerMaxMs : every);

    /// <summary>
    /// The plugins' SetAmbientLightFloor: the floor under the host's world light (world.light_floor), 0x00RRGGBB, 0 none.
    /// One floor for every plugin, the last one set, as the engine's. True while the host draws the world's light (its
    /// last world.light answered). The floor is sent only when it isn't the one the host already has from us (so a
    /// floor of none when none was set is not); after a world.light_floor failed, it is sent again once the host's
    /// world.light answers. A world.light answer with no floor while ours is set (the host dropped it) sends ours
    /// again, once for that answer; a different floor there is another plugin's, and is left alone.
    /// </summary>
    public bool SetFloor(uint rgb)
    {
        rgb &= 0x00FFFFFFu;
        if (rgb != _floorSent && (_floorSent != FloorUnknown || _lightLive)) SendFloor(rgb);
        return _lightLive;
    }

    private void SendFloor(uint rgb)
    {
        _floorSent = rgb;
        _call("world.light_floor", PluginValue.Map(("floor", PluginValue.From((long)rgb))), res =>
        {
            if (res.IsOk) return;
            _lightLive = false;
            _floorSent = FloorUnknown;
        });
    }

    /// <summary>
    /// The plugins' GetAmbientLight: the host's world light as last read (world.light), without the floor and with it,
    /// 0xAARRGGBB as the engine gives them (0 while no world is drawn). False while the host doesn't draw the world's
    /// light (then both 0).
    /// </summary>
    public bool TryGet(out uint client, out uint applied)
    {
        (client, applied) = _lightLive ? (_lightClient, _lightApplied) : (0u, 0u);
        return _lightLive;
    }

    /// <summary>Asks for the world's light; only the latest ask's answer is taken (one given up on is not).</summary>
    private void AskLight()
    {
        int ask = ++_lightAsk;
        _lightAsking = true;
        _lightAskedMs = _nowMs();
        _call("world.light", PluginValue.EmptyMap, res =>
        {
            if (ask != _lightAsk) return;
            _lightAsking = false;
            _lightLive = res.IsOk;
            (_lightClient, _lightApplied) = res.IsOk ? ReadLight(res.Value) : (0u, 0u);
            // The host has no floor while ours is set: it dropped ours (a reconnect, its own reset), so ours goes
            // again, once for this answer. A floor of the host's that isn't ours is another plugin's, the last one
            // set, and is left alone; none is ever sent in answer.
            if (res.IsOk && _floorSent != FloorUnknown && _floorSent != 0 && res.Value.Kind == ValueKind.Map
                && res.Value["floor"].Kind == ValueKind.Integer && (res.Value["floor"].AsUInt32() & 0x00FFFFFFu) == 0)
                SendFloor(_floorSent);
        });
    }

    /// <summary>world.light's answer as the engine's two colors, AC's own and the one drawn (0xAARRGGBB, alpha 0xFF);
    /// (0, 0) while no world is drawn (null) or for an answer not of its shape.</summary>
    public static (uint Client, uint Applied) ReadLight(PluginValue v) =>
        v.Kind == ValueKind.Map && v["without_floor"].Kind == ValueKind.Integer && v["ambient"].Kind == ValueKind.Integer
            ? (0xFF000000u | (v["without_floor"].AsUInt32() & 0x00FFFFFFu), 0xFF000000u | (v["ambient"].AsUInt32() & 0x00FFFFFFu))
            : (0u, 0u);

    /// <summary>Asks for the game's pages; only the latest ask's answer is taken (one given up on, or overtaken by the
    /// ask after an open or a close, is not).</summary>
    private void AskPages()
    {
        int ask = ++_pagesAsk;
        _pagesAsking = true;
        _pagesAskedMs = _nowMs();
        _call("retail_ui.pages", PluginValue.EmptyMap, res =>
        {
            if (ask != _pagesAsk) return;
            _pagesAsking = false;
            if (res.IsOk) _pages = ReadPages(res.Value);
        });
    }

    public bool Buy(uint vendor, IReadOnlyList<(uint Id, int Count)> rows, Action<bool, string> done)
    {
        if (Vendor?.Id != vendor || rows.Count == 0) return false;
        var items = rows.Select(r => PluginValue.Map(("id", PluginValue.From((long)r.Id)), ("count", PluginValue.From((long)r.Count))));
        _act("vendor.buy", PluginValue.Map(("items", PluginValue.List(items))), done);
        return true;
    }

    public bool SetPage(string page, bool open)
    {
        if (!_pages.ContainsKey(page)) return false;
        _call(open ? "retail_ui.open" : "retail_ui.close", PluginValue.Map(("page", PluginValue.From(page))), _ => AskPages());
        return true;
    }

    /// <summary>The frame fact drag: the object the player carries, 0 for none.</summary>
    public static uint Drag(PluginValue facts) =>
        facts.TryGet("drag", out PluginValue d) && d.Kind == ValueKind.Map && d["object"].Kind == ValueKind.Integer ? d["object"].AsUInt32() : 0;

    /// <summary>retail_ui.pages: each page and whether it is open.</summary>
    public static Dictionary<string, bool> ReadPages(PluginValue v)
    {
        var pages = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (v.Kind != ValueKind.Map) return pages;
        foreach (var (page, open) in v.AsMap())
            if (open.Kind == ValueKind.Bool) pages[page] = open.AsBool();
        return pages;
    }

    /// <summary>
    /// vendor.info's answer, read as its declared record (the SDK's typed results): the open vendor, or null
    /// (none open, or an answer not of the declared shape).
    /// </summary>
    public static VendorFacts? ReadVendor(PluginValue v)
    {
        VendorInfo? info;
        try { info = OpResult.Parse<VendorInfo>("vendor.info", v); }
        catch (RemotePlugin.Sdk.Events.EventShapeException) { return null; }
        if (info == null) return null;
        var stock = info.Stock.Select(r => new VendorRow((uint)r.Id, r.Name, (int)r.Amount, r.Unlimited ?? r.Amount < 0,
            (uint)(r.Wcid ?? 0), (uint)(r.Icon ?? 0), (uint)(r.Type ?? 0), (int)Math.Max(1, r.Stack ?? 1), (int)(r.MaxStack ?? 0),
            (int)(r.Value ?? 0), (int)(r.Burden ?? 0), r.PackSlot ?? false)).ToList();
        return new VendorFacts((uint)info.Id, info.Name ?? "", (float)info.BuyRate, (float)info.SellRate,
            (uint)(info.Currency?.Wcid ?? 0), info.Currency?.Name ?? "", (int)(info.Currency?.ServerCount ?? 0), info.Money, stock);
    }
}
