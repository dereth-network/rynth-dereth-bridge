// RynthAi's screen slots in the sidecar (GetViewportSize, WorldToScreen, GetRadarRect), called through the stand-in
// RynthAi (bridge/tests/fakeai) as RynthAi makes them: read from the frame facts a host that draws a window fills
// (its size, the camera, the radar), which the sidecar's link reads into the fed session's window.

using System.Runtime.InteropServices;
using RemotePlugin.Sdk;
using RynthCore.Headless.Host;
using RynthCore.Headless.Session;
using Xunit;

namespace RynthSidecar.Tests;

public class ScreenTests
{
    /// <summary>
    /// A camera at (100, 100, 10) of the player's landblock looking north, with a projection whose depth is the
    /// distance ahead: a point 20 m north and 10 m east lands halfway between the middle and the right edge.
    /// </summary>
    private static PluginValue Camera(int x, int width) => PluginValue.Map(
        ("view", Numbers(1, 0, 0, -100, 0, 0, 1, -10, 0, 1, 0, -100, 0, 0, 0, 1)),
        ("projection", Numbers(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0)),
        ("viewport", PluginValue.Map(("x", PluginValue.From((long)x)), ("y", PluginValue.From(0L)),
            ("width", PluginValue.From((long)width)), ("height", PluginValue.From(600L)))));

    private static PluginValue Numbers(params double[] n) => PluginValue.List(n.Select(PluginValue.From));

    private static PluginValue Window => PluginValue.Map(("foreground", PluginValue.True), ("minimized", PluginValue.False),
        ("width", PluginValue.From(800L)), ("height", PluginValue.From(600L)));

    private static PluginValue Radar => PluginValue.Map(("x", PluginValue.From(650L)), ("y", PluginValue.From(20L)),
        ("width", PluginValue.From(120L)), ("height", PluginValue.From(120L)));

    /// <summary>The window, the camera and the radar a frame's facts tell are read into the fed session's window.</summary>
    [Fact]
    public void A_hosts_window_camera_and_radar_are_read_from_the_frame_facts()
    {
        var s = MirrorLink.ReadScreen(PluginValue.Map(("window", Window), ("camera", Camera(100, 700)), ("radar", Radar)))!;
        Assert.Equal((800, 600), (s.Width, s.Height));
        Assert.Equal(new RadarBox(650, 20, 120, 120), s.Radar);
        Assert.Equal((100, 0, 700, 600), (s.Camera!.X, s.Camera.Y, s.Camera.Width, s.Camera.Height));
        Assert.True(s.Camera.Project(110, 120, 10, out float sx, out float sy));
        Assert.Equal((625f, 300f), (sx, sy));
        Assert.False(s.Camera.Project(100, 90, 10, out _, out _), "behind the camera");
        // A host that draws no window tells none; one with no world drawn or no radar shown, none of those.
        Assert.Null(MirrorLink.ReadScreen(PluginValue.Map(("selection", PluginValue.Null))));
        var bare = MirrorLink.ReadScreen(PluginValue.Map(("window", Window), ("camera", PluginValue.Null), ("radar", PluginValue.Null)))!;
        Assert.Null(bare.Camera);
        Assert.Null(bare.Radar);
    }

    /// <summary>
    /// RynthAi's GetViewportSize, WorldToScreen and GetRadarRect read the window the frame facts last told: the
    /// world's part of the window, a point of the player's landblock through the camera (none behind it), and the
    /// radar; before any window is told, each answers that it can't.
    /// </summary>
    [Fact]
    public void Rynthais_screen_slots_read_the_window_the_frame_facts_tell()
    {
        var fx = new Fixture().FeedAll();
        var logged = new List<string>();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null) { LogSink = logged.Add };
        var plugins = BridgeTable.Host(ctx, fx.Fed, out _);
        string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), Path.Combine(dir, "fakeai.dll"));
        Assert.True(plugins.Load(Path.Combine(dir, "fakeai.dll")));
        List<string> Screen(string at)
        {
            int before = logged.Count;
            using (ctx.Enter())
            {
                IntPtr command = plugins.FindExport("RynthAi", "RynthPluginApplyRemoteCommand");
                IntPtr a = Marshal.StringToHGlobalAnsi("screen"), v = Marshal.StringToHGlobalAnsi(at);
                unsafe { ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)command)(a, v); }
                Marshal.FreeHGlobal(a);
                Marshal.FreeHGlobal(v);
            }
            return logged.Skip(before).Where(l => l.StartsWith("[Plugin] fakeai: ", StringComparison.Ordinal))
                .Select(l => l["[Plugin] fakeai: ".Length..]).ToList();
        }

        Assert.Equal(new[] { "screen True True True", "no viewport", "behind the camera", "no radar" }, Screen("110 120 10"));

        fx.Fed.Facts(new FrameFacts(null, null, null, null,
            MirrorLink.ReadScreen(PluginValue.Map(("window", Window), ("camera", Camera(100, 700)), ("radar", Radar)))));
        Assert.Equal(new[] { "screen True True True", "viewport 700x600", "on screen at 625.0 300.0", "radar 650 20 770 140" },
            Screen("110 120 10"));
        Assert.Equal("behind the camera", Screen("100 90 10")[2]);

        // A frame with no world drawn: the window's own size, and nothing projects.
        fx.Fed.Facts(new FrameFacts(null, null, null, null,
            MirrorLink.ReadScreen(PluginValue.Map(("window", Window), ("camera", PluginValue.Null), ("radar", PluginValue.Null)))));
        Assert.Equal(new[] { "screen True True True", "viewport 800x600", "behind the camera", "no radar" }, Screen("110 120 10"));
    }
}
