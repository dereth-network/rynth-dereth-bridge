// A side pack's items in their slot order (the plugin table's GetContainerOrder, slot kind 0): the server lists each
// side pack's contents at login (ViewContents), and the host keeps that list with the moves since, as it keeps the
// main pack's. RynthSort puts the items in each pack in order only when it knows the pack's order.

using RynthCore.Headless.Host;
using RynthCore.Headless.Net;
using RynthCore.Headless.World;
using RynthCore.PluginSdk;
using Xunit;

namespace RynthSidecar.Tests;

public unsafe class ContainerOrderTests
{
    private static uint _sequence = 20_000;

    /// <summary>The server's PutObjInContainer (game event 0x0022): <paramref name="item"/> into <paramref name="container"/> at <paramref name="slot"/>.</summary>
    private static byte[] Put(uint player, uint item, uint container, uint slot) =>
        new WireWriter(48).U32(0xF7B0).U32(player).U32(_sequence++).U32(0x0022)
            .U32(item).U32(container).U32(slot).U32(0).ToArray();

    private static List<uint>? Order(RynthCoreApiNative* api, uint container)
    {
        uint* ids = stackalloc uint[256];
        int n = ((delegate* unmanaged[Cdecl]<uint, int, uint*, int, int>)api->GetContainerOrderFn)(container, 0, ids, 256);
        if (n < 0) return null;
        var list = new List<uint>(n);
        for (int i = 0; i < Math.Min(n, 256); i++) list.Add(ids[i]);
        return list;
    }

    [Fact]
    public void A_side_packs_order_is_known_from_login_and_follows_the_moves()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        using HostContext.Scope scope = ctx.Enter();
        RynthCoreApiNative* api = HostApi.Build();
        uint me = fx.Me;

        WorldObject pack = fx.Carried.First(o => o.ContainerId == me && o.IsContainer);
        List<uint>? listed = Order(api, pack.Id);
        Assert.NotNull(listed);
        Assert.Equal(fx.World.Objects.Values.Where(o => o.ContainerId == pack.Id).Select(o => o.Id).OrderBy(i => i),
            listed!.OrderBy(i => i));

        // An item from the main pack goes into the side pack's first slot, then a second in front of it.
        var main = fx.Carried.Where(o => o.ContainerId == me && !o.IsContainer && o.WielderId == 0).Take(2).ToList();
        fx.Fed.Received(Put(me, main[0].Id, pack.Id, 0));
        fx.Fed.Received(Put(me, main[1].Id, pack.Id, 0));
        List<uint> after = Order(api, pack.Id)!;
        Assert.Equal(listed.Count + 2, after.Count);
        Assert.Equal(main[1].Id, after[0]);
        Assert.Equal(main[0].Id, after[1]);
        Assert.DoesNotContain(main[0].Id, Order(api, me)!);

        // Back to the main pack: out of the side pack's list.
        fx.Fed.Received(Put(me, main[0].Id, me, 0));
        Assert.DoesNotContain(main[0].Id, Order(api, pack.Id)!);
        Assert.Equal(main[0].Id, Order(api, me)![0]);
    }

    [Fact]
    public void A_container_whose_contents_were_never_listed_has_no_order()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        using HostContext.Scope scope = ctx.Enter();
        RynthCoreApiNative* api = HostApi.Build();
        Assert.Null(Order(api, fx.Usable.Id));
    }
}
