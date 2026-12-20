// RynthAi's vendor and trade slots in the sidecar: RynthCore's own, read from the server's messages in the client's
// stream, called through the stand-in RynthAi (bridge/tests/fakeai) as RynthAi makes them; what they send read back
// into the contract's vendor and trade actions. And the faces' vendor, read from the host's vendor.info.

using System.Runtime.InteropServices;
using RemotePlugin.Sdk;
using RynthCore.Headless.Host;
using RynthCore.Headless.Net;
using Xunit;

namespace RynthSidecar.Tests;

public class CommerceTests
{
    private const uint Vendor = 0x80001000, Bread = 0x80001001, Taper = 0x80001002, Partner = 0x50000AB1;

    /// <summary>The headless host over the login, the stand-in RynthAi loaded.</summary>
    private sealed class Rig
    {
        public readonly Fixture Fx = new Fixture().FeedAll();
        public readonly List<string> Logged = new();
        public readonly HostContext Context;
        public readonly PluginHost Plugins;

        public Rig()
        {
            Context = new HostContext(Fx.Fed, "rynthbot", null, null) { LogSink = Logged.Add };
            Plugins = BridgeTable.Host(Context, Fx.Fed, out _);
            string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
            string dll = Path.Combine(dir, "fakeai.dll");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), dll);
            Assert.True(Plugins.Load(dll));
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
    /// RynthAi hears a vendor open as the engine tells it (its OnVendorOpen, which AutoVendor and /ub vendor wait for)
    /// from the server's own ApproachVendor in the client's stream: RynthCore's host reads it.
    /// </summary>
    [Fact]
    public void Rynthai_hears_a_vendor_the_server_opens_through_the_client()
    {
        var rig = new Rig();
        var bridge = new HostBridge(rig.Context, rig.Plugins);
        List<string> Heard()
        {
            int before = rig.Logged.Count;
            bridge.Tick();
            return rig.Logged.Skip(before).Where(l => l.StartsWith("[Plugin] fakeai: vendor ", StringComparison.Ordinal))
                .Select(l => l["[Plugin] fakeai: ".Length..]).ToList();
        }
        Heard();   // the login reaches the plugin
        // ApproachVendor: the vendor, what it buys, its rates, no currency of its own, one row (bread, no description).
        rig.Event(0x0062, w => w.U32(Vendor).U32(0x20).I32(10).I32(0).I32(0).F32(0.5f).F32(1.5f).U32(0).I32(0)
            .U16(0).U16(0).U32(1).U32(5).U32(Bread));
        Assert.Equal(new[] { "vendor open 0x80001000" }, Heard());
    }

    /// <summary>
    /// A buy and a sale RynthCore's host sends (its own vendor's game actions) are read back into the contract's
    /// vendor.buy, each row with its count, and vendor.sell, each item whole.
    /// </summary>
    [Fact]
    public void A_buy_and_a_sale_the_host_sends_are_the_contracts_vendor_actions()
    {
        byte[] buy = VendorWire.BuyPayload(Vendor, new[] { Bread, Taper }, new[] { 2, 5 }, 0);
        var call = ContractActions.Map(Requests.Read(VendorWire.Buy, buy, out _)!).Calls.Single();
        Assert.Equal(("act.request", "vendor.buy"), (call.Op, call.Args.GetString("action")));
        Assert.Equal(new[] { ((long)Bread, 2L), ((long)Taper, 5L) },
            call.Args["args"]["items"].AsList().Select(r => (r["id"].AsInt64(), r["count"].AsInt64())));

        byte[] sell = VendorWire.SellPayload(Vendor, new[] { Bread }, new[] { 3 });
        call = ContractActions.Map(Requests.Read(VendorWire.Sell, sell, out _)!).Calls.Single();
        Assert.Equal("vendor.sell", call.Args.GetString("action"));
        Assert.Equal(new[] { (long)Bread }, call.Args["args"]["ids"].AsList().Select(i => i.AsInt64()));
        // A payload cut short is no request, and says so.
        Assert.Null(Requests.Read(VendorWire.Buy, buy.AsSpan(0, 10), out string? why));
        Assert.Contains("too short", why);
    }

    /// <summary>The faces' buy box reads the vendor the host's vendor.info names, again on each change, none once it closes.</summary>
    [Fact]
    public void The_faces_vendor_is_the_one_the_hosts_vendor_info_names()
    {
        var calls = new List<string>();
        PluginValue answer = PluginValue.Null;
        var desk = new VendorDesk((op, args, then) =>
        {
            calls.Add(op == "events.subscribe" ? args.GetString("event")! : op);
            then(CallResult.Ok(op == "vendor.info" ? answer : PluginValue.Null));
        });
        desk.OnFrame();
        Assert.Contains("commerce.vendor_opened", calls);
        Assert.Null(desk.Answer);
        answer = Shop(null, 1234);
        desk.OnEvent(new HostEvent("commerce.vendor_opened", PluginValue.Null));
        Assert.Equal(Vendor, (uint)desk.Answer!["id"].AsInt64());
        answer = Shop(null, 7, 0x80002000);
        desk.OnEvent(new HostEvent("commerce.vendor_changed", PluginValue.Null));
        Assert.Equal(0x80002000u, (uint)desk.Answer!["id"].AsInt64());
        desk.OnEvent(new HostEvent("commerce.vendor_closed", PluginValue.Null));
        Assert.Null(desk.Answer);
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
