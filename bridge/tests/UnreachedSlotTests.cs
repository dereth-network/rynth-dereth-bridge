// The plugin table's slots RynthAi never reaches, as the sidecar fills them: the sticky confirmation arm (v97), a
// creature's assessed attributes and the player's own picks (v100), AC's own panels as the host's pages, the drops on
// a plugin window (WindowsTests, with the other ImGui tests), the world's light through the source's (the host's
// world.light), and the honest answers for what a source has none of (no world light; no web panel, whose entries
// stay empty).

using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using RemotePlugin.Sdk;
using RynthCore.Headless.Host;
using RynthCore.Headless.Net;
using RynthCore.Headless.Session;
using RynthCore.PluginSdk;
using Xunit;

namespace RynthSidecar.Tests;

public unsafe class UnreachedSlotTests
{
    private static IntPtr Slot(RynthCoreApiNative* api, string name) =>
        (IntPtr)typeof(RynthCoreApiNative).GetField(name)!.GetValue(Marshal.PtrToStructure<RynthCoreApiNative>((IntPtr)api))!;

    /// <summary>A game event to the player, in its envelope.</summary>
    private static void Event(Fixture fx, uint type, Action<WireWriter> body)
    {
        var w = new WireWriter(64).U32(0xF7B0).U32(fx.Me).U32(9999).U32(type);
        body(w);
        fx.Fed.Received(w.ToArray());
    }

    private static (Fixture Fx, HostContext Ctx) Host()
    {
        var fx = new Fixture().FeedAll();
        return (fx, new HostContext(fx.Fed, "rynthbot", null, null));
    }

    /// <summary>The table a plugin of the sidecar's host gets, and the slots behind it.</summary>
    private static RynthCoreApiNative* Bridged(Fixture fx, HostContext ctx, out HostSlots slots)
    {
        PluginHost plugins = BridgeTable.Host(ctx, fx.Fed, out slots);
        string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), Path.Combine(dir, "fakeai.dll"));
        Assert.True(plugins.Load(Path.Combine(dir, "fakeai.dll")));
        return BridgeTable.Of(plugins);
    }

    [Fact]
    public void The_sticky_arm_answers_yes_at_its_minimum_leaves_the_rest_and_stays()
    {
        var (fx, ctx) = Host();
        RynthCoreApiNative* api = Bridged(fx, ctx, out HostSlots slots);
        Assert.Equal(DerethBridge.HighestApi, api->Version);
        using var scope = ctx.Enter();
        var arm = (delegate* unmanaged[Cdecl]<uint, int, int, int>)Slot(api, "ArmConfirmationFn");
        var last = (delegate* unmanaged[Cdecl]<uint*, uint*, int*, int*, int*, int>)Slot(api, "GetLastConfirmationFn");
        int Outcome() { int o; last(null, null, null, &o, null); return o; }
        int Answers() => fx.Requests.Requests.Count(r => r.Op == "ConfirmationResponse");
        void Ask(string text) => fx.Fed.Received(SlotTests.ConfirmationRequest(fx.Me, 3, 0x1234, text));

        // No minimum, an unknown flag bit, a type of 0: refused.
        Assert.Equal(-3, arm(3, 0x100, 10_000));
        Assert.Equal(-3, arm(3, 0x200 | 30, 10_000));
        Assert.Equal(-3, arm(0, 0x100 | 30, 10_000));
        Assert.Equal(1, arm(3, 0x100 | 30, 10_000));
        Ask("You have a 38 percent chance of success. Continue?");
        Assert.Equal((5, 1), (Outcome(), Answers()));
        // Below the minimum, or no percent: left to the client, never answered No; the arm stays for the next.
        Ask("You have a 12 percent chance of success. Continue?");
        Assert.Equal((1, 1), (Outcome(), Answers()));
        Ask("Do you wish to continue?");
        Assert.Equal((1, 1), (Outcome(), Answers()));
        Ask("You have a 90 percent chance of success. Continue?");
        Assert.Equal((5, 2), (Outcome(), Answers()));
        // A one-shot goes first and is spent; its disarm never touches the sticky arm.
        Assert.Equal(1, arm(3, 50, 10_000));
        Ask("You have a 40 percent chance of success. Continue?");
        Assert.Equal((3, 3), (Outcome(), Answers()));
        Assert.Equal(1, arm(3, 0, 0));
        Ask("You have a 40 percent chance of success. Continue?");
        Assert.Equal((5, 4), (Outcome(), Answers()));
        // The flag with no timeout disarms the sticky arm alone.
        Assert.Equal(1, arm(3, 0x100, 0));
        Ask("You have a 40 percent chance of success. Continue?");
        Assert.Equal((1, 4), (Outcome(), Answers()));
        // It runs out.
        Assert.Equal(1, arm(3, 0x100 | 30, 1000));
        fx.Now += 1001;
        Ask("You have a 40 percent chance of success. Continue?");
        Assert.Equal((1, 4), (Outcome(), Answers()));
    }

    [Fact]
    public void A_creatures_attributes_are_its_last_successful_assess_and_a_failed_roll_keeps_them()
    {
        var (fx, ctx) = Host();
        RynthCoreApiNative* api = Bridged(fx, ctx, out HostSlots slots);
        using var scope = ctx.Enter();
        var get = (delegate* unmanaged[Cdecl]<uint, uint*, uint*, int>)Slot(api, "GetCreatureAttributesFn");
        uint creature = fx.Creature.Id;
        uint* values = stackalloc uint[6];
        uint bits;
        Assert.Equal(0, get(creature, values, &bits));
        void Assess(bool success, uint strength) => Event(fx, 0x00C9, w => w.U32(creature).U32(0x100).U32(success ? 1u : 0u)
            .U32(0x9).U32(40).U32(50).U32(strength).U32(60).U32(70).U32(80).U32(90).U32(100).U32(20).U32(30).U32(25).U32(35)
            .U16(0x0003).U16(0x0001));
        Assess(true, 55);
        Assert.Equal(1, get(creature, values, &bits));
        Assert.Equal(new uint[] { 55, 60, 70, 80, 90, 100 }, new ReadOnlySpan<uint>(values, 6).ToArray());
        Assert.Equal(0x0001_0003u, bits);
        Assess(false, 1);
        Assert.Equal(1, get(creature, values, &bits));
        Assert.Equal(55u, values[0]);
    }

    [Fact]
    public void A_pick_is_the_players_own_selection_never_one_a_plugin_made()
    {
        var (fx, ctx) = Host();
        RynthCoreApiNative* api = Bridged(fx, ctx, out HostSlots slots);
        using var scope = ctx.Enter();
        var pick = (delegate* unmanaged[Cdecl]<uint*, uint*, int>)Slot(api, "GetPlayerPickFn");
        var select = (delegate* unmanaged[Cdecl]<uint, int>)Slot(api, "SelectItemFn");
        uint obj, kind;
        Assert.Equal(0, pick(&obj, &kind));
        uint creature = fx.Creature.Id, other = fx.Usable.Id;
        fx.Fed.Facts(new FrameFacts(fx.Now / 1000.0, null, creature, null));
        Assert.Equal(1, pick(&obj, &kind));
        Assert.Equal((creature, 1u), (obj, kind));
        // A plugin's selection, which the client then shows: no pick.
        fx.Now += 1000;
        Assert.Equal(1, select(other));
        fx.Fed.Facts(new FrameFacts(fx.Now / 1000.0, null, other, null));
        Assert.Equal(1, pick(&obj, &kind));
        Assert.Equal(creature, obj);
        // The host's world.picked: a pick of kind 2, the selection left as it is.
        fx.Fed.Picked(creature);
        Assert.Equal(2, pick(&obj, &kind));
        Assert.Equal((creature, 2u), (obj, kind));
        Assert.Equal(other, ctx.SelectedId);
    }

    /// <summary>A camera as a test plays it: what was asked.</summary>
    private sealed class Camera : IClientCamera
    {
        public readonly List<(int, bool)> Worked = new();
        public bool Work(int action, bool pressed)
        {
            Worked.Add((action, pressed));
            return true;
        }
    }

    [Fact]
    public void CameraAction_works_the_sources_camera_and_the_host_is_asked_by_its_controls_name()
    {
        var (fx, ctx) = Host();
        RynthCoreApiNative* api = Bridged(fx, ctx, out HostSlots slots);
        using var scope = ctx.Enter();
        var action = (delegate* unmanaged[Cdecl]<int, int, int>)Slot(api, "CameraActionFn");
        Assert.Equal(0, action(1, 1));   // a source with no camera
        var camera = new Camera();
        slots.Camera = camera;
        Assert.Equal((1, 1, -1, -1), (action(1, 1), action(1, 0), action(8, 1), action(-1, 1)));
        Assert.Equal(new[] { (1, true), (1, false) }, camera.Worked);
        var calls = new List<(string Op, PluginValue Args)>();
        var contract = new HostContract((op, args, then) => calls.Add((op, args)), (_, _, _) => { }, () => PluginValue.Null,
            new VendorDesk((_, _, _) => { }));
        Assert.True(contract.Work(5, true));
        Assert.False(contract.Work(8, true));
        var (op, a) = Assert.Single(calls);
        Assert.Equal(("ui.camera", "closer", true), (op, a.GetString("control"), a["pressed"].AsBool()));
    }

    /// <summary>The client's pages as a test plays them: what is open, and what was asked.</summary>
    private sealed class Pages : IRetailPanels
    {
        public readonly Dictionary<string, bool> Open = new() { ["inventory"] = false, ["map"] = true };
        public readonly List<(string, bool?)> Asked = new();
        public bool Refuse;
        public int IsOpen(string page) => Open.TryGetValue(page, out bool o) ? (o ? 1 : 0) : -1;
        public bool Request(string page, bool? open)
        {
            if (Refuse || !Open.ContainsKey(page)) return false;
            Asked.Add((page, open));
            return true;
        }
    }

    [Fact]
    public void AC_panels_are_the_hosts_pages_by_their_ids_and_one_without_a_page_is_none()
    {
        var (fx, ctx) = Host();
        RynthCoreApiNative* api = Bridged(fx, ctx, out HostSlots slots);
        using var scope = ctx.Enter();
        var panel = (delegate* unmanaged[Cdecl]<int, int, int>)Slot(api, "AcPanelFn");
        Assert.Equal(-1, panel(7, 0));   // a source with no pages
        var pages = new Pages();
        slots.Panels = pages;
        Assert.Equal((0, 1, -1), (panel(7, 0), panel(16, 0), panel(13, 0)));   // the pack, the map, a page this host lacks
        Assert.Equal(-1, panel(15, 0));   // vitae: no page
        Assert.Equal((1, 1, 1), (panel(7, 2), panel(16, 3), panel(7, 1)));
        Assert.Equal(new (string, bool?)[] { ("inventory", true), ("map", false), ("inventory", null) }, pages.Asked);
        pages.Refuse = true;
        Assert.Equal(-1, panel(7, 2));
        Assert.Equal(-1, panel(7, 4));
    }

    [Fact]
    public void A_page_opens_only_while_a_players_gesture_is_live_and_toggles_from_what_is_open()
    {
        long now = 0;
        var calls = new List<(string Op, PluginValue Args)>();
        var contract = new HostContract((op, args, then) =>
            {
                calls.Add((op, args));
                then(CallResult.Ok(op == "retail_ui.pages"
                    ? PluginValue.Map(("inventory", PluginValue.From(false)), ("map", PluginValue.From(true)))
                    : PluginValue.From(true)));
            },
            (_, _, _) => { }, () => PluginValue.Null,
            new VendorDesk((_, _, _) => { }), () => now);
        IRetailPanels pages = contract;
        contract.OnFrame();
        Assert.Equal((0, 1, -1), (pages.IsOpen("inventory"), pages.IsOpen("map"), pages.IsOpen("spellbook")));
        Assert.False(pages.Request("inventory", true));
        Assert.True(HostContract.IsGesture(PluginValue.Map(("kind", PluginValue.From("down")))));
        Assert.True(HostContract.IsGesture(PluginValue.Map(("kind", PluginValue.From("key")), ("down", PluginValue.From(true)))));
        Assert.False(HostContract.IsGesture(PluginValue.Map(("kind", PluginValue.From("key")), ("down", PluginValue.From(false)))));
        Assert.False(HostContract.IsGesture(PluginValue.Map(("kind", PluginValue.From("move")))));
        contract.NoteGesture();
        now += HostContract.ActivationMs;
        Assert.True(pages.Request("map", null));
        Assert.False(pages.Request("spellbook", true));
        Assert.Contains(calls, c => c.Op == "retail_ui.close" && c.Args.GetString("page") == "map");
        Assert.DoesNotContain(calls, c => c.Op == "retail_ui.open");
        now += 1;
        Assert.False(pages.Request("inventory", true));
    }

    /// <summary>The client's world light as a test plays it: the floors asked for, and the light it answers.</summary>
    private sealed class WorldLight : IWorldLight
    {
        public readonly List<uint> Floors = new();
        public bool Live = true;
        public bool SetFloor(uint rgb)
        {
            Floors.Add(rgb);
            return Live;
        }
        public bool TryGet(out uint client, out uint applied)
        {
            (client, applied) = Live ? (0xFF333333u, 0xFF404040u) : (0u, 0u);
            return Live;
        }
    }

    [Fact]
    public void The_world_light_slots_are_the_sources_light_and_the_contracts_world_light()
    {
        var (fx, ctx) = Host();
        RynthCoreApiNative* api = Bridged(fx, ctx, out HostSlots slots);
        using var scope = ctx.Enter();
        var set = (delegate* unmanaged[Cdecl]<uint, int>)Slot(api, "SetAmbientLightFloorFn");
        var get = (delegate* unmanaged[Cdecl]<uint*, uint*, int>)Slot(api, "GetAmbientLightFn");
        var light = new WorldLight();
        slots.Light = light;
        uint client = 7, applied = 7;
        Assert.Equal((1, 1), (set(0xFF404040), get(&client, &applied)));
        Assert.Equal((0xFF333333u, 0xFF404040u), (client, applied));
        Assert.Equal(new[] { 0x404040u }, light.Floors);   // the alpha byte dropped
        Assert.Equal(1, get(null, null));
        light.Live = false;
        client = applied = 7;
        Assert.Equal((0, 0), (set(0x101010), get(&client, &applied)));
        Assert.Equal((0u, 0u), (client, applied));

        // The contract's side: the floor is the host's world.light_floor, the light world.light's last answer.
        var calls = new List<(string Op, PluginValue Args)>();
        var answer = PluginValue.Map(("ambient", PluginValue.From(0x404040L)), ("without_floor", PluginValue.From(0x333333L)),
            ("floor", PluginValue.From(0x404040L)));
        bool has = true;
        long now = 0;
        var contract = new HostContract((op, args, then) =>
            {
                calls.Add((op, args));
                then(has ? CallResult.Ok(op == "world.light" ? answer : PluginValue.Null)
                    : CallResult.Error("failed", "this host has no world.light (" + op + ")"));
            },
            (_, _, _) => { }, () => PluginValue.Null, new VendorDesk((_, _, _) => { }), () => now);
        IWorldLight world = contract;
        Assert.False(world.SetFloor(0), "not live before the host answers");
        Assert.Empty(calls);   // and a floor of none, with none set, is not asked for
        contract.OnFrame();    // the first frame asks for the light
        Assert.DoesNotContain(calls, c => c.Op == "world.light_floor");   // the host's floor, not ours: left alone
        Assert.True(world.TryGet(out client, out applied));
        Assert.Equal((0xFF333333u, 0xFF404040u), (client, applied));
        Assert.True(world.SetFloor(0xFF404040));
        Assert.Equal(0x404040L, calls.Last(c => c.Op == "world.light_floor").Args["floor"].AsInt64());
        now += HostContract.LightEveryMs;
        contract.OnFrame();
        Assert.Equal(2, calls.Count(c => c.Op == "world.light"));
        has = false;
        Assert.False(world.SetFloor(0), "the floor goes back to none, and a host without world.light refuses it");
        Assert.False(world.TryGet(out client, out applied));
        Assert.Equal((0u, 0u), HostContract.ReadLight(PluginValue.Null));
    }

    /// <summary>A contract on the test's clock whose calls are kept, each answer held for the test to give.</summary>
    private static (HostContract Contract, List<(string Op, PluginValue Args, Action<CallResult> Then)> Calls) HeldContract(Func<long> now)
    {
        var calls = new List<(string Op, PluginValue Args, Action<CallResult> Then)>();
        var contract = new HostContract((op, args, then) => calls.Add((op, args, then)), (_, _, _) => { }, () => PluginValue.Null,
            new VendorDesk((_, _, _) => { }), now);
        return (contract, calls);
    }

    private static readonly PluginValue LightAnswer =
        PluginValue.Map(("ambient", PluginValue.From(0x404040L)), ("without_floor", PluginValue.From(0x333333L)));

    /// <summary>Answers every world.light ask still held, and forgets them; how many there were.</summary>
    private static int AnswerLights(List<(string Op, PluginValue Args, Action<CallResult> Then)> calls)
    {
        var asks = calls.Where(c => c.Op == "world.light").ToList();
        calls.RemoveAll(c => c.Op == "world.light");
        foreach (var c in asks) c.Then(CallResult.Ok(LightAnswer));
        return asks.Count;
    }

    [Fact]
    public void The_world_light_is_asked_every_half_second_of_the_clock_however_many_frames_there_are()
    {
        long now = 0;
        var (contract, calls) = HeldContract(() => now);
        contract.OnFrame();   // the first frame: the start's ask
        int asked = AnswerLights(calls);
        // A frame every millisecond for two seconds, each answer given at once: an ask at 500, 1000 and 1500 ms.
        for (now = 1; now < 2000; now++)
        {
            contract.OnFrame();
            asked += AnswerLights(calls);
        }
        Assert.Equal(4, asked);
        Assert.True(((IWorldLight)contract).TryGet(out uint client, out uint applied));
        Assert.Equal((0xFF333333u, 0xFF404040u), (client, applied));
    }

    [Fact]
    public void A_world_light_ask_not_answered_yet_is_not_asked_again_until_its_answer_or_five_seconds()
    {
        long now = 0;
        var (contract, calls) = HeldContract(() => now);
        int Asks() => calls.Count(c => c.Op == "world.light");
        contract.OnFrame();
        Assert.Equal(1, Asks());
        for (now = 1; now < HostContract.AnswerMaxMs; now++) contract.OnFrame();
        Assert.Equal(1, Asks());
        // Five seconds without an answer: asked again, and the first answer, late, is not taken.
        contract.OnFrame();
        Assert.Equal(2, Asks());
        var (first, second) = (calls.First(c => c.Op == "world.light"), calls.Last(c => c.Op == "world.light"));
        first.Then(CallResult.Ok(LightAnswer));
        Assert.False(((IWorldLight)contract).TryGet(out _, out _));
        now++;
        contract.OnFrame();
        Assert.Equal(2, Asks());
        // The second's answer: the next ask half a second after it was asked, not before.
        second.Then(CallResult.Ok(LightAnswer));
        Assert.True(((IWorldLight)contract).TryGet(out _, out _));
        long askedAt = HostContract.AnswerMaxMs;
        for (; now < askedAt + HostContract.LightEveryMs; now++) contract.OnFrame();
        Assert.Equal(2, Asks());
        contract.OnFrame();
        Assert.Equal(3, Asks());
    }

    [Fact]
    public void An_unchanged_floor_is_sent_once_and_a_changed_one_again()
    {
        long now = 0;
        var (contract, calls) = HeldContract(() => now);
        IWorldLight world = contract;
        List<long> Floors() => calls.Where(c => c.Op == "world.light_floor").Select(c => c.Args["floor"].AsInt64()).ToList();
        contract.OnFrame();
        AnswerLights(calls);
        // Set every frame for a second, unchanged: one world.light_floor. Each answers true while the host draws the light.
        for (int i = 0; i < 1000; i++)
        {
            now++;
            contract.OnFrame();
            AnswerLights(calls);
            Assert.True(world.SetFloor(0xFF404040));
        }
        Assert.Equal(new[] { 0x404040L }, Floors());
        world.SetFloor(0x505050);
        world.SetFloor(0x505050);
        world.SetFloor(0);
        world.SetFloor(0);
        Assert.Equal(new[] { 0x404040L, 0x505050L, 0L }, Floors());

        // A floor the host refused: not sent again while the host's light isn't live, then sent once it answers.
        world.SetFloor(0x606060);
        calls.Last(c => c.Op == "world.light_floor").Then(CallResult.Error("failed", "refused"));
        Assert.False(world.SetFloor(0x606060));
        Assert.Equal(4, Floors().Count);
        now += HostContract.LightEveryMs;
        contract.OnFrame();
        Assert.Equal(1, AnswerLights(calls));
        Assert.True(world.SetFloor(0x606060));
        Assert.True(world.SetFloor(0x606060));
        Assert.Equal(new[] { 0x404040L, 0x505050L, 0L, 0x606060L, 0x606060L }, Floors());
    }

    [Fact]
    public void The_pages_are_asked_every_second_of_the_clock_one_ask_out_at_a_time()
    {
        long now = 0;
        var (contract, calls) = HeldContract(() => now);
        IRetailPanels pages = contract;
        var pagesAnswer = PluginValue.Map(("inventory", PluginValue.From(false)), ("map", PluginValue.From(true)));
        int AnswerPages()
        {
            var asks = calls.Where(c => c.Op == "retail_ui.pages").ToList();
            calls.RemoveAll(c => c.Op == "retail_ui.pages");
            foreach (var c in asks) c.Then(CallResult.Ok(pagesAnswer));
            return asks.Count;
        }
        // A frame every millisecond for three seconds, each answer given at once: the start's ask, then 1000 and 2000 ms.
        contract.OnFrame();
        int asked = AnswerPages();
        for (now = 1; now < 3000; now++)
        {
            contract.OnFrame();
            asked += AnswerPages();
        }
        Assert.Equal(3, asked);
        Assert.Equal((0, 1), (pages.IsOpen("inventory"), pages.IsOpen("map")));

        // An answer held back: no other ask until it comes, or until it has gone five seconds unanswered.
        int Held() => calls.Count(c => c.Op == "retail_ui.pages");
        long askedAt = now;
        contract.OnFrame();
        Assert.Equal(1, Held());
        for (; now < askedAt + HostContract.AnswerMaxMs; now++) contract.OnFrame();
        Assert.Equal(1, Held());
        contract.OnFrame();
        Assert.Equal(2, Held());
        // The late first answer is not taken; the second's is.
        calls.First(c => c.Op == "retail_ui.pages").Then(CallResult.Ok(PluginValue.Map(("inventory", PluginValue.From(true)))));
        Assert.Equal(0, pages.IsOpen("inventory"));
        calls.Last(c => c.Op == "retail_ui.pages").Then(CallResult.Ok(pagesAnswer));
        Assert.Equal(1, pages.IsOpen("map"));

        // An open or a close asks for the pages again at once, whatever the clock says.
        calls.Clear();
        contract.NoteGesture();
        Assert.True(pages.Request("map", false));
        calls.Single(c => c.Op == "retail_ui.close").Then(CallResult.Ok(PluginValue.From(true)));
        Assert.Equal(1, Held());
    }

    [Fact]
    public void A_floor_the_host_no_longer_has_is_sent_again_when_its_world_light_says_so()
    {
        long now = 0;
        var (contract, calls) = HeldContract(() => now);
        IWorldLight world = contract;
        List<long> Floors() => calls.Where(c => c.Op == "world.light_floor").Select(c => c.Args["floor"].AsInt64()).ToList();
        PluginValue LightWith(long floor) => PluginValue.Map(("ambient", PluginValue.From(0x404040L)),
            ("without_floor", PluginValue.From(0x333333L)), ("floor", PluginValue.From(floor)));
        void Answer(long floor)
        {
            var ask = calls.Single(c => c.Op == "world.light");
            calls.Remove(ask);
            ask.Then(CallResult.Ok(LightWith(floor)));
        }
        void Frame()
        {
            now += HostContract.LightEveryMs;
            contract.OnFrame();
        }
        contract.OnFrame();
        Answer(0);   // no floor, and none set: nothing to send
        Assert.Empty(Floors());
        Assert.True(world.SetFloor(0x404040));
        Assert.Equal(new[] { 0x404040L }, Floors());
        // The host answers with no floor (it dropped ours): ours goes again, once.
        Frame();
        Answer(0);
        Assert.Equal(new[] { 0x404040L, 0x404040L }, Floors());
        // The host's floor is ours again: nothing more, answer after answer.
        Frame();
        Answer(0x404040);
        Frame();
        Answer(0x404040);
        Assert.Equal(2, Floors().Count);
        // Another plugin's floor, the last one set: left alone, answer after answer.
        for (int i = 0; i < 4; i++)
        {
            Frame();
            Answer(0x606060);
        }
        Assert.Equal(2, Floors().Count);

        // Ours none, and the host has another plugin's: nothing goes (none is never sent in answer).
        var (other, otherCalls) = HeldContract(() => now);
        other.OnFrame();
        for (int i = 0; i < 3; i++)
        {
            var ask = otherCalls.Single(c => c.Op == "world.light");
            otherCalls.Remove(ask);
            ask.Then(CallResult.Ok(LightWith(0x101010)));
            now += HostContract.LightEveryMs;
            other.OnFrame();
        }
        Assert.DoesNotContain(otherCalls, c => c.Op == "world.light_floor");
    }

    [Fact]
    public void There_is_no_world_light_or_web_panel_here_and_each_says_so()
    {
        var (fx, ctx) = Host();
        RynthCoreApiNative* api = Bridged(fx, ctx, out _);
        using var scope = ctx.Enter();
        Assert.Equal(0, ((delegate* unmanaged[Cdecl]<uint, int>)Slot(api, "SetAmbientLightFloorFn"))(0x404040));
        uint client = 7, applied = 7;
        Assert.Equal(0, ((delegate* unmanaged[Cdecl]<uint*, uint*, int>)Slot(api, "GetAmbientLightFn"))(&client, &applied));
        Assert.Equal((0u, 0u), (client, applied));
        // No web panel: its entries are empty, which the SDK reads as an engine without one.
        Assert.False(new RynthCoreHost(*api).HasWebPanel);
    }

    /// <summary>
    /// What Dereth has no way to do is an empty entry, which the SDK reads as an engine without it: a filled one would
    /// tell the plugin "sent" and nothing would be. RynthAi then asks for the Fellowship panel, RynthLua tells by name,
    /// and the nav markers keep their old look.
    /// </summary>
    [Fact]
    public void Fellowship_updates_tells_by_id_nav_meshes_and_held_chests_are_not_offered()
    {
        var (fx, ctx) = Host();
        var host = new RynthCoreHost(*Bridged(fx, ctx, out _));
        using var scope = ctx.Enter();
        fx.Requests.Requests.Clear();
        Assert.False(host.HasFellowshipUpdates);
        Assert.False(host.HasSendTellById);
        Assert.False(host.HasNav3DMesh);
        Assert.False(host.HasHoldContainerOpen);
        Assert.False(host.RequestFellowshipUpdates());
        Assert.False(host.SendTellById(fx.Me, "hello"));
        Assert.Empty(fx.Requests.Requests);
    }
}
