// RynthAi's vendor and trade slots in the sidecar, called through the stand-in RynthAi (bridge/tests/fakeai) as
// RynthAi makes them, through RynthCoreHost: the open vendor read from the host's vendor.info and bought from and
// sold to through act.request (the vendor desk, over a host the test plays); a trade between players read from
// the server's trade events, and asked for as the contract's trade actions.

using System.Runtime.InteropServices;
using RemotePlugin.Sdk;
using RynthCore.Headless.Host;
using RynthCore.Headless.Net;
using Xunit;

namespace RynthSidecar.Tests;

public class CommerceTests
{
    private const uint Vendor = 0x80001000, Bread = 0x80001001, Taper = 0x80001002, Partner = 0x50000AB1;

    /// <summary>The headless host over the login, the stand-in RynthAi loaded, and a vendor desk whose host the test plays.</summary>
    private sealed class Rig
    {
        public readonly Fixture Fx = new Fixture().FeedAll();
        public readonly List<string> Logged = new();
        public readonly List<(string Op, PluginValue Args)> Calls = new();
        public readonly List<(string Action, PluginValue Args, Action<bool, string> Done, Action<string> Refused)> Acts = new();
        public readonly VendorDesk Desk;
        public readonly HostContext Context;
        public readonly PluginHost Plugins;
        /// <summary>What the host answers vendor.info with.</summary>
        public PluginValue VendorAnswer = PluginValue.Null;

        public Rig()
        {
            Desk = new VendorDesk((op, args, then) =>
                {
                    Calls.Add((op, args));
                    then(CallResult.Ok(op == "vendor.info" ? VendorAnswer : PluginValue.Null));
                },
                (action, args, done, refused) => Acts.Add((action, args, done, refused)),
                id => id == Bread ? 40 : null);
            Fx.Fed.Vendors = Desk;
            Context = new HostContext(Fx.Fed, "rynthbot", null, null) { LogSink = Logged.Add };
            Plugins = new PluginHost(Context);
            string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
            string dll = Path.Combine(dir, "fakeai.dll");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), dll);
            Assert.True(Plugins.Load(dll));
            Desk.OnFrame();
        }

        /// <summary>The stand-in's command, as RynthAi's own code would make the call; the lines it logged.</summary>
        public List<string> Remote(string action, string value = "")
        {
            int before = Logged.Count;
            using (Context.Enter())
            {
                IntPtr command = Plugins.FindExport("RynthAi", "RynthPluginApplyRemoteCommand");
                IntPtr a = Marshal.StringToHGlobalAnsi(action), v = Marshal.StringToHGlobalAnsi(value);
                unsafe { ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)command)(a, v); }
                Marshal.FreeHGlobal(a);
                Marshal.FreeHGlobal(v);
            }
            return Logged.Skip(before).Where(l => l.StartsWith("[Plugin] fakeai: ", StringComparison.Ordinal))
                .Select(l => l["[Plugin] fakeai: ".Length..]).ToList();
        }

        /// <summary>A trade game event to the player, its type first after the envelope.</summary>
        public void Event(uint type, Action<WireWriter> body)
        {
            var w = new WireWriter(64).U32(0xF7B0).U32(Fx.Me).U32(9999).U32(type);
            body(w);
            Fx.Fed.Received(w.ToArray());
        }
    }

    private static PluginValue Row(uint id, string name, long price, long amount, bool unlimited, long stack, long maxStack, long value, bool packSlot) =>
        PluginValue.Map(("id", PluginValue.From((long)id)), ("name", PluginValue.From(name)), ("price", PluginValue.From(price)),
            ("amount", PluginValue.From(amount)), ("unlimited", PluginValue.From(unlimited)), ("wcid", PluginValue.From(258L)),
            ("icon", PluginValue.From(0x06001234L)), ("type", PluginValue.From(32L)), ("stack", PluginValue.From(stack)),
            ("max_stack", PluginValue.From(maxStack)), ("value", PluginValue.From(value)), ("burden", PluginValue.From(5L)),
            ("pack_slot", PluginValue.From(packSlot)));

    private static PluginValue Shop(PluginValue? currency, long money, uint id = Vendor) => PluginValue.Map(
        ("id", PluginValue.From((long)id)), ("name", PluginValue.From("Tester the Baker")),
        ("buy_rate", PluginValue.From(0.5)), ("sell_rate", PluginValue.From(1.5)), ("currency", currency ?? PluginValue.Null),
        ("money", PluginValue.From(money)),
        ("buys", PluginValue.Map(("types", PluginValue.From(0x20L)), ("min_value", PluginValue.From(10L)), ("max_value", PluginValue.Null),
            ("magic", PluginValue.False))),
        ("stock", PluginValue.List(Row(Bread, "Bread", 3, -1, true, 1, 1, 2, false),
            Row(Taper, "Taper", 1, 50, false, 10, 100, 10, false))),
        ("buy_list", PluginValue.EmptyList), ("sell_list", PluginValue.EmptyList));

    /// <summary>
    /// RynthAi's vendor slots read the vendor the host's vendor.info names, its terms and each stock row, so it
    /// sees a vendor to trade with; with none open, none; one closed is gone, and each read again is a new
    /// generation of its list.
    /// </summary>
    [Fact]
    public void Rynthais_vendor_slots_read_the_vendor_the_host_names()
    {
        var rig = new Rig();
        Assert.Equal(new[] { "vendor trade True", "no vendor", "no vendor status" }, rig.Remote("vendor"));
        Assert.Contains(rig.Calls, c => c.Op == "events.subscribe" && c.Args.GetString("event") == "commerce.vendor_opened");

        rig.VendorAnswer = Shop(null, 1234);
        rig.Desk.OnEvent(new HostEvent("commerce.vendor_opened", PluginValue.Map(("id", PluginValue.From((long)Vendor)))));
        var said = rig.Remote("vendor");
        Assert.Equal("vendor 0x80001000 Tester the Baker gen 1 types 0x20 min 10 max -1 magic False rates 0.5/1.5 alt 0  -1 have -1 coins 1234 items 2 available True in flight False", said[1]);
        Assert.Equal("vendor item 0x80001001 Bread wcid 258 type 0x20 icon 0x06001234 amount -1 stack 1/1 value 2 unit 2 price 3 burden 5 unlimited True stackable False slot False", said[2]);
        Assert.Equal("vendor item 0x80001002 Taper wcid 258 type 0x20 icon 0x06001234 amount 50 stack 10/100 value 10 unit 1 price 1 burden 5 unlimited False stackable True slot False", said[3]);

        // A vendor that takes its own currency: what the character holds of it, not its pyreals.
        rig.VendorAnswer = Shop(PluginValue.Map(("wcid", PluginValue.From(20630L)), ("name", PluginValue.From("Trade Note")),
            ("server_count", PluginValue.From(7L))), 7);
        rig.Desk.OnEvent(new HostEvent("commerce.vendor_changed", PluginValue.Map(("id", PluginValue.From((long)Vendor)))));
        Assert.Contains("gen 2 types 0x20 min 10 max -1 magic False rates 0.5/1.5 alt 20630 Trade Note 7 have 7 coins -1 items 2", rig.Remote("vendor")[1]);

        rig.Desk.OnEvent(new HostEvent("commerce.vendor_closed", PluginValue.Map(("id", PluginValue.From((long)Vendor)))));
        Assert.Equal("no vendor", rig.Remote("vendor")[1]);
    }

    /// <summary>
    /// RynthAi hears the vendor open as the engine tells it (its OnVendorOpen, which AutoVendor and /ub vendor wait
    /// for): once its list is read, and again each time the list is sent again; a vendor that closes, or another
    /// opened in its place, is its OnVendorClose (after the other's open, in the engine's order of delivery).
    /// </summary>
    [Fact]
    public void Rynthai_hears_the_vendor_open_and_close_as_the_engine_tells_it()
    {
        var rig = new Rig();
        rig.Desk.TellPlugins(rig.Context.Events);
        var bridge = new HostBridge(rig.Context, rig.Plugins);
        List<string> Heard()
        {
            int before = rig.Logged.Count;
            bridge.Tick();
            return rig.Logged.Skip(before).Where(l => l.StartsWith("[Plugin] fakeai: vendor ", StringComparison.Ordinal))
                .Select(l => l["[Plugin] fakeai: ".Length..]).ToList();
        }
        Heard();   // the login reaches the plugin

        // The host says a vendor opened; its list is read, and RynthAi hears it.
        rig.VendorAnswer = Shop(null, 1234);
        rig.Desk.OnEvent(new HostEvent("commerce.vendor_opened", PluginValue.Map(("id", PluginValue.From((long)Vendor)))));
        Assert.Equal(new[] { "vendor open 0x80001000" }, Heard());
        Assert.Empty(Heard());
        // The list sent again after a trade: heard again, as the engine's hook calls it on each.
        rig.Desk.OnEvent(new HostEvent("commerce.vendor_changed", PluginValue.Map(("id", PluginValue.From((long)Vendor)))));
        Assert.Equal(new[] { "vendor open 0x80001000" }, Heard());
        // Another vendor in its place: the other opens and the first closes, delivered in the engine's order.
        rig.VendorAnswer = Shop(null, 1234, 0x80002000);
        rig.Desk.OnEvent(new HostEvent("commerce.vendor_opened", PluginValue.Map(("id", PluginValue.From(0x80002000L)))));
        Assert.Equal(new[] { "vendor open 0x80002000", "vendor close 0x80001000" }, Heard());
        rig.Desk.OnEvent(new HostEvent("commerce.vendor_closed", PluginValue.Map(("id", PluginValue.From(0x80002000L)))));
        Assert.Equal(new[] { "vendor close 0x80002000" }, Heard());
        // A close with none open says nothing.
        rig.Desk.OnEvent(new HostEvent("commerce.vendor_closed", PluginValue.Null));
        Assert.Empty(Heard());
    }

    /// <summary>
    /// RynthAi's buy and sale go to the host as act.request's vendor.buy and vendor.sell, and the status slot tells
    /// how each went: sent, then done when the host answers (accepted, timed out, or refused by the server); one
    /// the host refuses at the call, one for an item not on the list or while another waits is refused, never asked.
    /// </summary>
    [Fact]
    public void Rynthais_buy_and_sale_go_to_the_host_and_its_status_follows_them()
    {
        var rig = new Rig();
        Assert.Equal(new[] { "vendor buy -> 0" }, rig.Remote("vendor-buy", "0x80001001:2"));
        Assert.Equal("vendor status 1 Refused None buy True 0x00000000 rows 1 estimate 0 no vendor is open", rig.Remote("vendor")[^1]);

        rig.VendorAnswer = Shop(null, 1234);
        rig.Desk.OnEvent(new HostEvent("commerce.vendor_opened", PluginValue.Null));
        Assert.Equal(new[] { "vendor buy -> 2" }, rig.Remote("vendor-buy", "0x80001001:2,0x80001002:5"));
        var (action, args, done, _) = rig.Acts.Single();
        Assert.Equal("vendor.buy", action);
        Assert.Equal(new[] { (0x80001001L, 2L), (0x80001002L, 5L) },
            args["items"].AsList().Select(r => (r["id"].AsInt64(), r["count"].AsInt64())));
        Assert.Equal("vendor status 2 Sent None buy True 0x80001000 rows 2 estimate 11 Buying...", rig.Remote("vendor")[^1]);
        Assert.Contains("in flight True", rig.Remote("vendor")[1]);
        // One at a time.
        Assert.Equal(new[] { "vendor sell -> 0" }, rig.Remote("vendor-sell", "0x80001001"));
        Assert.EndsWith("a buy or a sale is already waiting for the vendor", rig.Remote("vendor")[^1]);
        done(true, "");
        Assert.Equal("vendor status 2 Done Accepted buy True 0x80001000 rows 2 estimate 11 Bought.", rig.Remote("vendor")[^1]);

        // A sale: what the vendor pays for the item's value, and a server's refusal.
        Assert.Equal(new[] { "vendor sell -> 4" }, rig.Remote("vendor-sell", "0x80001001"));
        (action, args, done, _) = rig.Acts[^1];
        Assert.Equal("vendor.sell", action);
        Assert.Equal(new[] { 0x80001001L }, args["ids"].AsList().Select(i => i.AsInt64()));
        done(false, "refused (0x0429)");
        Assert.Equal("vendor status 4 Done AnsweredNoRefresh buy False 0x80001000 rows 1 estimate 20 refused (0x0429)", rig.Remote("vendor")[^1]);

        // Timed out; refused by the host at the call; an item not on the vendor's list never asked.
        rig.Remote("vendor-buy", "0x80001002:1");
        rig.Acts[^1].Done(false, "timeout");
        Assert.Contains("Done TimedOut", rig.Remote("vendor")[^1]);
        rig.Remote("vendor-buy", "0x80001002:1");
        rig.Acts[^1].Refused("denied_by_world");
        Assert.Contains("Refused None buy True 0x80001000 rows 1 estimate 1 denied_by_world", rig.Remote("vendor")[^1]);
        int asked = rig.Acts.Count;
        Assert.Equal(new[] { "vendor buy -> 0" }, rig.Remote("vendor-buy", "0x80009999:1"));
        Assert.Equal(asked, rig.Acts.Count);
        Assert.EndsWith("0x80009999 is not on the vendor's list", rig.Remote("vendor")[^1]);
    }

    /// <summary>
    /// RynthAi's trade slots read the trade as the server's trade events tell it (who with, each side's items,
    /// each acceptance, the failures and how it closed), and its trade actions are the contract's trade actions.
    /// </summary>
    [Fact]
    public void Rynthais_trade_slots_read_the_servers_trade_events_and_ask_for_the_contracts_actions()
    {
        var rig = new Rig();
        Assert.StartsWith("trade open False you False partner False watching True actions True gen 0 seq 0", rig.Remote("trade")[1]);

        uint me = rig.Fx.Me;
        rig.Event(0x01FD, w => w.U32(Partner).U32(me).F64(1.0));
        rig.Event(0x0200, w => w.U32(0x80000061).U32(1).U32(0));
        rig.Event(0x0200, w => w.U32(0x80000077).U32(2).U32(0));
        rig.Event(0x0202, w => w.U32(Partner));
        var said = rig.Remote("trade");
        Assert.Equal("trade open True you False partner True watching True actions True gen 1 seq 4 with 0x50000AB1 by 0x50000AB1 items 1/1 last 0x0202 failures 0 0x00000000 0x0 closed 0", said[1]);
        Assert.Equal("trade mine 0x80000061 theirs 0x80000077", said[2]);
        // A failure takes the item back off the player's side; a close ends it.
        rig.Event(0x0207, w => w.U32(0x80000061).U32(0x0429));
        rig.Event(0x01FF, w => w.U32(0x51));
        Assert.Equal("trade open False you False partner False watching True actions True gen 1 seq 6 with 0x00000000 by 0x00000000 items 0/0 last 0x01FF failures 1 0x80000061 0x429 closed 81", rig.Remote("trade")[1]);

        int before = rig.Fx.Requests.Requests.Count;
        foreach (var (cmd, arg) in new[] { ("trade-open", "0x50000AB1"), ("trade-add", "0x80000061"), ("trade-accept", ""),
                     ("trade-decline", ""), ("trade-reset", ""), ("trade-close", "") })
            Assert.Equal(new[] { cmd.Replace('-', ' ') + " -> True" }, rig.Remote(cmd, arg));
        var calls = rig.Fx.Requests.Requests.Skip(before).Select(ContractActions.Map).Select(m => m.Calls.Single()).ToList();
        Assert.All(calls, c => Assert.Equal("act.request", c.Op));
        Assert.Equal(new[] { "trade.open", "trade.add", "trade.accept", "trade.decline", "trade.reset", "trade.close" },
            calls.Select(c => c.Args.GetString("action")));
        Assert.Equal(Partner, (uint)calls[0].Args["args"]["id"].AsInt64());
        Assert.Equal(0x80000061u, (uint)calls[1].Args["args"]["id"].AsInt64());
    }
}
