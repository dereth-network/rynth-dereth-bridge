// The sidecar's cast slot (HostSlots, the plugins' CastSpell): a plugin's cast waits in one slot, held while the world
// source's body still plays a motion and dropped once it has waited 3 s; one asked for on the plugins' tick
// with nothing to wait for goes in that tick, one asked for between ticks on the next. This is RynthCore's
// own engine behavior (AcMainThreadQueue's cast slot, drained at the first game tick after the plugins'
// pump queued it), not the client's: the client sends a cast at once.
// Every clock here is the fixture's (the session's NowMs); the ticks are the host's own.

using System.Runtime.InteropServices;
using RynthCore.Headless.Host;
using Xunit;

namespace RynthSidecar.Tests;

public class CastSlotTests
{
    /// <summary>The login, in the world, with a host over it and its log kept; no request yet.</summary>
    private static (Fixture Fx, HostSlots Ctx, List<string> Log) InWorld()
    {
        var fx = new Fixture().FeedAll();
        var log = new List<string>();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null) { LogSink = log.Add };
        BridgeTable.Host(ctx, fx.Fed, out HostSlots slots);
        fx.Requests.Requests.Clear();
        return (fx, slots, log);
    }

    private static int CastsSent(Fixture fx) => fx.Requests.Requests.Count(r => r.Op == "Cast");

    /// <summary>One host tick, <paramref name="ms"/> after the last.</summary>
    private static void Tick(Fixture fx, HostSlots ctx, long ms = 33)
    {
        fx.Now += ms;
        ctx.DrainCast();
    }

    /// <summary>
    /// The login with the stand-in RynthAi (bridge/tests/fakeai) loaded over it and logged in, as the
    /// sidecar runs it: each <c>Frame</c> is one host tick through the bridge (the slot's drain, the plugins'
    /// tick, the drain after it), <paramref name="ms"/> after the last; <c>CastOnTick</c> has the plugin ask
    /// for a cast on its next tick.
    /// </summary>
    private static (Fixture Fx, HostSlots Ctx, List<string> Log, Action<long> Frame, Action<uint, int> CastOnTick) WithPlugin()
    {
        var fx = new Fixture().FeedAll();
        var log = new List<string>();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null) { LogSink = log.Add };
        var plugins = BridgeTable.Host(ctx, fx.Fed, out HostSlots slots);
        string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), Path.Combine(dir, "fakeai.dll"));
        Assert.True(plugins.Load(Path.Combine(dir, "fakeai.dll")));
        var bridge = new HostBridge(ctx, plugins);
        bridge.Tick();   // the login reaches the plugin
        fx.Requests.Requests.Clear();
        void Frame(long ms)
        {
            fx.Now += ms;
            slots.DrainCast();
            bridge.Tick();
            slots.DrainCast();
        }
        void CastOnTick(uint target, int spell)
        {
            using (ctx.Enter())
            {
                IntPtr command = plugins.FindExport("RynthAi", "RynthPluginApplyRemoteCommand");
                IntPtr a = Marshal.StringToHGlobalAnsi("cast"), v = Marshal.StringToHGlobalAnsi($"{target}|{spell}");
                unsafe { ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)command)(a, v); }
                Marshal.FreeHGlobal(a);
                Marshal.FreeHGlobal(v);
            }
        }
        return (fx, slots, log, Frame, CastOnTick);
    }

    [Fact]
    public void A_cast_a_plugin_asks_for_on_its_tick_with_the_body_still_goes_in_that_tick()
    {
        var (fx, ctx, log, frame, castOnTick) = WithPlugin();
        fx.Fed.Animating = false;
        castOnTick(0, 2);
        Assert.Equal(0, CastsSent(fx));
        frame(33);
        // Asked for on this tick and sent on it: no tick between the plugin's decision and the request.
        Assert.Contains("[Plugin] fakeai: cast 2 -> True", log);
        var cast = Assert.Single(fx.Requests.Requests, r => r.Op == "Cast");
        Assert.Equal(2u, cast.U32("spell"));
        Assert.False(ctx.CastPending);
        Assert.Equal(1, ctx.CastBusy);
    }

    [Fact]
    public void A_cast_a_plugin_asks_for_on_its_tick_while_the_body_plays_a_motion_waits_for_it_to_end()
    {
        var (fx, ctx, log, frame, castOnTick) = WithPlugin();
        fx.Fed.Animating = true;
        castOnTick(0, 2);
        frame(33);
        Assert.Contains("[Plugin] fakeai: cast 2 -> True", log);
        // The drain after the plugins' tick holds it as the one before does.
        Assert.Equal(0, CastsSent(fx));
        Assert.True(ctx.CastPending);
        frame(33);
        Assert.Equal(0, CastsSent(fx));

        fx.Fed.Animating = false;
        frame(33);
        Assert.Equal(1, CastsSent(fx));
        Assert.False(ctx.CastPending);
    }

    [Fact]
    public void A_cast_asked_while_the_body_plays_a_motion_goes_on_the_first_tick_after_it_ends()
    {
        var (fx, ctx, _) = InWorld();
        fx.Fed.Animating = true;
        Assert.True(ctx.QueueCast(0, 2));
        for (int i = 0; i < 6; i++)
            Tick(fx, ctx);
        Assert.Equal(0, CastsSent(fx));
        Assert.True(ctx.CastPending);
        // A second cast while one waits is refused, and nothing changes.
        Assert.False(ctx.QueueCast(0, 3));

        fx.Fed.Animating = false;
        Tick(fx, ctx);
        var cast = Assert.Single(fx.Requests.Requests, r => r.Op == "Cast");
        Assert.Equal(2u, cast.U32("spell"));
        Assert.False(ctx.CastPending);
        Assert.Equal(1, ctx.CastBusy);
    }

    [Fact]
    public void A_cast_held_past_three_seconds_is_dropped_and_noted()
    {
        var (fx, ctx, log) = InWorld();
        fx.Fed.Animating = true;
        Assert.True(ctx.QueueCast(0, 2));
        // Ticks a tenth of a second apart, the body never still: the cast is dropped after 3 s.
        int ticks = 0;
        while (ctx.CastPending && ticks < 40)
        {
            Tick(fx, ctx, 100);
            ticks++;
        }
        Assert.False(ctx.CastPending);
        Assert.Equal(31, ticks);
        Assert.Equal(1, ctx.CastDeferDropCount);
        Assert.Contains(log, l => l.StartsWith("[act] dropped CastSpell(2) behind a gesture", StringComparison.Ordinal));

        // Nothing goes once the body is still: the cast is gone.
        fx.Fed.Animating = false;
        Tick(fx, ctx);
        Assert.Equal(0, CastsSent(fx));
    }

    [Fact]
    public void A_cast_held_is_kept_until_it_has_waited_three_seconds()
    {
        var (fx, ctx, _) = InWorld();
        fx.Fed.Animating = true;
        long asked = fx.Now;
        Assert.True(ctx.QueueCast(0, 2));
        Tick(fx, ctx, HostSlots.CastDeferMaxMs);
        Assert.True(ctx.CastPending);
        Assert.Equal(asked + HostSlots.CastDeferMaxMs, fx.Now);
        Tick(fx, ctx, 1);
        Assert.False(ctx.CastPending);
        Assert.Equal(0, CastsSent(fx));
    }

    /// <summary>Asked for between ticks (not on the plugins' tick): the next tick's drain sends it, as the engine's
    /// next game tick does.</summary>
    [Fact]
    public void A_cast_asked_while_the_body_is_still_goes_on_the_next_tick()
    {
        var (fx, ctx, _) = InWorld();
        fx.Fed.Animating = false;
        Assert.True(ctx.QueueCast(0, 2));
        Assert.Equal(0, CastsSent(fx));
        Tick(fx, ctx);
        Assert.Equal(1, CastsSent(fx));
    }
}
