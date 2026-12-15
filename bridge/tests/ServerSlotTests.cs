// RynthAi's last slots in the sidecar, called through the stand-in RynthAi (bridge/tests/fakeai) as RynthAi makes
// them, through RynthCoreHost: a monster's health as the server last sent it, the server messages it asks for, the
// server list (none known here), VTank (none here), and the salvage panel as the one request its Salvage button sends.

using System.Runtime.InteropServices;
using RynthCore.Headless.Host;
using RynthCore.Headless.Net;
using Xunit;

namespace RynthSidecar.Tests;

public class ServerSlotTests
{
    /// <summary>The headless host over the login with the stand-in RynthAi loaded, logged in.</summary>
    private sealed class Rig
    {
        public readonly Fixture Fx = new Fixture().FeedAll();
        public readonly List<string> Logged = new();
        public readonly HostContext Context;
        public readonly PluginHost Plugins;

        public Rig()
        {
            Context = new HostContext(Fx.Fed, "rynthbot", null, null) { LogSink = Logged.Add };
            Plugins = new PluginHost(Context);
            string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
            string dll = Path.Combine(dir, "fakeai.dll");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), dll);
            Assert.True(Plugins.Load(dll));
            Plugins.LoginComplete();
            Plugins.Tick();
        }

        /// <summary>The lines the stand-in logged since <paramref name="from"/>.</summary>
        public List<string> Said(int from = 0) =>
            Logged.Skip(from).Where(l => l.StartsWith("[Plugin] fakeai: ", StringComparison.Ordinal))
                .Select(l => l["[Plugin] fakeai: ".Length..]).ToList();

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
            return Said(before);
        }

        /// <summary>A game event to the player, in its envelope.</summary>
        public void Event(uint type, Action<WireWriter> body)
        {
            var w = new WireWriter(64).U32(0xF7B0).U32(Fx.Me).U32(9999).U32(type);
            body(w);
            Fx.Fed.Received(w.ToArray());
        }
    }

    [Fact]
    public void A_monster_health_is_the_servers_last_reading_with_its_age_on_the_sources_clock()
    {
        var rig = new Rig();
        uint creature = rig.Fx.Creature.Id;
        string id = creature.ToString("X8");
        Assert.Equal(new[] { "monster health True False -1 4294967295" }, rig.Remote("monster-health", id));
        rig.Event(0x01C0, w => w.U32(creature).F32(0.5f));
        rig.Fx.Now += 250;
        Assert.Equal(new[] { "monster health True True 0.5 250" }, rig.Remote("monster-health", id));
        rig.Event(0x01C0, w => w.U32(creature).F32(0.25f));
        Assert.Equal(new[] { "monster health True True 0.25 0" }, rig.Remote("monster-health", id));
    }

    [Fact]
    public void Only_the_server_messages_a_plugin_asked_for_reach_it_after_the_opcode_in_their_envelope()
    {
        var rig = new Rig();
        Assert.Contains("server messages -> 1", rig.Said());
        int before = rig.Logged.Count;
        rig.Event(0x02EB, w => w.String16L("The door is locked!"));
        rig.Fx.Fed.Received(SlotTests.ConfirmationRequest(rig.Fx.Me, 3, 0x1234, "Continue?"));
        rig.Plugins.Tick();
        Assert.Equal(new[] { "server message 0xF7B0 event 0x02EB The door is locked!" }, rig.Said(before));
    }

    [Fact]
    public void The_server_list_names_the_world_and_no_server_is_active()
    {
        var rig = new Rig();
        string world = rig.Fx.Fed.WorldName;
        Assert.NotEqual("", world);
        Assert.Equal(
            new[] { $$"""server state True {"schema":1,"revision":1,"host":"","world":"{{world}}","pick":"auto","active":"","activeName":"","activePlugin":"","servers":[]}""" },
            rig.Remote("server-state"));
    }

    [Fact]
    public void There_is_no_VTank_here()
    {
        Assert.Equal(new[] { "vtank True True False False 0" }, new Rig().Remote("vtank"));
    }

    [Fact]
    public void The_salvage_panels_button_sends_the_salvage_request_for_its_tool_and_items()
    {
        var rig = new Rig();
        uint me = rig.Fx.Me;
        var carried = rig.Fx.Carried.Where(o => o.ContainerId == me && !o.IsContainer).ToList();
        var ust = carried.First(o => o.WeenieClassId == 20646);
        var items = carried.Where(o => o.Id != ust.Id).Take(2).ToList();
        string x(uint v) => v.ToString("X8");

        Assert.Equal(new[] { "salvage execute False" }, rig.Remote("salvage-execute"));
        Assert.Equal(new[] { "salvage panel True open False" }, rig.Remote("salvage-open", x(items[0].Id)));
        Assert.Equal(new[] { "salvage panel True open True" }, rig.Remote("salvage-open", x(ust.Id)));
        Assert.Equal(new[] { "salvage add True" }, rig.Remote("salvage-add", x(items[0].Id)));
        Assert.Equal(new[] { "salvage add False" }, rig.Remote("salvage-add", x(items[0].Id)));
        Assert.Equal(new[] { "salvage add False" }, rig.Remote("salvage-add", x(ust.Id)));
        Assert.Equal(new[] { "salvage add True" }, rig.Remote("salvage-add", x(items[1].Id)));
        int requests = rig.Fx.Requests.Requests.Count;
        Assert.Equal(new[] { "salvage execute True" }, rig.Remote("salvage-execute"));
        WorldRequest sent = Assert.Single(rig.Fx.Requests.Requests.Skip(requests));
        Assert.Equal("Salvage", sent.Op);
        Assert.Equal(ust.Id, sent.U32("tool"));
        Assert.Equal(new[] { items[0].Id, items[1].Id }, (uint[])sent["items"]!);
        // The items leave the panel; the tool stays.
        Assert.Equal(new[] { "salvage execute False" }, rig.Remote("salvage-execute"));
        Assert.Equal(ust.Id, rig.Context.SalvagePanel.Tool);
    }

    [Fact]
    public void Using_a_salvage_tool_opens_the_panel_with_it_and_asks_the_server_nothing()
    {
        var rig = new Rig();
        uint me = rig.Fx.Me;
        var ust = rig.Fx.Carried.First(o => o.ContainerId == me && o.WeenieClassId == 20646);
        int requests = rig.Fx.Requests.Requests.Count;
        using (rig.Context.Enter())
            Assert.True(rig.Context.ActUse(ust.Id));
        Assert.Equal(requests, rig.Fx.Requests.Requests.Count);
        Assert.Equal((ust.Id, 0), (rig.Context.SalvagePanel.Tool, rig.Context.SalvagePanel.Items.Count));
    }
}

