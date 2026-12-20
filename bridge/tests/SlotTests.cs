// Every slot of the plugin table the sidecar's plugins get (RynthCore's, with the sidecar's own over it), called
// through the table itself (the function pointers a plugin calls), on a host whose session is a FedSession: each
// action slot reaches the session as its request, and nothing reaches the game any other way (the fed session has
// no way to send anything but requests).

using System.Reflection;
using System.Runtime.InteropServices;
using RynthCore.Headless.Host;
using RynthCore.Headless.Messages;
using RynthCore.Headless.Net;
using RynthCore.PluginSdk;
using Xunit;

namespace RynthSidecar.Tests;

public unsafe class SlotTests
{
    /// <summary>Action slots, and the request each must make at the source.</summary>
    private static readonly Dictionary<string, string> Actions = new()
    {
        ["ChangeCombatModeFn"] = "SetCombatMode",
        ["CancelAttackFn"] = "CancelAttack",
        ["QueryHealthFn"] = "QueryHealth",
        ["MeleeAttackFn"] = "MeleeAttack",
        ["MissileAttackFn"] = "MissileAttack",
        ["CastSpellFn"] = "Cast",
        ["UseObjectFn"] = "Use",
        ["UseObjectOnFn"] = "UseOn",
        ["UseEquippedItemFn"] = "UseOn",
        ["MoveItemExternalFn"] = "Split|MoveItem",   // a split off a stack, the whole item otherwise
        ["MoveItemInternalFn"] = "MoveItem",
        ["PutItemInContainerFn"] = "MoveItem",
        ["SalvageDirectFn"] = "Salvage",
        ["SalvagePanelExecuteFn"] = "Salvage",   // the panel opened with the tool and an item added first (below)
        ["SplitStackInternalFn"] = "Split",
        ["MergeStackInternalFn"] = "Merge",
        ["GiveObjectToFn"] = "Give",
        ["WieldItemFn"] = "Wield",
        ["CloseContainerFn"] = "StopViewing",
        ["SelectItemFn"] = "Select",
        ["SetSelectedObjectIdFn"] = "Select",
        ["WriteToChatFn"] = "Print",
        ["InvokeChatParserFn"] = "Tell",
        ["DoMovementFn"] = "SetDriveMotion",
        ["StopMovementFn"] = "SetDriveMotion",
        ["SetMotionFn"] = "SetDriveMotion",
        ["SetAutoRunFn"] = "SetAutoRun",
        ["StopCompletelyFn"] = "StopCompletely",
        ["TurnToHeadingFn"] = "FaceHeading",
        ["JumpNonAutonomousFn"] = "Jump",
        ["TapJumpFn"] = "Jump",
        ["DoJumpFn"] = "Jump",
        ["LaunchJumpWithMotionFn"] = "Jump",
        ["RequestIdFn"] = "Identify",
        // Armed now, answered when the server's question comes (below).
        ["ArmConfirmationFn"] = "ConfirmationResponse",
        // The client's own attack: by combat mode, so nothing in peace (the request is MeleeAttack or MissileAttack).
        ["NativeAttackFn"] = "",
        ["TradeOpenFn"] = "TradeOpen",
        ["TradeAddFn"] = "TradeAdd",
        ["TradeAcceptFn"] = "TradeAccept",
        ["TradeDeclineFn"] = "TradeDecline",
        ["TradeResetFn"] = "TradeReset",
        ["TradeCloseFn"] = "TradeClose",
    };

    /// <summary>Slots that send only to an open vendor (CommerceTests reads what they send).</summary>
    private static readonly HashSet<string> Desk = new() { "VendorBuyFn", "VendorSellFn" };

    /// <summary>Slots that change only the host's own state, or nothing: no request.</summary>
    private static readonly HashSet<string> Local = new()
    {
        "ForceResetBusyCountFn", "CommenceJumpFn", "SetAutonomyLevelFn", "SetIncomingChatSuppressionFn",
        "SetFpsLimitFn", "SetRadarSuppressedFn", "SetPowerbarSuppressedFn", "SetChatSuppressedFn", "ProbeClientHooksFn",
        "LogFn", "SendPluginCommandFn",
        // The plugins' world drawing, which the host keeps and draws: no request.
        "Nav3DClearFn", "Nav3DAddLineFn", "Nav3DAddRingFn", "Nav3DAddRingExFn", "Nav3DAddTriangleFn",
        // The salvage panel is the client's own list until its Salvage button (SalvagePanelExecute) sends it.
        "SalvagePanelOpenFn", "SalvagePanelAddItemFn",
        // Which server messages the calling plugin hears.
        "SetServerMessageInterestFn",
        // The client's own pages (asked of the source's pages, not a request), and what this host has none of.
        "AcPanelFn", "WebPanelOpenFn", "WebPanelNavigateFn", "WebPanelCloseFn", "WebPanelGetStateFn",
        // The world's light, asked of the source's light, not as a request (UnreachedSlotTests).
        "SetAmbientLightFloorFn",
        // Spending experience goes through the sidecar's trainer, priced from the dats (TrainingTests).
        "RaiseFn", "TrainSkillFn",
        // A ghost dropped from the host's own world model.
        "RemoveClientObjectFn",
        // The camera, asked of the source's camera, not as a request (UnreachedSlotTests).
        "CameraActionFn",
    };

    private static bool IsRead(string slot) =>
        slot.StartsWith("Get", StringComparison.Ordinal) || slot.StartsWith("Is", StringComparison.Ordinal)
        || slot.StartsWith("Has", StringComparison.Ordinal) || slot.StartsWith("Read", StringComparison.Ordinal)
        || slot is "ObjectIsAttackableFn" or "WorldToScreenFn";

    /// <summary>The table the sidecar's plugins get, over <paramref name="ctx"/>.</summary>
    private static RynthCoreApiNative* Table(Fixture fx, HostContext ctx) => Table(fx, ctx, out _);

    private static RynthCoreApiNative* Table(Fixture fx, HostContext ctx, out HostSlots slots)
    {
        fx.Fed.Host = ctx;
        var table = new BridgeTable();
        slots = new HostSlots(fx.Fed, ctx, table);
        return table.Api;
    }

    /// <summary>
    /// The API the bridge says it serves (DerethBridge.HighestApi, which a release's build checks against Rynth's) is
    /// the one RynthCore's host reports in the table the plugins get: a newer RynthCore is noticed here first.
    /// </summary>
    [Fact]
    public void The_bridge_serves_the_api_rynthcores_host_reports()
    {
        var fx = new Fixture().FeedAll();
        RynthCoreApiNative* api = Table(fx, new HostContext(fx.Fed, "rynthbot", null, null));
        Assert.Equal(DerethBridge.HighestApi, HostApi.ApiVersion);
        Assert.Equal(DerethBridge.HighestApi, api->Version);
    }

    /// <summary>
    /// A chat line no plugin took that RynthCore's host can't send itself (a channel, a reply) goes to the client's
    /// chat; one it sends itself is its game action; the engine's /rc is never sent.
    /// </summary>
    [Fact]
    public void A_chat_line_the_host_cant_send_goes_to_the_clients_chat()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        using HostContext.Scope scope = ctx.Enter();
        var invoke = (delegate* unmanaged[Cdecl]<IntPtr, int>)Filled(Table(fx, ctx))["InvokeChatParserFn"];
        fx.Requests.Requests.Clear();
        Assert.Equal(1, WithUtf16("/f on my way", p => invoke(p)));
        Assert.Equal(1, WithUtf16("hello there", p => invoke(p)));
        Assert.Equal(0, WithUtf16("/rc nothing", p => invoke(p)));
        Assert.Equal(new[] { "SendChatLine /f on my way", "Say hello there" },
            fx.Requests.Requests.Select(r => $"{r.Op} {r.Str(r.Op == "Say" ? "text" : "line")}"));
    }

    private static Dictionary<string, IntPtr> Filled(RynthCoreApiNative* api)
    {
        object boxed = Marshal.PtrToStructure<RynthCoreApiNative>((IntPtr)api);
        return typeof(RynthCoreApiNative).GetFields(BindingFlags.Public | BindingFlags.Instance)
            .Where(f => f.FieldType == typeof(IntPtr) && f.Name.EndsWith("Fn", StringComparison.Ordinal))
            .Select(f => (f.Name, Ptr: (IntPtr)f.GetValue(boxed)!))
            .Where(x => x.Ptr != IntPtr.Zero)
            .ToDictionary(x => x.Name, x => x.Ptr);
    }

    [Fact]
    public void Every_filled_slot_is_an_action_a_read_or_the_hosts_own()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        RynthCoreApiNative* api = Table(fx, ctx);
        var filled = Filled(api);
        Assert.Equal(HostApi.ApiVersion, api->Version);
        Assert.Equal(156, filled.Count);
        var unclassified = filled.Keys.Where(k => !Actions.ContainsKey(k) && !Local.Contains(k) && !Desk.Contains(k) && !IsRead(k)).ToList();
        Assert.Empty(unclassified);
        Assert.DoesNotContain(Actions.Keys, k => !filled.ContainsKey(k));
    }

    [Fact]
    public void Every_action_slot_reaches_the_source_as_its_request()
    {
        var fx = new Fixture().FeedAll();
        // The context is made after the login is fed, as a sidecar that attaches late would be: the
        // objects have no "heard from the server" time yet, so a ghost may be dropped at once.
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        using HostContext.Scope scope = ctx.Enter();
        RynthCoreApiNative* api = Table(fx, ctx, out HostSlots bridge);
        var slots = Filled(api);

        uint me = fx.Me;
        Assert.NotEqual(0u, me);
        var creature = fx.Creature;
        var usable = fx.Usable;
        var carried = fx.Carried.Where(o => o.ContainerId == me && !o.IsContainer).ToList();
        var ust = carried.First(o => o.WeenieClassId == 20646);
        // Two stackable kinds (spell components), so a merge has room to go into.
        var stackable = carried.Where(o => o.Id != ust.Id && (o.Desc.MaxStackSize ?? 0) > 1).ToList();
        Assert.True(stackable.Count >= 2, "the fixture's pack holds two stackable items");
        var item = stackable[0];
        var other = stackable[1];
        uint spell = fx.World.Player.SpellBook.First();

        var made = new Dictionary<string, List<string>>();
        foreach (var (slot, expected) in Actions)
        {
            fx.Now += 1000;   // past every per-call spacing (selection dedupe, chat)
            int before = fx.Requests.Requests.Count;
            int rc = Call(slot, slots[slot], me, creature.Id, usable.Id, ust.Id, item.Id, other.Id, spell);
            if (slot == "ArmConfirmationFn")
            {
                Assert.Equal(1, rc);
                Assert.Equal(before, fx.Requests.Requests.Count);   // arming asks for nothing
                fx.Fed.Received(ConfirmationRequest(me, 3, 0x1234, "You have a 38 percent chance of success. Continue?"));
            }
            // A cast waits in the sidecar's cast slot for the next tick.
            if (slot == "CastSpellFn") bridge.DrainCast();
            made[slot] = fx.Requests.Requests.Skip(before).Select(r => r.Op).ToList();
            if (expected.Length == 0) continue;
            Assert.True(expected.Split('|').Any(made[slot].Contains), $"{slot} made [{string.Join(", ", made[slot])}], not {expected} (rc {rc})");
        }
        // In peace the client's own attack is refused, and asks for nothing.
        Assert.Empty(made["NativeAttackFn"]);
        // Every request one of them made has a contract call, or a named gap.
        foreach (WorldRequest r in fx.Requests.Requests)
        {
            var m = ContractActions.Map(r);
            Assert.True(m.Calls.Count > 0 || !string.IsNullOrEmpty(m.Gap), r.ToString());
        }
    }

    private static int Call(string slot, IntPtr fn, uint me, uint creature, uint usable, uint ust, uint item, uint other, uint spell)
    {
        switch (slot)
        {
            case "ChangeCombatModeFn": return ((delegate* unmanaged[Cdecl]<int, int>)fn)(8);
            case "CancelAttackFn": return ((delegate* unmanaged[Cdecl]<int>)fn)();
            case "QueryHealthFn": return ((delegate* unmanaged[Cdecl]<uint, int>)fn)(creature);
            case "MeleeAttackFn": return ((delegate* unmanaged[Cdecl]<uint, int, float, int>)fn)(creature, 2, 0.5f);
            case "MissileAttackFn": return ((delegate* unmanaged[Cdecl]<uint, int, float, int>)fn)(creature, 2, 0.5f);
            case "CastSpellFn": return ((delegate* unmanaged[Cdecl]<uint, int, int>)fn)(creature, (int)spell);
            case "UseObjectFn": return ((delegate* unmanaged[Cdecl]<uint, int>)fn)(usable);
            case "UseObjectOnFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int>)fn)(item, creature);
            case "UseEquippedItemFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int>)fn)(item, creature);
            case "MoveItemExternalFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int, int>)fn)(item, me, 1);
            case "MoveItemInternalFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int, int, int>)fn)(item, me, 0, 1);
            case "PutItemInContainerFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int, int>)fn)(item, me, 0);
            case "SalvageDirectFn":
            {
                uint* ids = stackalloc uint[] { item, other };
                return ((delegate* unmanaged[Cdecl]<uint, uint*, int, int>)fn)(ust, ids, 2);
            }
            case "SalvagePanelExecuteFn":
                HostContext.Current!.SalvagePanelOpen(ust);
                HostContext.Current!.SalvagePanelAddItem(item);
                return ((delegate* unmanaged[Cdecl]<int>)fn)();
            case "SplitStackInternalFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int, int, int>)fn)(item, me, 0, 1);
            case "MergeStackInternalFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int>)fn)(item, other);
            case "GiveObjectToFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int, int>)fn)(item, creature, 0);
            case "WieldItemFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int>)fn)(item, 0x1000000);
            case "CloseContainerFn": return ((delegate* unmanaged[Cdecl]<uint, int>)fn)(usable);
            case "SelectItemFn": return ((delegate* unmanaged[Cdecl]<uint, int>)fn)(creature);
            case "SetSelectedObjectIdFn": return ((delegate* unmanaged[Cdecl]<uint, int>)fn)(usable);
            case "WriteToChatFn": return WithUtf16("a line from a plugin", p => ((delegate* unmanaged[Cdecl]<IntPtr, int, int>)fn)(p, 5));
            case "InvokeChatParserFn": return WithUtf16("/tell Someone, hello", p => ((delegate* unmanaged[Cdecl]<IntPtr, int>)fn)(p));
            case "DoMovementFn": return ((delegate* unmanaged[Cdecl]<uint, float, int, int>)fn)(MotionCommand.WalkForward, 1f, 1);
            case "StopMovementFn": return ((delegate* unmanaged[Cdecl]<uint, int, int>)fn)(MotionCommand.WalkForward, 1);
            case "SetMotionFn": return ((delegate* unmanaged[Cdecl]<uint, int, int>)fn)(MotionCommand.TurnLeft, 1);
            case "SetAutoRunFn": return ((delegate* unmanaged[Cdecl]<int, int>)fn)(1);
            case "StopCompletelyFn": return ((delegate* unmanaged[Cdecl]<int>)fn)();
            case "TurnToHeadingFn": return ((delegate* unmanaged[Cdecl]<float, int>)fn)(90f);
            case "JumpNonAutonomousFn": return ((delegate* unmanaged[Cdecl]<float, int>)fn)(0.5f);
            case "TapJumpFn": return ((delegate* unmanaged[Cdecl]<int>)fn)();
            case "DoJumpFn": return ((delegate* unmanaged[Cdecl]<int, int>)fn)(1);
            case "LaunchJumpWithMotionFn": return ((delegate* unmanaged[Cdecl]<int, int, int, int, int, int>)fn)(0, 1, 0, 0, 0);
            case "RequestIdFn": return ((delegate* unmanaged[Cdecl]<uint, int>)fn)(creature);
            case "RemoveClientObjectFn": return ((delegate* unmanaged[Cdecl]<uint, int>)fn)(creature);
            case "ArmConfirmationFn": return ((delegate* unmanaged[Cdecl]<uint, int, int, int>)fn)(3, 30, 10_000);
            case "NativeAttackFn": return ((delegate* unmanaged[Cdecl]<int, float, int>)fn)(2, 0.5f);
            case "TradeOpenFn": return ((delegate* unmanaged[Cdecl]<uint, int>)fn)(creature);
            case "TradeAddFn": return ((delegate* unmanaged[Cdecl]<uint, uint, int>)fn)(item, 0);
            case "TradeAcceptFn" or "TradeDeclineFn" or "TradeResetFn" or "TradeCloseFn": return ((delegate* unmanaged[Cdecl]<int>)fn)();
            default: throw new InvalidOperationException("no call for " + slot);
        }
    }

    private static int WithUtf16(string s, Func<IntPtr, int> f)
    {
        IntPtr p = Marshal.StringToHGlobalUni(s);
        try { return f(p); }
        finally { Marshal.FreeHGlobal(p); }
    }

    /// <summary>The server's yes/no question (game event 0x0274) to the player.</summary>
    internal static byte[] ConfirmationRequest(uint player, uint type, uint context, string text)
        => new WireWriter(64).U32(0xF7B0).U32(player).U32(9999).U32(0x0274).U32(type).U32(context).String16L(text).ToArray();
}
