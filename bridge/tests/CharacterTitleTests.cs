// The titles the character holds (the plugin table's GetCharacterTitles): the server's title table at login (game
// event 0x0029) and each title it adds or puts on display after (0x002B). RynthOracle's Titles tab shows them.

using RynthCore.Headless.Host;
using RynthCore.Headless.Net;
using RynthCore.PluginSdk;
using Xunit;

namespace RynthSidecar.Tests;

public unsafe class CharacterTitleTests
{
    private static uint _sequence = 30_000;

    private static byte[] Event(uint player, uint type, params uint[] words)
    {
        WireWriter w = new WireWriter(64).U32(0xF7B0).U32(player).U32(_sequence++).U32(type);
        foreach (uint x in words) w.U32(x);
        return w.ToArray();
    }

    private static (int Count, uint Current, uint[] Ids) Titles(RynthCoreApiNative* api)
    {
        uint* ids = stackalloc uint[16];
        uint current = 0;
        int n = ((delegate* unmanaged[Cdecl]<uint*, int, uint*, int>)api->GetCharacterTitlesFn)(ids, 16, &current);
        var list = new uint[Math.Max(0, Math.Min(n, 16))];
        for (int i = 0; i < list.Length; i++) list[i] = ids[i];
        return (n, current, list);
    }

    [Fact]
    public void The_title_table_and_each_title_after_it_are_the_characters_titles()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        using HostContext.Scope scope = ctx.Enter();
        fx.Fed.Host = ctx;
        var bridge = new BridgeTable();
        _ = new HostSlots(fx.Fed, ctx, bridge);
        RynthCoreApiNative* api = bridge.Api;
        uint me = fx.Me;

        // The table: version 1, title 5 on display, titles 5 and 9 held.
        fx.Fed.Received(Event(me, 0x0029, 1, 5, 2, 5, 9));
        var table = Titles(api);
        Assert.Equal(2, table.Count);
        Assert.Equal(5u, table.Current);
        Assert.Equal(new uint[] { 5, 9 }, table.Ids);

        // A new title, put on display; then one only added.
        fx.Fed.Received(Event(me, 0x002B, 12, 1));
        fx.Fed.Received(Event(me, 0x002B, 30, 0));
        var after = Titles(api);
        Assert.Equal(4, after.Count);
        Assert.Equal(12u, after.Current);
        Assert.Equal(new uint[] { 5, 9, 12, 30 }, after.Ids);
    }
}
