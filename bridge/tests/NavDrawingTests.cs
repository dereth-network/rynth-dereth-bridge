// RynthAi's Nav3D slots in the sidecar (Nav3DClear, Nav3DAddLine, Nav3DAddRing, Nav3DAddRingEx, Nav3DAddTriangle),
// called through the stand-in RynthAi (bridge/tests/fakeai) on its tick as RynthAi makes them: RynthCore's host
// keeps one frame for the plugins, cleared before their tick, and the sidecar commits it after their tick and carries
// it to the host as the contract's batch of world drawing (overlay.batch), when it changed.

using System.Runtime.InteropServices;
using RemotePlugin.Sdk;
using RynthCore.Headless.Host;
using Xunit;

namespace RynthSidecar.Tests;

public class NavDrawingTests
{
    [Fact]
    public void Rynthais_world_drawing_reaches_the_host_as_one_batch_when_it_changes()
    {
        var fx = new Fixture().FeedAll();
        var logged = new List<string>();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null) { LogSink = logged.Add };
        var plugins = BridgeTable.Host(ctx, fx.Fed, out _);
        string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), Path.Combine(dir, "fakeai.dll"));
        Assert.True(plugins.Load(Path.Combine(dir, "fakeai.dll")));
        plugins.LoginComplete();
        void Remote(string value)
        {
            using (ctx.Enter())
            {
                IntPtr command = plugins.FindExport("RynthAi", "RynthPluginApplyRemoteCommand");
                IntPtr a = Marshal.StringToHGlobalAnsi("nav3d"), v = Marshal.StringToHGlobalAnsi(value);
                unsafe { ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)command)(a, v); }
                Marshal.FreeHGlobal(a);
                Marshal.FreeHGlobal(v);
            }
        }
        var sent = new List<PluginValue>();
        var drawing = new NavDrawing((op, args, then) =>
        {
            Assert.Equal("overlay.batch", op);
            sent.Add(args["batch"]);
            then(CallResult.Ok(PluginValue.Null));
        });
        void Frame()
        {
            plugins.Tick();
            drawing.Send(ctx);
        }

        Remote("draw");
        Assert.Contains("[Plugin] fakeai: nav3d True True True", logged);
        Frame();
        var batch = Assert.Single(sent);
        Assert.Equal((1, 2, 1), (batch["lines"].AsList().Count, batch["rings"].AsList().Count, batch["triangles"].AsList().Count));

        // The engine's D3D order (X east, Y up, Z north) as the landblock's x, y and z; a thickness either side
        // as a whole width; a line's low wall; the colours as they are.
        var line = Assert.Single(batch["lines"].AsList());
        Assert.Equal((90.0, 100.0, 12.0), (line["from"]["x"].AsDouble(), line["from"]["y"].AsDouble(), line["from"]["z"].AsDouble()));
        Assert.Equal(100.0, line["to"]["x"].AsDouble());
        Assert.Equal((0.5, 0.15f, 0xC0FFD700L), (line["width"].AsDouble(), (float)line["height"].AsDouble(), line["color"].AsInt64()));
        var rings = batch["rings"].AsList();
        Assert.Equal((95.0, 105.0, 12.0), (rings[0]["at"]["x"].AsDouble(), rings[0]["at"]["y"].AsDouble(), rings[0]["at"]["z"].AsDouble()));
        Assert.Equal((3.0, 0.5, 0x80FF0000L), (rings[0]["radius"].AsDouble(), rings[0]["height"].AsDouble(), rings[0]["color"].AsInt64()));
        Assert.Equal((30.0, 4.0), (rings[1]["radius"].AsDouble(), rings[1]["height"].AsDouble()));
        Assert.Equal(0.1, rings[1]["width"].AsDouble(), 5);
        var tri = Assert.Single(batch["triangles"].AsList());
        Assert.Equal(new[] { 90.0, 92.0, 90.0 }, tri["points"].AsList().Select(p => p["x"].AsDouble()));
        Assert.Equal(new[] { 100.0, 100.0, 102.0 }, tri["points"].AsList().Select(p => p["y"].AsDouble()));
        Assert.Equal(0x400000FFL, tri["color"].AsInt64());

        // The same frame again is not sent again.
        Frame();
        Assert.Single(sent);

        // A plugin's own clear empties the frame: none is drawn, and nothing more is sent while it stays so.
        Remote("clear");
        Frame();
        Assert.Equal(2, sent.Count);
        Assert.Equal(ValueKind.Null, sent[1].Kind);
        Remote("");
        Frame();
        Assert.Equal(2, sent.Count);
    }
}
