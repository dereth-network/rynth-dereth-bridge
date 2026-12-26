// The plugins' windows (PluginWindows): a plugin loaded through RynthCore's host gets the bridge's
// ImGui context, its own window and a surface hosted in a frameless window go to the host as
// ui.immediate windows, a press on the surface's button reaches the plugin, and the calls made
// before the link has a host wait for it, in order. The plugin is the stand-in drawer/, copied
// alone into a folder of its own, so it draws with the sidecar's own ImGui.NET.

using System.Runtime.InteropServices;
using RemotePlugin.ImGui;
using RemotePlugin.Sdk;
using RynthCore.Headless.Host;
using Xunit;

namespace RynthSidecar.Tests;

public sealed partial class WindowsTests
{
    private sealed class Host
    {
        public bool Connected = true;
        public readonly List<(string Op, PluginValue Args)> Calls = new();

        public Task<CallResult>? Send(string op, PluginValue args)
        {
            if (!Connected) return null;
            Calls.Add((op, args));
            return Task.FromResult(CallResult.Ok(PluginValue.Null));
        }

        public IReadOnlyList<PluginValue> Windows() =>
            Calls.Last(c => c.Op == "ui.immediate.frame").Args["frame"]["windows"].AsList();
    }

    private static string Drawer() => Alone("drawer.dll");

    /// <summary>A test plugin copied alone into a folder of its own, so it draws with the sidecar's ImGui.NET.</summary>
    private static string Alone(string file)
    {
        string dir = Directory.CreateTempSubdirectory(Path.GetFileNameWithoutExtension(file) + "-").FullName;
        string dll = Path.Combine(dir, file);
        File.Copy(Path.Combine(AppContext.BaseDirectory, file), dll);
        return dll;
    }

    private static PluginValue Input(string kind, float x, float y) => PluginValue.Map(
        ("window", PluginValue.From(1L)), ("kind", PluginValue.From(kind)),
        ("x", PluginValue.From((double)x)), ("y", PluginValue.From((double)y)), ("button", PluginValue.From("left")));

    [Fact]
    public void A_plugins_window_and_a_hosted_surface_go_to_the_host_and_a_press_reaches_the_plugin()
    {
        var fx = new Fixture().FeedAll();
        var logged = new List<string>();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null) { LogSink = logged.Add };
        var host = new Host();
        // A surface the plugin's manifest doesn't name is drawn bare, in a frameless window of its own.
        using var windows = new PluginWindows(host.Send, new[] { PluginWindows.Parse("Drawer window:loose 100 100") });
        using var plugins = BridgeTable.Host(ctx, fx.Fed, out _, windows);
        Assert.True(plugins.Load(Drawer()));
        Assert.Contains("[Plugin] drawer: a context", logged);
        windows.Attach(plugins);

        windows.Handle("ui.immediate.screen", PluginValue.Map(
            ("width", PluginValue.From(800.0)), ("height", PluginValue.From(600.0)), ("scale", PluginValue.From(1.0))));
        for (int i = 0; i < 3; i++) windows.Frame(1.0 / 30);
        Assert.Equal("ui.immediate.texture", host.Calls[0].Op);
        var ids = host.Windows().Select(w => w["id"].AsInt64()).ToList();
        Assert.Contains((long)FrameEncoder.WindowId("Drawer HUD"), ids);
        var panel = host.Windows().Single(w => w["id"].AsInt64() == FrameEncoder.WindowId("Drawer window:loose##surface"));
        // At its place, at the size the surface asked for.
        Assert.Equal(new[] { 100.0, 100, 200, 100 }, panel["rect"].AsList().Select(v => v.AsDouble()));

        windows.Handle("ui.immediate.input", Input("down", 150, 122));
        windows.Handle("ui.immediate.input", Input("up", 150, 122));
        for (int i = 0; i < 3; i++) windows.Frame(1.0 / 30);
        Assert.Contains("[Plugin] drawer: pressed 1", logged);
    }

    [Fact]
    public void Calls_made_before_the_link_has_its_host_wait_for_it_in_order()
    {
        var host = new Host { Connected = false };
        using var windows = new PluginWindows(host.Send, Array.Empty<PluginWindows.Surface>());
        windows.Handle("ui.immediate.screen", PluginValue.Map(
            ("width", PluginValue.From(800.0)), ("height", PluginValue.From(600.0)), ("scale", PluginValue.From(1.0))));
        windows.Frame(1.0 / 30);
        Assert.Empty(host.Calls);
        host.Connected = true;
        windows.Frame(1.0 / 30);
        Assert.Equal("ui.immediate.texture", host.Calls[0].Op);
        Assert.Equal((long)ImGuiBridge.FontTexture, host.Calls[0].Args["id"].AsInt64());
    }

    /// <summary>
    /// The windows a plugin's manifest asks for (RynthPluginGetSectionsJson), hosted as RynthCore hosts them: a configured
    /// surface opens its window under the manifest's title, at its place and first size; the plugin's SetPanelOpen opens
    /// the others; a frameless "fitHeight" window is as tall as the plugin draws it and its width follows its own text
    /// size; the table's PanelTextSize, PanelScale and SetPanelPopOut answer as the engine's do (an open window is docked);
    /// and the plugin's grip drags its window by the last item (PanelDragWithLastItem). A window for one server is left out.
    /// </summary>
    [Fact]
    public void A_plugins_manifest_windows_are_hosted_sized_and_dragged_as_the_engine_hosts_them()
    {
        // The text and draw sizes are kept in RynthCore's files, in the faces' test folder.
        Environment.SetEnvironmentVariable("RYNTH_FACES_DATA_DIR", FacesRig.DataDir.Value);
        var fx = new Fixture().FeedAll();
        var logged = new List<string>();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null) { LogSink = logged.Add };
        var host = new Host();
        using var windows = new PluginWindows(host.Send, new[] { PluginWindows.Parse("Drawer window:panel 100 100") });
        using var plugins = BridgeTable.Host(ctx, fx.Fed, out _, windows);
        Assert.True(plugins.Load(Drawer()));
        windows.Attach(plugins);
        windows.Handle("ui.immediate.screen", PluginValue.Map(
            ("width", PluginValue.From(800.0)), ("height", PluginValue.From(600.0)), ("scale", PluginValue.From(1.0))));
        void Frames(int n)
        {
            for (int i = 0; i < n; i++) windows.Frame(1.0 / 30);
        }
        List<string> Remote(string action, string value)
        {
            int before = logged.Count;
            using (ctx.Enter())
            {
                IntPtr command = plugins.FindExport("Drawer", "RynthPluginApplyRemoteCommand");
                IntPtr a = Marshal.StringToHGlobalAnsi(action), v = Marshal.StringToHGlobalAnsi(value);
                unsafe { ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)command)(a, v); }
                Marshal.FreeHGlobal(a);
                Marshal.FreeHGlobal(v);
            }
            return logged.Skip(before).Where(l => l.StartsWith("[Plugin] drawer: ", StringComparison.Ordinal))
                .Select(l => l["[Plugin] drawer: ".Length..]).ToList();
        }
        PluginValue? Window(string title, string surface) => host.Windows()
            .FirstOrDefault(w => w["id"].AsInt64() == FrameEncoder.WindowId($"{title}###Drawer/{surface}##window"));
        PluginWindows.HostedWindow Hosted(string title) => windows.HostedWindows.Single(w => w.Title == title);

        Frames(3);
        Assert.Equal(new[] { ("Drawer Bar", false), ("Drawer Panel", true) },
            windows.HostedWindows.OrderBy(w => w.Title).Select(w => (w.Title, w.Open)));
        // Under its title, at its configured place, at the manifest's first size, sent to the host; not as a bare surface.
        Assert.Equal((new System.Numerics.Vector2(100, 100), new System.Numerics.Vector2(240, 160)),
            (Hosted("Drawer Panel").At, Hosted("Drawer Panel").Size));
        Assert.NotNull(Window("Drawer Panel", "window:panel"));
        Assert.DoesNotContain(host.Windows(), w => w["id"].AsInt64() == FrameEncoder.WindowId("Drawer window:panel##surface"));
        Assert.Null(Window("Drawer Bar", "window:bar"));

        // The plugin opens the bar; it is as tall as it draws.
        Assert.Equal(new[] { "open Drawer Bar 1 = 1" }, Remote("open", "Drawer Bar|1"));
        Frames(3);
        Assert.NotNull(Window("Drawer Bar", "window:bar"));
        Assert.Equal(new System.Numerics.Vector2(150, 40), Hosted("Drawer Bar").Size);

        // Its own text size: two steps up is 120%, and its width follows; the panel's stays.
        Assert.Equal(new[] { "textsize Drawer Bar 2 = 120" }, Remote("textsize", "Drawer Bar|2"));
        Assert.Equal(new[] { "textsize Drawer Bar 0 = 120" }, Remote("textsize", "Drawer Bar|0"));
        Assert.Equal(new[] { "textsize Drawer Panel 0 = 100" }, Remote("textsize", "Drawer Panel|0"));
        Frames(3);
        Assert.Equal(new System.Numerics.Vector2(180, 40), Hosted("Drawer Bar").Size);
        Assert.Equal(new[] { "textsize Drawer Bar -2 = 100" }, Remote("textsize", "Drawer Bar|-2"));

        // Its draw size: set, asked, and back to following the text size.
        Assert.Equal(new[] { "scale Drawer Bar 160 = 160" }, Remote("scale", "Drawer Bar|160"));
        Assert.Equal(new[] { "scale Drawer Bar 0 = 160" }, Remote("scale", "Drawer Bar|0"));
        Assert.Equal(new[] { "scale Drawer Bar -1 = 0" }, Remote("scale", "Drawer Bar|-1"));

        // Popping out answers docked for an open window; nothing for one that isn't.
        Assert.Equal(new[] { "popout Drawer Bar 1 = 0" }, Remote("popout", "Drawer Bar|1"));
        Assert.Equal(new[] { "popout Drawer Nothing 1 = -1" }, Remote("popout", "Drawer Nothing|1"));

        // The grip drags the bar.
        Frames(2);
        System.Numerics.Vector2 at = Hosted("Drawer Bar").At;
        float gx = at.X + 20, gy = at.Y + 10;
        windows.Handle("ui.immediate.input", Input("move", gx, gy));
        Frames(1);
        windows.Handle("ui.immediate.input", Input("down", gx, gy));
        Frames(1);
        windows.Handle("ui.immediate.input", Input("move", gx + 30, gy + 20));
        Frames(2);
        windows.Handle("ui.immediate.input", Input("up", gx + 30, gy + 20));
        Frames(2);
        Assert.Equal(at + new System.Numerics.Vector2(30, 20), Hosted("Drawer Bar").At);

        // Closed by the plugin: not drawn, and popping out no longer answers.
        Assert.Equal(new[] { "open Drawer Bar 0 = 0" }, Remote("open", "Drawer Bar|0"));
        Frames(2);
        Assert.Null(Window("Drawer Bar", "window:bar"));
        Assert.Equal(new[] { "popout Drawer Bar -1 = -1" }, Remote("popout", "Drawer Bar|-1"));
    }

    /// <summary>
    /// A configured surface its plugin's manifest asked for and then dropped (RynthAi's dashboard while the Classic
    /// look is on) isn't drawn at all, not even bare; asked for again, it is its window again.
    /// </summary>
    [Fact]
    public void A_surface_the_plugins_manifest_drops_is_not_drawn()
    {
        Environment.SetEnvironmentVariable("RYNTH_FACES_DATA_DIR", FacesRig.DataDir.Value);
        var fx = new Fixture().FeedAll();
        var logged = new List<string>();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null) { LogSink = logged.Add };
        var host = new Host();
        using var windows = new PluginWindows(host.Send, new[] { PluginWindows.Parse("Drawer window:panel 100 100") });
        using var plugins = BridgeTable.Host(ctx, fx.Fed, out _, windows);
        Assert.True(plugins.Load(Drawer()));
        windows.Attach(plugins);
        windows.Handle("ui.immediate.screen", PluginValue.Map(
            ("width", PluginValue.From(800.0)), ("height", PluginValue.From(600.0)), ("scale", PluginValue.From(1.0))));
        // A manifest is read every 2 s of frames.
        void Seconds(double s)
        {
            for (int i = 0; i < (int)(s * 30) + 1; i++) windows.Frame(1.0 / 30);
        }
        void Manifest(int with)
        {
            using (ctx.Enter())
            {
                IntPtr command = plugins.FindExport("Drawer", "RynthPluginApplyRemoteCommand");
                IntPtr a = Marshal.StringToHGlobalAnsi("manifest"), v = Marshal.StringToHGlobalAnsi($"x|{with}");
                unsafe { ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)command)(a, v); }
                Marshal.FreeHGlobal(a);
                Marshal.FreeHGlobal(v);
            }
        }
        bool Panel() => host.Windows().Any(w => w["id"].AsInt64() == FrameEncoder.WindowId("Drawer Panel###Drawer/window:panel##window"));
        bool Bare() => host.Windows().Any(w => w["id"].AsInt64() == FrameEncoder.WindowId("Drawer window:panel##surface"));
        Seconds(0.2);
        Assert.True(Panel());
        Manifest(0);
        Seconds(2.5);
        Assert.False(Panel());
        Assert.False(Bare());
        Manifest(1);
        Seconds(2.5);
        Assert.True(Panel());
        Assert.False(Bare());
    }

    [Fact]
    public void A_window_is_written_plugin_surface_and_a_place()
    {
        Assert.Equal(new PluginWindows.Surface("RynthAi", "window:dashboard", new(40, 40)), PluginWindows.Parse("RynthAi window:dashboard 40 40"));
        Assert.Equal(new(40, 40), PluginWindows.Parse("RynthAi window:dashboard").At);
        Assert.Throws<FormatException>(() => PluginWindows.Parse("RynthAi"));
    }

    /// <summary>
    /// A manifest's window with a "corner" first goes to that corner of the screen, as the engine places it
    /// (RynthDefective's panel buttons bottom right, its Selection at the top, its Appraisal top right), so the windows
    /// a plugin opens don't all land on one another; one with none goes where the host puts new windows.
    /// </summary>
    [Fact]
    public void A_manifest_windows_corner_is_where_it_first_goes()
    {
        string json = """{ "version": 1, "windows": [ { "title": "Game Panels", "surface": "window:panels", "width": 236, "height": 30, "corner": "bottomRight" } ] }""";
        Assert.Equal("bottomRight", WindowManifest.Parse("RynthDefective", json).Single().Corner);
        var screen = new System.Numerics.Vector2(1280, 960);
        float m = WindowManifest.CornerMargin;
        Assert.Equal(new System.Numerics.Vector2(1280 - 236 - m, 960 - 30 - m),
            WindowManifest.CornerPlace("bottomRight", new(236, 30), screen));
        Assert.Equal(new System.Numerics.Vector2((1280 - 280) / 2f, m), WindowManifest.CornerPlace("top", new(280, 46), screen));
        Assert.Equal(new System.Numerics.Vector2(1280 - 300 - m, m), WindowManifest.CornerPlace("topRight", new(300, 220), screen));
        Assert.Null(WindowManifest.CornerPlace("", new(300, 220), screen));
    }

    /// <summary>
    /// A window is drawn at its home pulled onto the screen, as the engine keeps its panels: a home off the
    /// screen is drawn at its edge, a display that shrinks pulls it in and one that grows lets it go back, and a
    /// move (the player's drag) is its new home.
    /// </summary>
    [Fact]
    public void A_window_is_drawn_at_its_home_pulled_onto_the_screen()
    {
        var place = new RynthCore.Faces.WindowPlace();
        Assert.Null(place.Before(new(300, 200), new(800, 600)));   // no home yet: wherever ImGui puts it
        place.SetHome(new(610, 610));
        Assert.Equal(new System.Numerics.Vector2(500, 400), place.Before(new(300, 200), new(800, 600)));
        place.After(new(500, 400));
        Assert.Null(place.Before(new(300, 200), new(800, 600)));   // drawn there already
        Assert.Equal(new System.Numerics.Vector2(610, 610), place.Before(new(300, 200), new(1280, 960)));   // it fits again
        place.After(new(610, 610));
        Assert.Equal(new System.Numerics.Vector2(340, 280), place.Before(new(300, 200), new(640, 480)));
        place.After(new(340, 280));
        // Dragged: that is its home now, kept on the screen.
        place.After(new(100, 120));
        Assert.Equal(new System.Numerics.Vector2(100, 120), place.Home);
        Assert.Null(place.Before(new(300, 200), new(640, 480)));
        // Bigger than the screen: its top left corner.
        Assert.Equal(System.Numerics.Vector2.Zero, place.Before(new(900, 700), new(640, 480)));
    }

    /// <summary>
    /// Every face the bridge registers opens on an 800x600 screen, whichever is opened and however many are
    /// registered before it: the first at (40, 40), each next by how many are open (the engine's cascade), and
    /// kept on the screen when the screen gets smaller. A script window opens at its own first spot.
    /// </summary>
    [Fact]
    public void Every_face_opens_on_the_screen()
    {
        string[] all = { "Meta", "Nav", "LootEditor", "Damage", "Items", "ItemTool", "Lua", "Tracker", "Settings", "Radar",
            "DungeonMap", "RynthNav", "WorldMap", "MiniMap", "Chat", "Skills", "Inventory", "ItemCount" };
        using var rig = new FacesRig(all);
        foreach (string title in rig.Windows.Faces) RynthCore.Faces.FacesHost.Close(title);
        // The last face the bridge names (Item Count), and the Tracker: small ones that name no place of their own.
        string last = rig.Windows.Faces[^2], lastButOne = "Tracker";
        Assert.True(rig.Windows.Faces.Count >= 18);
        RynthCore.Faces.FacesHost.Open(last);
        rig.Frames(3);
        float[] r = rig.Rect(last);
        Assert.Equal(40, r[0], 3f);
        Assert.Equal(40, r[1], 3f);
        RynthCore.Faces.FacesHost.Open(lastButOne);
        rig.Frames(3);
        r = rig.Rect(lastButOne);
        Assert.Equal(70, r[0], 3f);
        Assert.Equal(70, r[1], 3f);

        // Every face open at once: each on the 800x600 screen.
        foreach (string title in rig.Windows.Faces) RynthCore.Faces.FacesHost.Open(title);
        rig.Frames(3);
        foreach (string title in rig.Windows.Faces)
        {
            if (!rig.Host.Windows().Any(w => w["id"].AsInt64() == FrameEncoder.WindowId(RynthCore.Faces.FacesHost.WindowName(title)))) continue;
            r = rig.Rect(title);
            Assert.True(r[0] >= -3 && r[1] >= -3 && r[0] + r[2] <= 803 && r[1] + r[3] <= 603, $"{title} at {string.Join(", ", r)}");
        }

        // A smaller screen pulls them onto it.
        rig.Windows.Handle("ui.immediate.screen", PluginValue.Map(
            ("width", PluginValue.From(640.0)), ("height", PluginValue.From(480.0)), ("scale", PluginValue.From(1.0))));
        rig.Frames(3);
        foreach (string title in rig.Windows.Faces)
        {
            if (!rig.Host.Windows().Any(w => w["id"].AsInt64() == FrameEncoder.WindowId(RynthCore.Faces.FacesHost.WindowName(title)))) continue;
            r = rig.Rect(title);
            Assert.True(r[0] >= -3 && r[1] >= -3 && (r[0] + r[2] <= 643 || r[0] <= 3) && (r[1] + r[3] <= 483 || r[1] <= 3), $"{title} at {string.Join(", ", r)}");
        }
    }

    /// <summary>
    /// RynthCore's faces in the sidecar, over the stand-in RynthAi (bridge/tests/fakeai): the faces named open
    /// in windows of their own and step and draw each frame.
    /// </summary>
    private sealed class FacesRig : IDisposable
    {
        public static readonly Lazy<string> DataDir = new(() => Directory.CreateTempSubdirectory("faces-data-").FullName);

        public readonly List<string> Logged = new();
        public readonly Host Host = new();
        public readonly PluginWindows Windows;
        public readonly PluginHost Plugins;
        /// <summary>The character's context: a call into the plugin made outside a tick is made in it.</summary>
        public readonly HostContext Context;
        /// <summary>What the session asked of the host it mirrors (chat printed, selections, ...).</summary>
        public RequestLog Requests = null!;
        /// <summary>The table's entries the sidecar answers.</summary>
        public HostSlots Slots = null!;
        /// <summary>The clicks the last sweeps made.</summary>
        public int Clicks;

        public FacesRig(params string[] faces) : this("fakeai.dll", faces) { }

        /// <summary>The faces named, over the stand-in <paramref name="plugin"/> (a dll beside the tests), and the
        /// plugin's <paramref name="surfaces"/> drawn as windows of their own; with <paramref name="pregame"/>, the
        /// login only up to the character list (no player in the world yet).</summary>
        public FacesRig(string plugin, string[] faces, PluginWindows.Surface[]? surfaces = null, bool pregame = false)
        {
            surfaces ??= Array.Empty<PluginWindows.Surface>();
            // Segoe UI and Consolas are Windows's own: the faces' fonts folder gets the engine's Barlow under
            // their names (faces/faces.toml's RYNTH_FONTS_DIR rewrite), on every OS alike.
            string fonts = Directory.CreateTempSubdirectory("faces-fonts-").FullName;
            using (var barlow = typeof(RynthCore.Faces.FacesHost).Assembly.GetManifestResourceStream(
                       "RynthCore.Engine.Assets.Fonts.BarlowSemiCondensed-SemiBold.ttf")!)
            using (var copy = new MemoryStream())
            {
                barlow.CopyTo(copy);
                foreach (string name in new[] { "segoeui.ttf", "segoeuib.ttf", "consola.ttf" })
                    File.WriteAllBytes(Path.Combine(fonts, name), copy.ToArray());
            }
            Environment.SetEnvironmentVariable("RYNTH_FONTS_DIR", fonts);
            // The faces' own settings files (column widths, the tracker's rows, ...) go to a folder of the
            // tests', never the user's.
            Environment.SetEnvironmentVariable("RYNTH_FACES_DATA_DIR", DataDir.Value);
            // The dashboard's look is kept across a process: each test starts on the Modern one (no Classic window).
            typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.UI.RynthAiDashboardState")!
                .GetMethod("SetClassic")!.Invoke(null, new object[] { false });

            var fx = new Fixture();
            int count = fx.Frames.Count;
            if (pregame)
            {
                // The frames before the first that takes the session past the character list.
                var probe = new Fixture();
                count = 0;
                foreach (var frame in probe.Frames)
                {
                    probe.Feed(frame);
                    if (probe.Fed.State is RynthCore.Headless.Session.SessionState.EnteringWorld or RynthCore.Headless.Session.SessionState.InWorld) break;
                    count++;
                }
            }
            foreach (var frame in fx.Frames.Take(count)) fx.Feed(frame);
            Requests = fx.Requests;
            var ctx = new HostContext(fx.Fed, "rynthbot", null, null) { LogSink = Note };
            Context = ctx;
            Windows = new PluginWindows(Host.Send, surfaces, faces) { Log = Note };
            Plugins = BridgeTable.Host(ctx, fx.Fed, out HostSlots slots, Windows);
            Slots = slots;
            Assert.True(Plugins.Load(Alone(plugin)));
            Windows.Attach(Plugins, () => PluginWindows.PoseOf(fx.World.PlayerObject?.Position), Slots);
            Windows.Handle("ui.immediate.screen", PluginValue.Map(
                ("width", PluginValue.From(800.0)), ("height", PluginValue.From(600.0)), ("scale", PluginValue.From(1.0))));
        }

        /// <summary>A log line: a face's loader can log from a thread of its own.</summary>
        private void Note(string line)
        {
            lock (Logged) Logged.Add(line);
        }

        /// <summary>The log lines so far, read while a loader may still be logging.</summary>
        public List<string> LoggedNow()
        {
            lock (Logged) return Logged.ToList();
        }

        /// <summary>Frames, each after a plugin tick, as the sidecar runs them.</summary>
        public void Frames(int n)
        {
            for (int i = 0; i < n; i++)
            {
                Plugins.Tick();
                Windows.Frame(1.0 / 30);
            }
        }

        /// <summary>The face's window, as the host was last sent it: left, top, width, height.</summary>
        public float[] Rect(string title) => RectOf(RynthCore.Faces.FacesHost.WindowName(title));

        /// <summary>The window named <paramref name="name"/> (ImGui's full name), as the host was last sent it.</summary>
        public float[] RectOf(string name)
        {
            var w = Host.Windows().Single(w => w["id"].AsInt64() == FrameEncoder.WindowId(name));
            return w["rect"].AsList().Select(v => (float)v.AsDouble()).ToArray();
        }

        /// <summary>
        /// A click every <paramref name="step"/> px across part of a window, rows from the top, until a log
        /// line matches: the faces' layout is upstream's, so a test finds a control by sweeping, not by place.
        /// </summary>
        public bool Sweep(float[] rect, float top, float bottom, float step, Func<string, bool> until) =>
            Sweep(rect, top, bottom, step, () => Logged.Any(until));

        /// <summary>The same sweep, until <paramref name="done"/>.</summary>
        public bool Sweep(float[] rect, float top, float bottom, float step, Func<bool> done)
        {
            for (float y = rect[1] + top; y < rect[1] + bottom; y += step)
                for (float x = rect[0] + 10; x < rect[0] + rect[2] - 10; x += step)
                {
                    // A click as a player makes one: the pointer there, the button held a frame, let go.
                    Windows.Handle("ui.immediate.input", Input("move", x, y));
                    Frames(1);
                    Windows.Handle("ui.immediate.input", Input("down", x, y));
                    Frames(2);
                    Windows.Handle("ui.immediate.input", Input("up", x, y));
                    Frames(2);
                    Clicks++;
                    if (done()) return true;
                }
            return false;
        }

        /// <summary>The vertices every window drew (a face's child windows are windows of their own) in the last
        /// frame the host was sent.</summary>
        public long Vertices() =>
            Host.Windows().Sum(w => w["lists"].AsList().Sum(l => l["vertices"]["len"].AsInt64())) / 20;

        /// <summary>
        /// Every source of the faces' data hub polls its plugin at the next step, as after a command: the hub
        /// polls on a clock otherwise, and a test's frames take no time.
        /// </summary>
        public static void RefreshSources()
        {
            var hub = typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.UI.Data.UiDataHub")!;
            var sources = (Array)hub.GetField("_sources", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
            foreach (object source in sources) source.GetType().GetMethod("RequestRefresh")!.Invoke(source, null);
        }

        /// <summary>Hands the stand-in RynthAi a radar snapshot (its "radar" remote command).</summary>
        public void Radar(string snapshot) => Remote("radar", snapshot);

        /// <summary>The stand-in calls SetPanelOpen(key, mode) as a dashboard button does (its "panel" remote command).</summary>
        public void Panel(string key, int mode = 2) => Remote("panel", key + "|" + mode.ToString(System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>The object whose icon the stand-in's "window:icons" surface draws (its "icon" remote command).</summary>
        public void Icon(uint id) => Remote("icon", id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        /// <summary>The stand-in RynthAi invokes a chat line, as RynthAi does (its "chat" remote command).</summary>
        public void PluginChat(string line) => Remote("chat", line);

        /// <summary>The chat lines the session printed (the host's replies).</summary>
        public IEnumerable<string> Printed => Requests.Requests.Where(r => r.Op == "Print").Select(r => r.Str("text"));

        public void Remote(string action, string value)
        {
            // In this rig's context, so what the plugin logs while it runs is this rig's.
            using HostContext.Scope scope = Context.Enter();
            IntPtr command = Plugins.FindExport("RynthAi", "RynthPluginApplyRemoteCommand");
            IntPtr a = Marshal.StringToHGlobalAnsi(action), v = Marshal.StringToHGlobalAnsi(value);
            unsafe { ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)command)(a, v); }
            Marshal.FreeHGlobal(a);
            Marshal.FreeHGlobal(v);
            RefreshSources();
        }

        /// <summary>
        /// With FACES_SHOT naming a folder, the last frame as the host would show it, to
        /// <c>&lt;name&gt;.png</c> there: to see a face's layout when a sweep finds nothing.
        /// </summary>
        public void Shoot(string name)
        {
            if (Environment.GetEnvironmentVariable("FACES_SHOT") is not { Length: > 0 } dir) return;
            FrameRaster.Png(Path.Combine(dir, name + ".png"), FrameRaster.Draw(Host.Calls, 800, 600), 800, 600);
        }

        public void Dispose()
        {
            Plugins.Dispose();
            Windows.Dispose();
        }
    }

    /// <summary>
    /// The meta editor, RynthCore's own face compiled unchanged against our facade: it opens in a window of
    /// its own, its data source reads the stand-in RynthAi's meta through the plugin's export, the
    /// window reaches the host, and a click on its top bar (its file picker or its reload button)
    /// reaches the plugin as a meta command.
    /// </summary>
    [Fact]
    public void The_meta_editor_draws_the_plugins_meta_and_a_click_on_it_reaches_the_plugin()
    {
        using var rig = new FacesRig("Meta");
        Assert.Contains("Meta", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakeai: meta asked for"), string.Join("\n", rig.Logged));
        var rect = rig.Rect("Meta");
        rig.Shoot("meta");
        // Where the first face opens, (40, 40): the frame's rect is the window's drawn extent, which its border and
        // rounding can move by a pixel or two (Windows drew it at 38, 39).
        Assert.Equal(40, rect[0], 3f);
        Assert.Equal(40, rect[1], 3f);
        bool sent = rig.Sweep(rect, 24, 90, 6, l => l.StartsWith("[Plugin] fakeai: command ") && l.Contains("load_file"));
        Assert.True(sent, string.Join("\n", rig.Logged.Where(l => l.Contains("[faces]")).Take(5).Concat(rig.Logged.TakeLast(10))));
        Assert.Contains(rig.Logged, l => l.Contains("\"Path\":\"/metas/stand-in.af\""));
        // The face drew every frame: it never failed to start or draw.
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Meta"));
    }

    /// <summary>
    /// The nav (route) editor: it reads the stand-in's route through RynthPluginGetNavJson, its window reaches
    /// the host, and a click on its card's "Start route" reaches the plugin as a nav command.
    /// </summary>
    [Fact]
    public void The_nav_editor_draws_the_plugins_route_and_a_click_on_it_reaches_the_plugin()
    {
        using var rig = new FacesRig("Nav");
        Assert.Contains("Nav", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakeai: route asked for"), string.Join("\n", rig.Logged));
        var rect = rig.Rect("Nav");
        rig.Shoot("nav");
        // Below the tab row (about 40 to 62 px down the window), so the sweep stays on the Route tab,
        // whose card offers "Start route".
        bool sent = rig.Sweep(rect, 75, rect[3] - 10, 8, l => l.StartsWith("[Plugin] fakeai: nav command "));
        Assert.True(sent, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        // The first control below the tabs is the card's own button.
        Assert.Contains(rig.Logged, l => l.StartsWith("[Plugin] fakeai: nav command ") && l.Contains("\"startRoute\""));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Nav"));
    }

    /// <summary>
    /// The loot editor: it reads the stand-in's loot profile through its four exports, its window reaches the
    /// host, and a click on a rule's switch reaches the plugin as a loot command.
    /// </summary>
    [Fact]
    public void The_loot_editor_draws_the_plugins_profile_and_a_click_on_it_reaches_the_plugin()
    {
        using var rig = new FacesRig("LootEditor");
        Assert.Contains("Loot Editor", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakeai: loot profile asked for"), string.Join("\n", rig.Logged));
        var rect = rig.Rect("Loot Editor");
        rig.Shoot("loot");
        // Below the toolbar, the search box and the filter chips (a chip can hide every rule; the toolbar's
        // external editor starts a thread only Windows can), from the first rule's row (about 140 px down the
        // window), whose first control is its switch.
        bool sent = rig.Sweep(rect, 130, rect[3] - 10, 8, l => l.StartsWith("[Plugin] fakeai: loot command "));
        Assert.True(sent, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        Assert.Contains(rig.Logged, l => l.StartsWith("[Plugin] fakeai: loot command ") && l.Contains("\"set_enabled\""));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Loot Editor"));
    }

    /// <summary>
    /// The damage panel: it reads the stand-in's learned damage, and a click on the monster's row opens Monster
    /// Detail, the face it opens itself (registered with it, not opened at the start).
    /// </summary>
    [Fact]
    public void The_damage_panel_draws_the_plugins_monsters_and_a_click_on_one_opens_its_detail()
    {
        using var rig = new FacesRig("Damage");
        Assert.Contains("Damage", rig.Windows.Faces);
        Assert.Contains("Monster Detail", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakeai: monster damage asked for"), string.Join("\n", rig.Logged));
        Assert.False(RynthCore.Faces.FacesHost.IsOpen("Monster Detail"));
        var rect = rig.Rect("Damage");
        rig.Shoot("damage");
        bool opened = rig.Sweep(rect, 24, rect[3] - 10, 8, () => RynthCore.Faces.FacesHost.IsOpen("Monster Detail"));
        Assert.True(opened, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        rig.Frames(2);
        rig.Shoot("damage-detail");
        Assert.Contains(rig.Host.Windows(), w => w["id"].AsInt64() == FrameEncoder.WindowId("Monster Detail##face"));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Damage") || l.Contains("[faces] Monster Detail"));
    }

    /// <summary>
    /// The faces call the plugins' exports in the plugins' own context: what the plugin logs while answering
    /// is its character's, even when another character's context was made since.
    /// </summary>
    [Fact]
    public void The_faces_call_a_plugin_in_its_own_characters_context()
    {
        using var rig = new FacesRig("Nav");
        var otherLogged = new List<string>();
        _ = new HostContext(new Fixture().FeedAll().Fed, "another", null, null) { LogSink = otherLogged.Add };
        rig.Frames(4);
        Assert.Contains("[Plugin] fakeai: route asked for", rig.Logged);
        Assert.DoesNotContain(otherLogged, l => l.Contains("fakeai"));
    }

    /// <summary>
    /// The items panel: it reads the stand-in's weapons and consumables, and a click on it (an "Add selected",
    /// a Del, a mana tapping setting) reaches the plugin.
    /// </summary>
    [Fact]
    public void The_items_panel_draws_the_plugins_items_and_a_click_on_it_reaches_the_plugin()
    {
        using var rig = new FacesRig("Items");
        Assert.Contains("Items", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakeai: items asked for"), string.Join("\n", rig.Logged));
        var rect = rig.Rect("Items");
        rig.Shoot("items");
        bool sent = rig.Sweep(rect, 24, rect[3] - 10, 8, l => l.StartsWith("[Plugin] fakeai: items "));
        Assert.True(sent, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Items"));
    }

    /// <summary>The item tool: it reads the stand-in's tool state, and a click on a button reaches the plugin as
    /// the tool's words.</summary>
    [Fact]
    public void The_item_tool_draws_the_plugins_tools_and_a_click_on_one_reaches_the_plugin()
    {
        using var rig = new FacesRig("ItemTool");
        Assert.Contains("Item Tool", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakeai: item tool asked for"), string.Join("\n", rig.Logged));
        var rect = rig.Rect("Item Tool");
        rig.Shoot("item-tool");
        bool sent = rig.Sweep(rect, 24, rect[3] - 10, 8, l => l.StartsWith("[Plugin] fakeai: item tool ") && !l.EndsWith("asked for"));
        Assert.True(sent, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Item Tool"));
    }

    /// <summary>
    /// The Lua panel: it reads the stand-in's scripts (RynthLua's payload, from RynthAi's exports as an older
    /// RynthAi gives it), and a click on a script's Run, Stop or Restart reaches the plugin as a Lua command.
    /// </summary>
    [Fact]
    public void The_lua_panel_draws_the_plugins_scripts_and_a_click_on_one_reaches_the_plugin()
    {
        using var rig = new FacesRig("Lua");
        Assert.Contains("Lua", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakeai: lua asked for"), string.Join("\n", rig.Logged));
        var rect = rig.Rect("Lua");
        rig.Shoot("lua");
        bool sent = rig.Sweep(rect, 24, rect[3] - 10, 8, l => l.StartsWith("[Plugin] fakeai: lua command "));
        Assert.True(sent, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Lua"));
    }

    /// <summary>
    /// The tracker: it reads the stand-in RynthTracker's session, and a click on its reset (the header's last
    /// button) reaches the plugin.
    /// </summary>
    [Fact]
    public void The_tracker_draws_the_plugins_session_and_its_reset_reaches_the_plugin()
    {
        using var rig = new FacesRig("faketracker.dll", new[] { "Tracker" });
        Assert.Contains("Tracker", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] faketracker: session asked for"), string.Join("\n", rig.Logged));
        var rect = rig.Rect("Tracker");
        rig.Shoot("tracker");
        // The header's right end, where the reset is: the text-only toggle beside it changes the whole layout.
        var rightEnd = new[] { rect[0] + rect[2] - 36, rect[1], 36f, rect[3] };
        bool sent = rig.Sweep(rightEnd, 20, 60, 3, l => l == "[Plugin] faketracker: reset");
        Assert.True(sent, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Tracker"));
    }

    /// <summary>
    /// The faces keep their own settings files (here the column widths, the tracker's rows and the world map's) in the folder
    /// RYNTH_FACES_DATA_DIR names, not the user's application data.
    /// </summary>
    [Fact]
    public void The_faces_keep_their_settings_files_in_the_folder_named_for_them()
    {
        using var rig = new FacesRig("Tracker");
        var faces = typeof(RynthCore.Faces.FacesHost).Assembly;
        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        string columns = (string)faces.GetType("RynthCore.Engine.UI.PanelColumnStore")!.GetProperty("FilePath", Hidden)!.GetValue(null)!;
        string tracker = (string)faces.GetType("RynthCore.Engine.UI.TrackerSettings")!.GetProperty("SettingsPath", Hidden)!.GetValue(null)!;
        Assert.StartsWith(FacesRig.DataDir.Value, columns);
        Assert.StartsWith(FacesRig.DataDir.Value, tracker);
        // A field or property, whichever the engine made it.
        string Path(string type, string member)
        {
            var t = faces.GetType(type)!;
            const System.Reflection.BindingFlags Any = Hidden | System.Reflection.BindingFlags.Public;
            return (string)(t.GetProperty(member, Any)?.GetValue(null) ?? t.GetField(member, Any)!.GetValue(null))!;
        }
        Assert.StartsWith(FacesRig.DataDir.Value, Path("RynthCore.Engine.ImGuiBackend.Panels.WorldMapSettings", "FilePath"));
    }

    /// <summary>
    /// The Settings panel: it reads the stand-in RynthAi's settings, and a click on a RynthAi row reaches the
    /// plugin as its settings, written back.
    /// </summary>
    [Fact]
    public void The_settings_panel_draws_the_plugins_settings_and_a_change_reaches_the_plugin()
    {
        using var rig = new FacesRig("Settings");
        Assert.Contains("Settings", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakeai: settings asked for"), string.Join("\n", rig.Logged));
        // RynthAi's first tab (the engine's own tabs come first), as the engine's /rc settings opens one.
        typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.ImGuiBackend.Panels.SettingsFace")!
            .GetMethod("RequestTab")!.Invoke(null, new object[] { "General" });
        rig.Frames(2);
        var rect = rig.Rect("Settings");
        rig.Shoot("settings");
        // The rows' pane, right of the tab list (about 170 px of the window's left).
        var pane = new[] { rect[0] + 170, rect[1], rect[2] - 170, rect[3] };
        bool sent = rig.Sweep(pane, 40, rect[3] - 10, 8, l => l.StartsWith("[Plugin] fakeai: settings {"));
        Assert.True(sent, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Settings"));
        // The game client's own tabs are left out: nothing here applies them.
        var tabs = (System.Collections.IEnumerable)typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.UI.Data.SettingsSchema")!
            .GetField("Tabs")!.GetValue(null)!;
        var names = tabs.Cast<object>().Select(t => (string)t.GetType().GetProperty("Name")!.GetValue(t)!).ToList();
        Assert.Contains("General", names);
        Assert.DoesNotContain("Game Client", names);
        Assert.DoesNotContain("Hotkeys", names);
    }

    /// <summary>
    /// RynthAi's own dashboard (here the stand-in's, the surface "window:dashboard") asks the host for the
    /// bodies of its three drawers that show the Settings rows, and the faces draw each one into it.
    /// </summary>
    [Fact]
    public void A_plugins_dashboard_gets_the_settings_drawers_bodies_from_the_faces()
    {
        using var rig = new FacesRig("fakeai.dll", new[] { "Settings" }, new[] { PluginWindows.Parse("RynthAi window:dashboard 450 20") });
        rig.Frames(6);
        foreach (string key in new[] { "pinned", "patrol", "ranges" })
            Assert.True(rig.Logged.Contains($"[Plugin] fakeai: drawer {key} drawn"), key + "\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        rig.Shoot("dashboard");
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] settings drawer"));
    }

    /// <summary>
    /// The faces read the client's objects and the player's selection (the ranges drawer's selected monster)
    /// from the sidecar's world model, as the plugin API answers them.
    /// </summary>
    [Fact]
    public void The_faces_read_the_selection_and_the_objects_from_the_world_model()
    {
        using var rig = new FacesRig("Settings");
        var world = rig.Plugins.Context.World;
        var monster = world.Objects.Values.First(o => o.IsCreature && o.Id != world.Player.Id
            && (o.Desc.DescriptionFlags & 0x10) != 0 && (o.Desc.DescriptionFlags & 0x8) == 0);
        Assert.True(rig.Plugins.Context.ActSetSelected(monster.Id));
        var faces = typeof(RynthCore.Faces.FacesHost).Assembly;
        uint Selected() => (uint)faces.GetType("RynthCore.Engine.Compatibility.ClientHelperHooks")!.GetMethod("GetSelectedItemId")!.Invoke(null, null)!;
        object?[] Ask(string method, int outs)
        {
            var args = new object?[1 + outs];
            args[0] = monster.Id;
            bool ok = (bool)faces.GetType("RynthCore.Engine.Compatibility.ClientObjectHooks")!.GetMethod(method)!.Invoke(null, args)!;
            Assert.True(ok, method);
            return args;
        }
        Assert.Equal(monster.Id, Selected());
        Assert.Equal(monster.Name, Ask("TryGetSnapshotName", 1)[1]);
        Assert.Equal(monster.WeenieClassId, Ask("TryGetObjectWcid", 1)[1]);
        Assert.Equal(true, Ask("TryGetSnapshotAttackable", 1)[1]);
        Assert.Equal(monster.Desc.DescriptionFlags, Ask("TryGetSnapshotPwdInfo", 3)[1]);
    }

    /// <summary>
    /// The radar: it draws RynthAi's snapshot (here a monster of the login's world, marked as an older RynthAi
    /// marks it, without its id), and a click on the dot finds that object among the client's by kind and
    /// place and asks the host to select it.
    /// </summary>
    [Fact]
    public void The_radar_draws_the_plugins_markers_and_a_click_on_one_selects_its_object()
    {
        using var rig = new FacesRig("Radar");
        Assert.Contains("Radar", rig.Windows.Faces);
        var ctx = rig.Plugins.Context;
        var me = ctx.World.PlayerObject!.Position!.Value;
        static (float X, float Y) World(RynthCore.Headless.Messages.WorldPosition p) =>
            (p.X + ((p.Cell >> 24) & 0xFF) * 192f, p.Y + ((p.Cell >> 16) & 0xFF) * 192f);
        var (px, py) = World(me);
        var monster = ctx.World.Objects.Values
            .Where(o => o.IsCreature && o.Id != ctx.World.Player.Id && o.Position is { } at && at.Landblock == me.Landblock
                && (o.Desc.DescriptionFlags & 0x18) == 0x10)
            .OrderBy(o => { var (x, y) = World(o.Position!.Value); return (x - px) * (x - px) + (y - py) * (y - py); })
            .First();
        var (mx, my) = World(monster.Position!.Value);
        string snapshot = System.Text.Json.JsonSerializer.Serialize(new
        {
            mapVersion = 1, geometryIncluded = false, isIndoor = false,
            player = new { cellId = me.Cell, landblock = me.Landblock, x = me.X, y = me.Y, z = me.Z, worldX = px, worldY = py, heading = 0f },
            markers = new[] { new { kind = 0, x = mx, y = my, z = monster.Position!.Value.Z, label = monster.Name } },
        });
        rig.Radar(snapshot);
        Assert.NotEqual(monster.Id, ctx.SelectedId);

        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakeai: radar asked for"), string.Join("\n", rig.Logged));
        var rect = rig.Rect("Radar");
        rig.Shoot("radar");
        bool selected = rig.Sweep(rect, 24, rect[3] - 4, 3, () => ctx.SelectedId == monster.Id);
        Assert.True(selected, $"{rig.Clicks} clicks; {monster.Name} at {mx - px:0.0},{my - py:0.0} from the player\n" +
            string.Join("\n", rig.Logged.Distinct().Take(40)));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Radar"));
    }

    /// <summary>
    /// The dungeon map draws RynthAi's indoor radar snapshot: its walls as lines (forty more walls, many more
    /// vertices in the map's window).
    /// </summary>
    [Fact]
    public void The_dungeon_map_draws_the_dungeons_walls_from_the_plugins_snapshot()
    {
        static string Dungeon(int version, int walls)
        {
            var segments = new List<float> { 90, 90, 110, 90, 0, 0, 110, 90, 110, 110, 0, 0, 110, 110, 90, 110, 0, 0, 90, 110, 90, 90, 0, 0 };
            for (int i = 0; i < walls - 4; i++) segments.AddRange(new float[] { 92 + i * 0.4f, 92, 92 + i * 0.4f, 108, 0, 0 });
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                mapVersion = version, geometryIncluded = true, isIndoor = true,
                player = new { cellId = 0x01D90105u, landblock = 0x01D9u, x = 100f, y = 100f, z = 0f, worldX = 100f, worldY = 100f, heading = 0f },
                layerZs = new[] { 0f }, currentLayerZ = 0f,
                walls = new[] { new { z = 0f, segments } },
                fills = new[] { new { z = 0f, strips = new float[] { 90, 90, 110, 110, 0 } } },
                markers = Array.Empty<object>(),
            });
        }
        using var rig = new FacesRig("DungeonMap");
        Assert.Contains("Dungeon Map", rig.Windows.Faces);
        rig.Radar(Dungeon(7, 4));
        rig.Frames(6);
        long few = rig.Vertices();
        rig.Radar(Dungeon(8, 44));
        rig.Frames(6);
        long many = rig.Vertices();
        rig.Shoot("dungeon-map");
        Assert.True(many - few >= 40 * 4, $"{few} vertices with 4 walls, {many} with 44\n" + string.Join("\n", rig.Logged.Distinct().Take(30)));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Dungeon Map"));
    }

    /// <summary>A face's texture (here made as the engine's Direct3D one would be) reaches the host as RGBA, and its
    /// release follows.</summary>
    [Fact]
    public void A_faces_texture_reaches_the_host_and_its_release_follows()
    {
        using var rig = new FacesRig("Classic");
        var backend = typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.ImGuiBackend.DX9Backend")!;
        byte[] rgba = Enumerable.Range(0, 4 * 2 * 4).Select(i => (byte)i).ToArray();
        var create = (CreateRgba)Delegate.CreateDelegate(typeof(CreateRgba), backend.GetMethod("CreateTextureRgba")!);
        IntPtr made = create(IntPtr.Zero, 4, 2, rgba);
        Assert.NotEqual(IntPtr.Zero, made);
        var upload = rig.Host.Calls.Last(c => c.Op == "ui.immediate.texture").Args;
        Assert.Equal((long)(uint)made, upload["id"].AsInt64());
        Assert.Equal(4, upload["width"].AsInt64());
        Assert.Equal(rgba, upload["pixels"].AsBytes().ToArray());
        backend.GetMethod("ReleaseTexture")!.Invoke(null, new object[] { made });
        Assert.Equal((long)(uint)made, rig.Host.Calls.Last(c => c.Op == "ui.immediate.release").Args["id"].AsInt64());
    }

    /// <summary>
    /// A plugin's own picture (plugin API v104 CreateTexture, as RynthAi's map makes its pieces) reaches the host as
    /// RGBA, and goes when the plugin lets it go: once, and only a picture a plugin made. Too big a one isn't made.
    /// </summary>
    [Fact]
    public unsafe void A_plugins_own_picture_reaches_the_host_and_its_release_follows()
    {
        using var rig = new FacesRig("fakeai.dll", Array.Empty<string>());
        var table = new BridgeTable();
        rig.Windows.Fill(table, rig.Plugins);
        var make = (delegate* unmanaged[Cdecl]<byte*, int, int, IntPtr>)table.Api->CreateTextureFn;
        var drop = (delegate* unmanaged[Cdecl]<IntPtr, void>)table.Api->ReleaseTextureFn;
        byte[] rgba = Enumerable.Range(0, 4 * 2 * 4).Select(i => (byte)i).ToArray();
        IntPtr made;
        fixed (byte* p = rgba)
        {
            made = make(p, 4, 2);
            Assert.Equal(IntPtr.Zero, make(p, 4096, 4096));
            Assert.Equal(IntPtr.Zero, make(p, 0, 2));
        }
        Assert.Equal(IntPtr.Zero, make(null, 4, 2));
        var upload = rig.Host.Calls.Last(c => c.Op == "ui.immediate.texture").Args;
        Assert.Equal((long)(uint)made, upload["id"].AsInt64());
        Assert.Equal((4L, 2L), (upload["width"].AsInt64(), upload["height"].AsInt64()));
        Assert.Equal(rgba, upload["pixels"].AsBytes().ToArray());
        drop((IntPtr)ImGuiBridge.FontTexture);
        drop(made);
        drop(made);
        Assert.Equal(new[] { (long)(uint)made }, rig.Host.Calls.Where(c => c.Op == "ui.immediate.release").Select(c => c.Args["id"].AsInt64()));
    }

    // A span can't go through reflection's Invoke: the call goes through a delegate bound to the method.
    private delegate IntPtr CreateRgba(IntPtr device, int width, int height, ReadOnlySpan<byte> rgba);

    /// <summary>
    /// The Classic look draws its window from RynthAi's dashboard snapshot; with the player's client_portal.dat
    /// (RYNTH_FACES_AC_DIR, from DATS here when it is set), its retail pictures become textures on the host.
    /// </summary>
    [Fact]
    public void The_classic_look_draws_and_its_retail_pictures_reach_the_host()
    {
        string? dats = Environment.GetEnvironmentVariable("DATS");
        if (dats != null) Environment.SetEnvironmentVariable("RYNTH_FACES_AC_DIR", dats);
        using var rig = new FacesRig("Classic");
        Assert.Contains("Classic", rig.Windows.Faces);
        rig.Frames(4);
        if (dats != null && File.Exists(Path.Combine(dats, "client_portal.dat")))
        {
            // The pictures are decoded on a worker: frames until the first arrives (the bound only guards a hang).
            var guard = System.Diagnostics.Stopwatch.StartNew();
            while (!rig.Host.Calls.Any(c => c.Op == "ui.immediate.texture" && c.Args["id"].AsInt64() != ImGuiBridge.FontTexture)
                && guard.Elapsed < TimeSpan.FromSeconds(60))
                rig.Frames(1);
            Assert.Contains(rig.Host.Calls, c => c.Op == "ui.immediate.texture" && c.Args["id"].AsInt64() != ImGuiBridge.FontTexture);
            rig.Frames(2);
        }
        rig.Shoot("classic");
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Classic"));
    }

    /// <summary>The faces read the player's enchantments (the Classic look's Buffs tab) and the server's time
    /// from the sidecar's world model.</summary>
    [Fact]
    public void The_faces_read_the_players_enchantments_and_the_server_time_from_the_world_model()
    {
        using var rig = new FacesRig("Classic");
        var player = rig.Plugins.Context.World.Player;
        var hooks = typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.Compatibility.EnchantmentHooks")!;
        uint[] ids = new uint[64], types = new uint[64], keys = new uint[64], cats = new uint[64];
        double[] exp = new double[64];
        float[] vals = new float[64];
        int n = (int)hooks.GetMethod("CopyPlayerStatMods", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .Invoke(null, new object[] { ids, exp, types, keys, vals, cats })!;
        Assert.Equal(Math.Min(64, player.ActiveEnchantments.Count), n);
        Assert.True(n > 0, "the login has enchantments on the player");
        Assert.Equal(player.ActiveEnchantments.Take(n).Select(e => (uint)e.SpellId), ids.Take(n));
        double now = (double)typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.Compatibility.TimeSyncHooks")!
            .GetMethod("GetCurrentServerTime")!.Invoke(null, null)!;
        Assert.Equal(rig.Plugins.Context.ServerTimeNow, now, 3);
    }

    /// <summary>The RynthNav panel: it reads the stand-in RynthNav's status, and a click on it (load the tile, test,
    /// a move) reaches the plugin as a command.</summary>
    [Fact]
    public void The_rynthnav_panel_draws_the_plugins_status_and_a_click_on_it_reaches_the_plugin()
    {
        using var rig = new FacesRig("fakenav.dll", new[] { "RynthNav" });
        Assert.Contains("RynthNav", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakenav: status asked for"), string.Join("\n", rig.Logged));
        var rect = rig.Rect("RynthNav");
        rig.Shoot("rynthnav");
        // Below the face's tabs (about 65 to 90 px down the window): the Go tab, whose Stop is always live.
        bool sent = rig.Sweep(rect, 95, rect[3] - 10, 8, l => l.StartsWith("[Plugin] fakenav: command "));
        Assert.True(sent, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] RynthNav"));
    }

    /// <summary>The world map and the mini map draw the player's place (from the frame facts), with or without the
    /// baked map picture (here none: each says so and draws the rest).</summary>
    [Fact]
    public void The_world_map_and_the_mini_map_draw_the_players_place()
    {
        using var rig = new FacesRig("fakenav.dll", new[] { "WorldMap", "MiniMap" });
        Assert.Contains("World Map", rig.Windows.Faces);
        Assert.Contains("Mini Map", rig.Windows.Faces);
        rig.Frames(6);
        var windows = rig.Host.Windows().Select(w => w["id"].AsInt64()).ToList();
        Assert.Contains(FrameEncoder.WindowId("World Map##face"), windows);
        Assert.Contains(FrameEncoder.WindowId("Mini Map##face"), windows);
        rig.Shoot("world-map");
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] World Map") || l.Contains("[faces] Mini Map"));
    }

    /// <summary>
    /// RynthCore's /rc commands open and close the faces by name, as the player types them: a face opens on
    /// "/rc ui open", is answered in chat, and closes on "/rc ui close"; Settings opens on a tab.
    /// </summary>
    [Fact]
    public void The_players_rc_commands_open_and_close_faces_by_name()
    {
        using var rig = new FacesRig("Nav");
        var ctx = rig.Plugins.Context;
        Assert.DoesNotContain("Radar", rig.Windows.Faces);
        Assert.True(ctx.ActInvokeChatParser("/rc ui open radar"));
        rig.Frames(2);
        Assert.True(RynthCore.Faces.FacesHost.IsOpen("Radar"));
        Assert.Contains(rig.Host.Windows(), w => w["id"].AsInt64() == FrameEncoder.WindowId("Radar##face"));
        Assert.Contains("Radar opened.", rig.Printed);
        Assert.True(ctx.ActInvokeChatParser("/rc ui close Radar"));
        Assert.False(RynthCore.Faces.FacesHost.IsOpen("Radar"));
        Assert.True(ctx.ActInvokeChatParser("/rc settings combat"));
        Assert.True(RynthCore.Faces.FacesHost.IsOpen("Settings"));
        Assert.True(ctx.ActInvokeChatParser("/rc ui toggle Loot Editor"));
        Assert.True(RynthCore.Faces.FacesHost.IsOpen("Loot Editor"));

        // The faces not named at the start are listed and open by name too, and by the engine's own verbs.
        Assert.True(ctx.ActInvokeChatParser("/rc ui list"));
        string list = rig.Printed.Last(l => l.StartsWith("Panels: "));
        foreach (string title in new[] { "Chat", "Skills", "Inventory", "Item Count" })
            Assert.Contains(title, list);
        Assert.True(ctx.ActInvokeChatParser("/rc ui open skills"));
        Assert.True(RynthCore.Faces.FacesHost.IsOpen("Skills"));
        Assert.True(ctx.ActInvokeChatParser("/rc skills hide"));
        Assert.False(RynthCore.Faces.FacesHost.IsOpen("Skills"));
        Assert.True(ctx.ActInvokeChatParser("/rc inventory"));
        Assert.True(RynthCore.Faces.FacesHost.IsOpen("Inventory"));
        Assert.True(ctx.ActInvokeChatParser("/rc ui open chat"));
        Assert.True(RynthCore.Faces.FacesHost.IsOpen("Chat"));
    }

    /// <summary>
    /// Every face the faces carry (a panel class with its own Register) is one /rc ui lists and opens by name, so a
    /// face added to the manifest can't be left out of the list.
    /// </summary>
    [Fact]
    public void Every_carried_face_is_one_the_rc_commands_know()
    {
        var known = RynthCore.Faces.FacesHost.Known.ToHashSet();
        // Faces another face registers beside itself, opened by that face, and the loot window, which isn't here.
        var companions = new HashSet<string> { "DamageDetail", "ChatFilters", "RynthNavArrow", "LootWindow" };
        var carried = typeof(RynthCore.Faces.FacesHost).Assembly.GetTypes()
            .Where(t => t.Namespace == "RynthCore.Engine.ImGuiBackend.Panels" && t.Name.EndsWith("Face")
                && t.GetMethod("Register", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, Type.EmptyTypes) != null)
            .Select(t => t.Name[..^"Face".Length])
            .ToList();
        Assert.NotEmpty(carried);
        Assert.Empty(carried.Where(n => !known.Contains(n) && !companions.Contains(n)));
    }

    /// <summary>
    /// RynthAi switching its dashboard's look ("/rc dashboard classic", a chat line it invokes) opens the Classic
    /// window, and "modern" closes it.
    /// </summary>
    [Fact]
    public void A_plugins_dashboard_command_switches_the_classic_window()
    {
        using var rig = new FacesRig("Nav");
        rig.PluginChat("/rc dashboard classic");
        rig.Frames(2);
        Assert.True(RynthCore.Faces.FacesHost.IsOpen("Classic"));
        Assert.Contains(rig.Host.Windows(), w => w["id"].AsInt64() == FrameEncoder.WindowId("Classic##face"));
        rig.PluginChat("/rc dashboard modern");
        rig.Frames(2);
        Assert.False(RynthCore.Faces.FacesHost.IsOpen("Classic"));
        Assert.DoesNotContain(rig.Host.Windows(), w => w["id"].AsInt64() == FrameEncoder.WindowId("Classic##face"));
    }

    /// <summary>
    /// RynthAi's dashboard window isn't drawn while the faces draw the Classic look in its place, and is again for the
    /// Modern look: RynthAi steps aside by itself only inside the game client, so the sidecar hides it, as rynth-host
    /// stands its own copy of the face in.
    /// </summary>
    [Fact]
    public void Rynthais_dashboard_window_steps_aside_for_the_classic_look()
    {
        using var rig = new FacesRig("fakeai.dll", new[] { "Settings" }, new[] { PluginWindows.Parse("RynthAi window:dashboard 450 20") });
        bool Dashboard() => rig.Host.Windows().Any(w => w["id"].AsInt64() == FrameEncoder.WindowId("RynthAi window:dashboard##surface"));
        rig.PluginChat("/rc dashboard modern");
        rig.Frames(3);
        Assert.True(Dashboard());
        rig.PluginChat("/rc dashboard classic");
        rig.Frames(3);
        Assert.False(Dashboard());
        Assert.Contains(rig.Host.Windows(), w => w["id"].AsInt64() == FrameEncoder.WindowId("Classic##face"));
        rig.PluginChat("/rc dashboard modern");
        rig.Frames(3);
        Assert.True(Dashboard());
    }

    /// <summary>
    /// The dashboard's look reaches RynthAi where RynthAi reads it (line 14 of RynthCore's dashboard state, in the
    /// AppData the plugins see), so its own dashboard steps aside for the Classic look and comes back for the Modern
    /// one, as in the engine, and its tab follows the engine's names for the Classic look's tabs.
    /// </summary>
    [Fact]
    public void The_dashboards_look_reaches_rynthai_where_it_reads_it()
    {
        string profile = Directory.CreateTempSubdirectory("plugin-profile-").FullName;
        string? was = Environment.GetEnvironmentVariable(PluginProfile.EnvironmentVariable);
        Environment.SetEnvironmentVariable(PluginProfile.EnvironmentVariable, profile);
        try
        {
            string state = Path.Combine(profile, "AppData", "Roaming", "RynthCore", "rynthai_avalonia.cache");
            // As RynthAi's DashboardPrefs.ClassicLook reads it.
            string? Look()
            {
                try { return File.ReadAllLines(state) is { Length: > 13 } lines ? lines[13].Trim() : null; }
                catch (IOException) { return null; }
            }
            using var rig = new FacesRig("Nav");
            rig.PluginChat("/rc dashboard classic");
            rig.Frames(2);
            Assert.True(SpinWait.SpinUntil(() => Look() == "classic", TimeSpan.FromSeconds(10)), $"the look RynthAi reads: {Look()}");
            // A tab by the engine's own names for the Classic look's tabs (line 15 keeps it by name).
            rig.PluginChat("/rc dashboard tab monsters");
            rig.Frames(2);
            Assert.True(SpinWait.SpinUntil(() => File.ReadAllLines(state) is { Length: > 14 } l && l[14].Trim() == "monsters", TimeSpan.FromSeconds(10)));
            Assert.Contains("RynthAi dashboard: Classic look, monsters tab.", rig.Printed);
            rig.PluginChat("/rc dashboard modern");
            rig.Frames(2);
            Assert.True(SpinWait.SpinUntil(() => Look() == "modern", TimeSpan.FromSeconds(10)), $"the look RynthAi reads: {Look()}");
        }
        finally { Environment.SetEnvironmentVariable(PluginProfile.EnvironmentVariable, was); }
    }

    /// <summary>
    /// RynthCore's engine's other /rc verbs aren't here: the line is answered so, and never goes to the server as
    /// chat; a line that isn't /rc still reaches the plugins and the server.
    /// </summary>
    [Fact]
    public void Other_rc_commands_are_answered_and_never_sent_and_other_lines_pass()
    {
        using var rig = new FacesRig("Nav");
        var ctx = rig.Plugins.Context;
        int before = rig.Requests.Requests.Count(r => r.Op != "Print");
        Assert.True(ctx.ActInvokeChatParser("/rc vendor list"));
        Assert.Contains(rig.Printed, l => l.StartsWith("/rc vendor isn't available here"));
        Assert.Equal(before, rig.Requests.Requests.Count(r => r.Op != "Print"));
        Assert.Null(ctx.EngineCommand!("hello there"));
        Assert.Null(ctx.EngineCommand!("/ra start"));
    }

    /// <summary>
    /// RynthOracle's Skills, Attributes and Progress tabs: "/rc oracle-skills &lt;tab&gt;" (Oracle sends it at each tab
    /// change) points the Skills face's body that Oracle's window draws under its tabs at that tab, quietly, as the
    /// engine takes it; "off" stops it; another word is answered with the usage.
    /// </summary>
    [Fact]
    public void Oracles_skills_tabs_command_picks_the_skills_body_its_window_draws()
    {
        using var rig = new FacesRig("Skills");
        var ctx = rig.Plugins.Context;
        Type embed = typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.ImGuiBackend.Panels.OracleSkillsEmbed")!;
        int Active() => (int)embed.GetProperty("ActiveTab")!.GetValue(null)!;
        int printed = rig.Printed.Count();
        Assert.True(ctx.ActInvokeChatParser("/rc oracle-skills attrs"));
        Assert.Equal(1, Active());
        Assert.True(ctx.ActInvokeChatParser("/rc oracle-skills progress"));
        Assert.Equal(2, Active());
        Assert.Equal(printed, rig.Printed.Count());
        Assert.True(ctx.ActInvokeChatParser("/rc oracle-skills off"));
        Assert.Equal(-1, Active());
        Assert.True(ctx.ActInvokeChatParser("/rc oracle-skills sideways"));
        Assert.Contains(rig.Printed, l => l.StartsWith("Usage: /rc oracle-skills", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Printed, l => l.StartsWith("/rc oracle-skills isn't available", StringComparison.Ordinal));
    }

    /// <summary>
    /// RynthChat's window: it shows the stand-in RynthChat's lines; a click on its input line gives it the
    /// keyboard, and what the player types there (the host's text and key events) is sent through RynthChat as
    /// the line, which the host's own commands take ("/rc ui open radar" opens the radar); its clipboard is the
    /// host's (a paste, a copy).
    /// </summary>
    [Fact]
    public void The_chat_window_takes_the_players_typing_and_sends_the_line_through_rynthchat()
    {
        using var rig = new FacesRig("fakechat.dll", new[] { "Chat" });
        Assert.Contains("Chat", rig.Windows.Faces);
        rig.Frames(4);
        Assert.True(rig.Logged.Contains("[Plugin] fakechat: scrollback asked for"), string.Join("\n", rig.Logged));
        var capture = typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.ImGuiBackend.Win32Backend")!
            .GetField("ChatCaptureActive")!;
        bool Typing() => (bool)capture.GetValue(null)!;
        var rect = rig.Rect("Chat");
        rig.Shoot("chat");
        // The input line is the window's last row: from the bottom up.
        void Focus()
        {
            bool focused = false;
            for (float y = rect[1] + rect[3] - 6; y > rect[1] + 24 && !focused; y -= 6)
                focused = rig.Sweep(new[] { rect[0], y, rect[2], 7f }, 0, 6, 12, Typing);
            Assert.True(focused, $"{rig.Clicks} clicks; the input line never took the keyboard");
        }
        void Event(string kind, params (string, PluginValue)[] more) =>
            rig.Windows.Handle("ui.immediate.input", PluginValue.Map(more.Prepend(("kind", PluginValue.From(kind))).ToArray()));
        void Key(string key, bool ctrl = false) =>
            Event("key", ("key", PluginValue.From(key)), ("down", PluginValue.From(true)), ("ctrl", PluginValue.From(ctrl)));
        Focus();
        Event("text", ("text", PluginValue.From("/rc ui open radar")));
        Key("enter");
        rig.Frames(2);
        Assert.Contains("[Plugin] fakechat: send /rc ui open radar", rig.Logged);
        Assert.True(RynthCore.Faces.FacesHost.IsOpen("Radar"));
        Assert.False(Typing());

        // The clipboard is the host's: a paste is what the player pasted, a copy goes to the host.
        Focus();
        Event("paste", ("text", PluginValue.From("pasted words")));
        Key("a", ctrl: true);
        Key("c", ctrl: true);
        rig.Frames(2);
        Assert.Contains(rig.Host.Calls, c => c.Op == "ui.immediate.copy" && c.Args["text"].AsString() == "pasted words");
        Key("enter");
        rig.Frames(2);
        Assert.Contains("[Plugin] fakechat: send pasted words", rig.Logged);
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Chat"));
    }

    /// <summary>
    /// The Skills face draws the player's progress from the sidecar's character sheet (the login's
    /// player): every skill the player has, its training and levels, the attributes, level and experience.
    /// </summary>
    [Fact]
    public void The_skills_face_draws_the_players_progress_from_the_character_sheet()
    {
        // With DATS set, the skills' names from client_portal.dat (read on a worker: frames until they're in).
        string? dats = Environment.GetEnvironmentVariable("DATS");
        if (dats != null) Environment.SetEnvironmentVariable("RYNTH_FACES_AC_DIR", dats);
        using var rig = new FacesRig("Skills");
        Assert.Contains("Skills", rig.Windows.Faces);
        rig.Frames(4);
        var faces = typeof(RynthCore.Faces.FacesHost).Assembly;
        if (dats != null)
        {
            // The dat's tables are read once per process: an earlier test may have them in already.
            var tables = faces.GetType("RynthCore.Engine.ImGuiBackend.Panels.SkillDat")!
                .GetField("_tables", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var guard = System.Diagnostics.Stopwatch.StartNew();
            while (tables.GetValue(null) == null && guard.Elapsed < TimeSpan.FromSeconds(60)) rig.Frames(1);
            Assert.NotNull(tables.GetValue(null));
            rig.Frames(2);
        }
        object? p = faces.GetType("RynthCore.Engine.Compatibility.PlayerProgressHooks")!.GetProperty("Current")!.GetValue(null);
        Assert.NotNull(p);
        T F<T>(string name) => (T)p!.GetType().GetField(name)!.GetValue(p)!;
        var ctx = rig.Plugins.Context;
        var sheet = ctx.Sheet();
        foreach (var (id, s) in ctx.World.Player.SkillTable.Where(k => k.Key <= 54))
        {
            Assert.True(F<bool[]>("SkillInTable")[id]);
            Assert.Equal(s.Training, F<uint[]>("SkillClass")[id]);
            Assert.Equal(sheet.SkillBuffed(s), F<int[]>("SkillBuffed")[id]);
        }
        Assert.Equal(sheet.AttributeBuffed(1), F<uint[]>("AttrBuffed")[1]);
        Assert.True(RynthCore.Headless.Host.Objects.ObjectProps.TryGetInt(ctx.World.PlayerObject!, 25, out int level));
        Assert.Equal(level, F<int>("Level"));
        Assert.True(F<int>("Level") > 0);
        rig.Shoot("skills");
        Assert.DoesNotContain(rig.Logged, l => l.Contains("[faces] Skills"));
    }

    /// <summary>
    /// The Skills face with the sidecar's trainer behind it, wired as the sidecar wires them (MirrorRunner): the
    /// player's gestures on the windows noted on the contract (on the test's clock), and the trainer's actions
    /// recorded and never completed. The XP table is a made-up one, the same for the face (its portal.dat tables)
    /// and the host, priced so the listed trained skill's next rank costs a little more than its XP spent; an
    /// untrained skill is listed instead to be trained, for 4 credits. The face lists only that one skill.
    /// </summary>
    private sealed class SkillsRig : IDisposable
    {
        private const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        private static readonly Type Dat = typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.ImGuiBackend.Panels.SkillDat")!;

        public readonly FacesRig Rig = new("Skills");
        /// <summary>What the trainer asked of the host: the action and the stat's id.</summary>
        public readonly List<(string Action, long Id)> Acts = new();
        /// <summary>The contract's clock.</summary>
        public long Now = 1_000_000;
        /// <summary>The skill listed.</summary>
        public readonly uint Skill;
        /// <summary>Its next rank's XP, or its credits to train.</summary>
        public readonly long Cost;
        /// <summary>The trained skill's ranks and XP spent, and the XP table's price of each rank.</summary>
        public readonly uint Ranks, Spent, Step = 1000;
        private readonly object? _was;
        private readonly RynthCore.Headless.Dat.SkillBaseInfo? Extra;

        public SkillsRig(bool untrained)
        {
            HostContext ctx = Rig.Context;
            var me = ctx.World.Player;
            var contract = new HostContract((_, _, _) => { }, (_, _, _) => { }, () => PluginValue.Null,
                new VendorDesk((_, _, _) => { }), () => Now);
            // Wired as MirrorRunner wires them: the host's raise and train requests go to the trainer.
            var trainer = new Trainer((a, args, _) => Acts.Add((a, args["id"].AsInt64())), () => contract.Activated);
            Rig.Slots.Trainer = trainer;
            Rig.Requests.Then = r => trainer.Take(r);
            Rig.Windows.Gesture = contract.NoteGesture;

            if (untrained)
            {
                Skill = Enumerable.Range(1, 54).Select(i => (uint)i).First(i => !me.SkillTable.TryGetValue(i, out var k) || k.Training < 2);
                Cost = 4;
                Extra = new RynthCore.Headless.Dat.SkillBaseInfo(Skill, "Untrained", 2, 1, default) { TrainedCost = (int)Cost, FromDat = true };
            }
            else
            {
                var (id, s) = me.SkillTable.Where(k => k.Key <= 54 && k.Value.Training >= 2).OrderBy(k => k.Key).First();
                (Skill, Ranks, Spent) = (id, s.Ranks, s.Xp);
                Step = Math.Max(Step, s.Xp / (s.Ranks + 1u) + 1);
                Cost = (s.Ranks + 1L) * Step - s.Xp;
            }
            TrainingTests.XpArrays xp = TrainingTests.Arrays(Step);
            TrainingTests.Price(ctx, xp, Extra);

            // The face's portal.dat tables: the same XP, and the one skill. (Read once per process: one being read
            // for an earlier test is let finish first, and what was there is put back after.)
            var faces = typeof(RynthCore.Faces.FacesHost).Assembly;
            Type tablesType = faces.GetType("RynthCore.Engine.ImGuiBackend.Panels.SkillDatTables")!;
            Type entryType = faces.GetType("RynthCore.Engine.ImGuiBackend.Panels.SkillDatEntry")!;
            object tables = Activator.CreateInstance(tablesType)!;
            tablesType.GetField("AttributeXp")!.SetValue(tables, xp.AttributeXp);
            tablesType.GetField("VitalXp")!.SetValue(tables, xp.VitalXp);
            tablesType.GetField("TrainedXp")!.SetValue(tables, xp.TrainedXp);
            tablesType.GetField("SpecializedXp")!.SetValue(tables, xp.SpecializedXp);
            tablesType.GetField("LevelXp")!.SetValue(tables, xp.LevelXp);
            object entry = Activator.CreateInstance(entryType)!;
            entryType.GetField("Id")!.SetValue(entry, Skill);
            entryType.GetField("Name")!.SetValue(entry, untrained ? "Untrained" : "Trained");
            entryType.GetField("TrainedCost")!.SetValue(entry, untrained ? (int)Cost : 4);
            entryType.GetField("SpecializedCost")!.SetValue(entry, 8);
            entryType.GetField("Category")!.SetValue(entry, 2u);
            entryType.GetField("MinLevel")!.SetValue(entry, 1u);
            ((System.Collections.IDictionary)tablesType.GetField("Skills")!.GetValue(tables)!)[Skill] = entry;
            var guard = System.Diagnostics.Stopwatch.StartNew();
            while ((int)Dat.GetField("_queued", Hidden)!.GetValue(null)! == 1 && Dat.GetField("_tables", Hidden)!.GetValue(null) == null
                   && guard.Elapsed < TimeSpan.FromSeconds(60))
                Thread.Sleep(20);
            _was = Dat.GetField("_tables", Hidden)!.GetValue(null);
            Dat.GetField("_tables", Hidden)!.SetValue(null, tables);
        }

        /// <summary>
        /// Clicks up the face's right-hand column, where each row's button is, from the bottom until
        /// <paramref name="done"/> (from the top, the sweep would reach the Attributes tab first).
        /// </summary>
        public bool SweepUp(Func<bool> done)
        {
            float[] rect = Rig.Rect("Skills");
            var column = new[] { rect[0] + rect[2] - 70, rect[1], 70f, rect[3] };
            for (float y = Math.Min(rect[3], 600 - rect[1]) - 8; y > 0; y -= 8)
                if (Rig.Sweep(column, y, y + 1, 8, done)) return true;
            return false;
        }

        /// <summary>The face's raise of the skill for <paramref name="xp"/>, as its buttons ask it (PlayerTraining.Raise).</summary>
        public bool Raise(long xp)
        {
            Type training = typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.Compatibility.PlayerTraining")!;
            object kind = Enum.ToObject(training.GetNestedType("TrainKind", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!, 3u);
            return (bool)training.GetMethod("Raise")!.Invoke(null, new object[] { kind, Skill, (uint)xp, true })!;
        }

        /// <summary>A click on the windows, clear of the face: the player's gesture, now.</summary>
        public void Click()
        {
            Rig.Windows.Handle("ui.immediate.input", Input("down", 5, 5));
            Rig.Windows.Handle("ui.immediate.input", Input("up", 5, 5));
        }

        public void Dispose()
        {
            Dat.GetField("_tables", Hidden)!.SetValue(null, _was);
            Rig.Dispose();
        }
    }

    /// <summary>
    /// A click on the Skills face's raise button (its "+1") raises the skill through the plugin contract: the
    /// click is the player's gesture, and the host's trainer sends character.raise_skill for the skill, once, after
    /// the host checked the price the face showed.
    /// </summary>
    [Fact]
    public void A_click_on_the_skills_faces_raise_button_raises_the_skill_through_the_contract()
    {
        using var skills = new SkillsRig(untrained: false);
        FacesRig rig = skills.Rig;
        rig.Frames(4);
        bool raised = skills.SweepUp(() => skills.Acts.Count > 0);
        rig.Shoot("skills-raise");
        Assert.True(raised, $"{rig.Clicks} clicks; nothing was raised\n" + string.Join("\n", rig.Logged.Distinct().Take(30)));
        Assert.Equal(("character.raise_skill", (long)skills.Skill), Assert.Single(skills.Acts));
        Assert.Contains($"[training] raise skill {skills.Skill} with {skills.Cost:N0} XP", rig.Logged);
        Assert.DoesNotContain(rig.Logged, l => l.StartsWith("[faces] Skills"));
    }

    /// <summary>
    /// The Skills face's Train button asks first; its confirm's Train trains the skill through the plugin contract
    /// (character.train_skill), for the credits the face showed.
    /// </summary>
    [Fact]
    public void The_skills_faces_train_button_trains_the_skill_through_the_contract_once_confirmed()
    {
        using var skills = new SkillsRig(untrained: true);
        FacesRig rig = skills.Rig;
        rig.Frames(4);
        bool Asking() => ImGuiNET.ImGui.IsPopupOpen("", ImGuiNET.ImGuiPopupFlags.AnyPopupId | ImGuiNET.ImGuiPopupFlags.AnyPopupLevel);
        Assert.True(skills.SweepUp(Asking), $"{rig.Clicks} clicks; the train button never asked\n" + string.Join("\n", rig.Logged.Distinct().Take(30)));
        Assert.Empty(skills.Acts);
        rig.Frames(2);
        // The confirm opens beside the click (280 to its left, 8 below, kept on the screen); its Train button is
        // the first thing on the left of its last row (Cancel is beyond the sweep).
        var at = ImGuiNET.ImGui.GetIO().MousePos;
        float x = Math.Clamp(at.X - 280, 0, 800 - 300), y = Math.Clamp(at.Y + 8, 0, 600 - 200);
        float[]? box = rig.Host.Windows().Select(w => w["rect"].AsList().Select(v => (float)v.AsDouble()).ToArray())
            .FirstOrDefault(r => Math.Abs(r[0] - x) <= 3 && Math.Abs(r[1] - y) <= 3);
        Assert.True(box != null, $"no window at ({x}, {y})");
        bool trained = rig.Sweep(new[] { box![0], box[1], Math.Min(box[2], 140f), box[3] }, 4, box[3] - 4, 6, () => skills.Acts.Count > 0);
        rig.Shoot("skills-train");
        Assert.True(trained, $"{rig.Clicks} clicks; nothing was trained\n" + string.Join("\n", rig.Logged.Distinct().Take(30)));
        Assert.Equal(("character.train_skill", (long)skills.Skill), Assert.Single(skills.Acts));
        Assert.Contains($"[training] train skill {skills.Skill} with 4 credits", rig.Logged);
    }

    /// <summary>
    /// The Skills face's raise goes only with a player's gesture behind it, as the plugins' raises: asked with no
    /// click on the windows, or a click more than 30 s before, it sends nothing; a click just before, and it goes.
    /// </summary>
    [Fact]
    public void A_skills_face_raise_with_no_click_behind_it_sends_nothing()
    {
        using var skills = new SkillsRig(untrained: false);
        FacesRig rig = skills.Rig;
        rig.Frames(4);
        Type training = typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.Compatibility.PlayerTraining")!;
        Assert.True((bool)training.GetProperty("Available")!.GetValue(null)!);
        Assert.False(skills.Raise(skills.Cost));
        skills.Click();
        skills.Now += HostContract.ActivationMs + 1;
        Assert.False(skills.Raise(skills.Cost));
        Assert.Empty(skills.Acts);
        Assert.DoesNotContain(rig.Logged, l => l.StartsWith("[training] raise"));
        Assert.Contains($"[faces] Skills: raise Skill {skills.Skill} +1 not sent: SendFailed", rig.Logged);
        skills.Click();
        Assert.True(skills.Raise(skills.Cost));
        Assert.Equal(("character.raise_skill", (long)skills.Skill), Assert.Single(skills.Acts));
    }

    /// <summary>
    /// A raise of more ranks than the host takes at once (100, as for the plugins' Raise), as the face's Max asks it
    /// from low ranks, raises 100 at their own price from the face's numbers: a Max click always does something, and
    /// the next one raises more.
    /// </summary>
    [Fact]
    public void A_skills_face_raise_of_more_than_100_ranks_raises_100_of_them()
    {
        using var skills = new SkillsRig(untrained: false);
        FacesRig rig = skills.Rig;
        rig.Frames(4);
        long asked = (skills.Ranks + 150L) * skills.Step - skills.Spent, hundred = (skills.Ranks + 100L) * skills.Step - skills.Spent;
        Assert.True(rig.Context.World.PlayerObject!.TryGetInt64(2, out long unassigned));
        Assert.True(skills.Ranks + 150 <= 300 && asked <= unassigned, $"150 ranks from {skills.Ranks} cost {asked:N0} XP; {unassigned:N0} unassigned");
        skills.Click();
        Assert.True(skills.Raise(asked), string.Join("\n", rig.Logged.Where(l => l.StartsWith("[faces] Skills"))));
        Assert.Equal(("character.raise_skill", (long)skills.Skill), Assert.Single(skills.Acts));
        Assert.Contains($"[training] raise skill {skills.Skill} with {hundred:N0} XP", rig.Logged);
    }

    /// <summary>
    /// Every face draws in pregame (welcomed at the character list, no player in the world yet), as the sidecar
    /// runs its frames from the login on: none of them holds the frame. (The frames run on a worker; the bound
    /// only guards a hang.)
    /// </summary>
    [Theory]
    [InlineData("ItemTool")]
    [InlineData("Items")]
    [InlineData("Settings")]
    [InlineData("Classic")]
    [InlineData("Skills")]
    public void A_face_draws_in_pregame_without_holding_the_frame(string face)
    {
        using var rig = new FacesRig("fakeai.dll", new[] { face }, pregame: true);
        Assert.DoesNotContain(rig.Plugins.Context.Session.State,
            new[] { RynthCore.Headless.Session.SessionState.EnteringWorld, RynthCore.Headless.Session.SessionState.InWorld });
        Assert.Equal(0u, rig.Plugins.Context.World.Player.Id);
        var frames = Task.Run(() => rig.Frames(10));
        Assert.True(frames.Wait(TimeSpan.FromSeconds(30)), $"{face}: the frames never came back in pregame\n" + string.Join("\n", rig.LoggedNow().Distinct().Take(30)));
        Assert.True(rig.Host.Windows().Count > 0);
        Assert.DoesNotContain(rig.LoggedNow(), l => l.StartsWith("[faces] ") && l.Contains("Draw:"));
    }

    /// <summary>
    /// The item tool's Quick give Amount is a number field taken on Enter: typed, it sends nothing until Enter,
    /// then "giveamount" with the value, once.
    /// </summary>
    [Fact]
    public void The_item_tools_amount_is_sent_on_enter()
    {
        using var rig = new FacesRig("ItemTool");
        rig.Frames(4);
        var rect = rig.Rect("Item Tool");
        // The first number field from the top: the Amount (the chest's re-lock wait is a slider, not typed). Clear of
        // the body's scrollbar on the right, which would scroll the field away from the rows still to come.
        var body = new[] { rect[0], rect[1], rect[2] - 40, rect[3] };
        bool typing = rig.Sweep(body, 24, rect[3] - 10, 6, () => ImGuiNET.ImGui.GetIO().WantTextInput);
        Assert.True(typing, $"{rig.Clicks} clicks; no number field took the keyboard");
        rig.Windows.Handle("ui.immediate.input", PluginValue.Map(("kind", PluginValue.From("text")), ("text", PluginValue.From("7"))));
        rig.Frames(3);
        Assert.DoesNotContain(rig.Logged, l => l.Contains("fakeai: item tool giveamount"));
        rig.Windows.Handle("ui.immediate.input", PluginValue.Map(("kind", PluginValue.From("key")), ("key", PluginValue.From("enter")), ("down", PluginValue.From(true))));
        rig.Frames(1);
        rig.Windows.Handle("ui.immediate.input", PluginValue.Map(("kind", PluginValue.From("key")), ("key", PluginValue.From("enter")), ("down", PluginValue.From(false))));
        rig.Frames(3);
        Assert.Equal(1, rig.Logged.Count(l => l == "[Plugin] fakeai: item tool giveamount 7"));
    }

    /// <summary>
    /// With RynthCore's own cimgui (RYNTH_CIMGUI, or beside the sidecar), a failed ImGui assert is logged and
    /// drawing goes on, as in the engine; ImGui.NET's would end the process (so this only runs with RynthCore's).
    /// </summary>
    [Fact]
    public void An_imgui_assert_is_logged_and_drawing_goes_on_with_rynthcores_cimgui()
    {
        using var rig = new FacesRig("Radar");
        rig.Frames(2);
        if (NativeImGui.Loaded == null) return;   // ImGui.NET's cimgui: an assert here would end the test run
        ImGuiNET.ImGui.SetCurrentContext(rig.Windows.Context);
        ImGuiNET.ImGui.NewFrame();
        ImGuiNET.ImGui.Begin("assert test");
        int v = 0;
        ImGuiNET.ImGui.InputInt("##asserts", ref v, 1, 10, ImGuiNET.ImGuiInputTextFlags.EnterReturnsTrue);
        ImGuiNET.ImGui.End();
        ImGuiNET.ImGui.EndFrame();
        rig.Frames(2);
        Assert.Contains(rig.Logged, l => l.StartsWith("[imgui] assert failed: ") && l.Contains("EnterReturnsTrue"));
    }

    /// <summary>
    /// The host draws icons for a plugin (plugin API GetIconTexture): an item the player carries, asked for by a
    /// plugin's surface, becomes a texture on the host from portal.dat (with DATS set; without the dat, the API is
    /// there and answers "not yet").
    /// </summary>
    [Fact]
    public void A_plugins_icon_comes_from_portal_dat_as_a_texture_on_the_host()
    {
        string? dats = Environment.GetEnvironmentVariable("DATS");
        if (dats != null) Environment.SetEnvironmentVariable("RYNTH_FACES_AC_DIR", dats);
        using var rig = new FacesRig("fakeai.dll", new[] { "Radar" }, new[] { PluginWindows.Parse("RynthAi window:icons 500 300") });
        Assert.Contains("[Plugin] fakeai: the host draws icons", rig.Logged);
        var item = rig.Plugins.Context.World.Inventory().First(o => o.Icon != 0);
        rig.Icon(item.Id);
        rig.Frames(2);
        if (dats == null || !File.Exists(Path.Combine(dats, "client_portal.dat"))) return;
        var guard = System.Diagnostics.Stopwatch.StartNew();
        while (!rig.Logged.Any(l => l.StartsWith("[Plugin] fakeai: icon drawn ")) && guard.Elapsed < TimeSpan.FromSeconds(60))
            rig.Frames(1);
        string drawn = rig.Logged.First(l => l.StartsWith("[Plugin] fakeai: icon drawn "));
        long texture = long.Parse(drawn["[Plugin] fakeai: icon drawn ".Length..]);
        Assert.Contains(rig.Host.Calls, c => c.Op == "ui.immediate.texture" && c.Args["id"].AsInt64() == texture);
        Assert.Contains(rig.Logged, l => l.StartsWith($"[faces] icons: a plugin's first icon is a texture (kind 1, id 0x{item.Id:X8})"));
        rig.Shoot("icon");
    }

    /// <summary>
    /// The Inventory face lists the player's items from the host's world model, and a click on one selects it
    /// (a select request, as the player's click in the engine's face is).
    /// </summary>
    [Fact]
    public void The_inventory_lists_the_players_items_and_a_click_on_one_selects_it()
    {
        string? dats = Environment.GetEnvironmentVariable("DATS");
        if (dats != null) Environment.SetEnvironmentVariable("RYNTH_FACES_AC_DIR", dats);
        using var rig = new FacesRig("Inventory");
        Assert.Contains("Inventory", rig.Windows.Faces);
        var ctx = rig.Plugins.Context;
        var carried = ctx.World.Inventory().Where(o => o.ContainerId == ctx.World.Player.Id && !o.IsContainer).Select(o => o.Id).ToHashSet();
        Assert.NotEmpty(carried);
        rig.Frames(4);
        if (dats != null && File.Exists(Path.Combine(dats, "client_portal.dat")))
        {
            // The retail pictures and the items' icons decode off the frame: wait until no new texture arrives.
            int textures = -1, quiet = 0;
            var guard = System.Diagnostics.Stopwatch.StartNew();
            while (quiet < 20 && guard.Elapsed < TimeSpan.FromSeconds(60))
            {
                rig.Frames(1);
                int now = rig.Host.Calls.Count(c => c.Op == "ui.immediate.texture");
                quiet = now == textures ? quiet + 1 : 0;
                textures = now;
                if (quiet > 0) Thread.Sleep(10);
            }
        }
        var rect = rig.Rect("Inventory");
        rig.Shoot("inventory");
        // Below the title bar's buttons (sort, look, the server's menus).
        bool selected = rig.Sweep(rect, 60, rect[3] - 40, 6, () => carried.Contains(ctx.SelectedId));
        Assert.True(selected, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));

        // Its Drop button drops the selected item: a drop request through the session. Where the button is
        // depends on the look (the retail one with the dat): the sweep tries the bottom bar first (a click on a
        // side pack's slot on the way would move the selected item there, and the face waits for the server),
        // then the lower half, where a click on another of the player's items selects that one instead.
        var owned = ctx.World.Inventory().Select(o => o.Id).ToHashSet();
        rect = rig.Rect("Inventory");
        bool Dropped() => rig.Requests.Requests.Any(r => r.Op == "Drop");
        bool dropped = rig.Sweep(rect, rect[3] - 40, rect[3] - 4, 3, Dropped) || rig.Sweep(rect, rect[3] / 2, rect[3] - 4, 3, Dropped);
        Assert.True(dropped, $"{rig.Clicks} clicks\n" + string.Join("\n", rig.Requests.Requests.Select(r => r.Op).Distinct())
            + "\n" + string.Join("\n", rig.Logged.Distinct().Take(40)));
        Assert.Contains(rig.Requests.Requests.First(r => r.Op == "Drop").U32("item"), owned);
    }

    /// <summary>
    /// RynthAi's dashboard buttons open RynthCore's faces through the plugin API's SetPanelOpen, by every key the
    /// dashboard uses for one (Settings, Monsters for the Damage panel it was retired into, Nav, Loot Editor, Meta,
    /// the maps, Lua, Items, Inventory, Item Count); asking says open or closed, a toggle closes, and a key with
    /// no face here answers -1 and is logged.
    /// </summary>
    [Fact]
    public void A_plugins_panel_buttons_open_the_faces_by_their_keys()
    {
        using var rig = new FacesRig("Radar");
        var opens = new (string Key, string Title)[]
        {
            ("Settings", "Settings"), ("Monsters", "Damage"), ("Nav", "Nav"), ("Loot Editor", "Loot Editor"),
            ("Meta", "Meta"), ("World Map", "World Map"), ("Lua", "Lua"), ("Dungeon Map", "Dungeon Map"),
            ("Items", "Items"), ("Inventory", "Inventory"), ("Item Count", "Item Count"),
        };
        foreach (var (key, title) in opens)
        {
            Assert.False(RynthCore.Faces.FacesHost.IsOpen(title), title);
            rig.Panel(key);
            rig.Frames(2);
            Assert.Contains($"[Plugin] fakeai: panel {key} 2 -> 1", rig.Logged);
            Assert.True(RynthCore.Faces.FacesHost.IsOpen(title), $"{key} opens {title}");
            Assert.Contains(rig.Host.Windows(), w => w["id"].AsInt64() == FrameEncoder.WindowId(RynthCore.Faces.FacesHost.WindowName(title)));
        }
        rig.Panel("Nav", -1);
        rig.Panel("Nav");
        rig.Frames(2);
        Assert.Contains("[Plugin] fakeai: panel Nav -1 -> 1", rig.Logged);
        Assert.Contains("[Plugin] fakeai: panel Nav 2 -> 0", rig.Logged);
        Assert.False(RynthCore.Faces.FacesHost.IsOpen("Nav"));
        rig.Panel("RynthOracle/Main", -1);
        rig.Panel("RynthOracle/Main", 1);
        rig.Frames(1);
        Assert.Contains("[Plugin] fakeai: panel RynthOracle/Main 1 -> -1", rig.Logged);
        Assert.Single(rig.Logged, l => l == "[faces] a plugin asked for the panel \"RynthOracle/Main\", which isn't here");
    }

    /// <summary>The host's side of the contract, for the faces: a vendor, the pages and what is carried, set by a test.</summary>
    private sealed class FakeContract : RynthCore.Faces.IHostContract
    {
        public RynthCore.Faces.VendorFacts? Vendor { get; set; }
        public readonly List<(uint Vendor, List<(uint Id, int Count)> Rows)> Bought = new();
        public readonly Dictionary<string, bool> PageStates = new() { ["inventory"] = false, ["character"] = false };
        public readonly List<(string Page, bool Open)> PageCalls = new();
        public IReadOnlyDictionary<string, bool> Pages => PageStates;
        public uint Dragging { get; set; }

        public bool Buy(uint vendor, IReadOnlyList<(uint Id, int Count)> rows, Action<bool, string> done)
        {
            Bought.Add((vendor, rows.ToList()));
            done(true, "");
            return true;
        }

        public bool SetPage(string page, bool open)
        {
            PageCalls.Add((page, open));
            PageStates[page] = open;
            return true;
        }
    }

    /// <summary>
    /// A vendor item the player drags from the host's vendor window and lets go over the Inventory face opens its
    /// "Buy how many?" box, and its Buy buys through the host (vendor.buy), at the vendor's terms as vendor.info
    /// told them; while it is carried, the face sees it on the pointer.
    /// </summary>
    [Fact]
    public void A_vendor_item_dropped_on_the_inventory_is_bought_through_the_host()
    {
        using var rig = new FacesRig("Inventory");
        const uint vendor = 0x80001000, bread = 0x80001001;
        var host = new FakeContract
        {
            Vendor = new RynthCore.Faces.VendorFacts(vendor, "Tester the Baker", 0.5f, 1.5f, 0, "", 0, 1000,
                new[] { new RynthCore.Faces.VendorRow(bread, "Bread", -1, true, 1, 0, 0x20, 1, 0, 2, 5, false) }),
            Dragging = bread,
        };
        RynthCore.Faces.FacesHost.Contract = host;
        rig.Frames(4);
        Assert.Equal(bread, (uint)typeof(RynthCore.Faces.FacesHost).Assembly
            .GetType("RynthCore.Engine.Compatibility.UiElementHooks")!.GetProperty("CurrentDragObject")!.GetValue(null)!);
        var rect = rig.Rect("Inventory");
        var before = rig.Host.Windows().Select(w => w["id"].AsInt64()).ToHashSet();
        PluginValue Dropped(float x, float y) => PluginValue.Map(("window", PluginValue.From(1L)), ("object", PluginValue.From((long)bread)),
            ("x", PluginValue.From((double)x)), ("y", PluginValue.From((double)y)));
        // The host's ui.dropped: outside every face it is no face's; over the Inventory, the Inventory's.
        rig.Windows.Handle("ui.dropped", Dropped(rect[0] + rect[2] + 50, rect[1] + 20));
        Assert.Contains(rig.Logged, l => l.Contains($"0x{bread:X8} dropped at") && l.EndsWith("no face takes it there"));
        int said = rig.Logged.Count(l => l.EndsWith("no face takes it there"));
        rig.Windows.Handle("ui.dropped", Dropped(rect[0] + rect[2] / 2, rect[1] + rect[3] / 2));
        Assert.Equal(said, rig.Logged.Count(l => l.EndsWith("no face takes it there")));
        host.Dragging = 0;
        rig.Frames(3);
        var box = rig.Host.Windows().Single(w => !before.Contains(w["id"].AsInt64()));
        var at = box["rect"].AsList().Select(v => (float)v.AsDouble()).ToArray();
        rig.Shoot("vendor-buy");
        bool bought = rig.Sweep(at, 4, at[3] - 2, 4, () => host.Bought.Count > 0);
        Assert.True(bought, $"{rig.Clicks} clicks");
        Assert.Equal(vendor, host.Bought[0].Vendor);
        Assert.Equal(bread, host.Bought[0].Rows[0].Id);
        Assert.True(host.Bought[0].Rows[0].Count >= 1);
    }

    /// <summary>
    /// With the faces on, a plugin's own windows get the player's colour theme and the engine's fonts as the faces
    /// draw with them (GetUiColor, GetUiFont), so RynthAi's windows look like the faces beside them; an unknown
    /// token answers nothing.
    /// </summary>
    [Fact]
    public void A_plugins_windows_get_the_faces_theme_and_fonts()
    {
        using var rig = new FacesRig("Radar");
        rig.Frames(2);
        rig.Remote("theme", "");
        string text = RynthCore.Faces.FacesHost.ThemeColor(0).ToString("X8"), accent = RynthCore.Faces.FacesHost.ThemeColor(2).ToString("X8");
        string want = $"[Plugin] fakeai: theme True text 0x{text} accent 0x{accent} unknown 0x00000000 font True unknown font False";
        Assert.True(rig.Logged.Contains(want), want + " not in:\n" + string.Join("\n", rig.Logged.Where(l => l.Contains("fakeai"))));
        Assert.NotEqual(text, accent);
    }

    /// <summary>
    /// The engine's own panels by RynthCore's numbers (the Inventory face's "AC's own inventory", a plugin's panel
    /// buttons) open and close the host's pages (retail_ui.open, close); a page the host lacks is not asked for.
    /// </summary>
    [Fact]
    public void The_engines_panel_numbers_open_and_close_the_hosts_pages()
    {
        using var rig = new FacesRig("Radar");
        var host = new FakeContract();
        RynthCore.Faces.FacesHost.Contract = host;
        var panels = typeof(RynthCore.Faces.FacesHost).Assembly.GetType("RynthCore.Engine.Compatibility.AcPanels")!;
        var op = panels.GetNestedType("Op")!;
        bool Enqueue(uint id, string mode) => (bool)panels.GetMethod("Enqueue")!.Invoke(null, new[] { id, Enum.Parse(op, mode) })!;
        Assert.True((bool)panels.GetProperty("CanToggle")!.GetValue(null)!);
        Assert.True(Enqueue(7, "Toggle"));
        Assert.True(Enqueue(11, "Open"));
        Assert.True(Enqueue(7, "Toggle"));
        Assert.False(Enqueue(13, "Open"), "the host has no spellbook page");
        Assert.False(Enqueue(99, "Open"), "no such panel");
        Assert.Equal(new[] { ("inventory", true), ("character", true), ("inventory", false) }, host.PageCalls);
    }

    /// <summary>
    /// The host's link answers the faces: vendor.info read into the open vendor (its rates, its currency, what can be
    /// paid, each stock row), retail_ui.pages into the pages, and the frame fact drag into what is carried.
    /// </summary>
    [Fact]
    public void The_hosts_vendor_pages_and_drag_are_read_from_the_contract()
    {
        var row = PluginValue.Map(("id", PluginValue.From(0x80001001L)), ("name", PluginValue.From("Bread")), ("price", PluginValue.From(3L)),
            ("amount", PluginValue.From(3L)), ("unlimited", PluginValue.False), ("wcid", PluginValue.From(258L)), ("icon", PluginValue.From(0x06001234L)),
            ("type", PluginValue.From(32L)), ("stack", PluginValue.From(1L)), ("max_stack", PluginValue.From(1L)), ("value", PluginValue.From(2L)),
            ("burden", PluginValue.From(5L)), ("pack_slot", PluginValue.False));
        var info = PluginValue.Map(("id", PluginValue.From(0x80001000L)), ("name", PluginValue.From("Tester")),
            ("buy_rate", PluginValue.From(0.5)), ("sell_rate", PluginValue.From(1.5)),
            ("currency", PluginValue.Map(("wcid", PluginValue.From(20630L)), ("name", PluginValue.From("Trade Note")), ("server_count", PluginValue.From(7L)))),
            ("money", PluginValue.From(7L)),
            ("buys", PluginValue.Map(("types", PluginValue.From(32L)), ("min_value", PluginValue.Null), ("max_value", PluginValue.Null), ("magic", PluginValue.True))),
            ("stock", PluginValue.List(row)), ("buy_list", PluginValue.EmptyList), ("sell_list", PluginValue.EmptyList));
        var v = HostContract.ReadVendor(info)!;
        Assert.Equal((0x80001000u, "Tester", 0.5f, 1.5f, 20630u, "Trade Note", 7, 7L), (v.Id, v.Name, v.BuyRate, v.SellRate, v.CurrencyWcid, v.CurrencyName, v.ServerCount, v.Money));
        Assert.Equal(new RynthCore.Faces.VendorRow(0x80001001, "Bread", 3, false, 258, 0x06001234, 32, 1, 1, 2, 5, false), v.Stock.Single());
        Assert.Null(HostContract.ReadVendor(PluginValue.Null));
        var pages = HostContract.ReadPages(PluginValue.Map(("inventory", PluginValue.True), ("map", PluginValue.False)));
        Assert.Equal(new Dictionary<string, bool> { ["inventory"] = true, ["map"] = false }, pages);
        Assert.Equal(0x80001001u, HostContract.Drag(PluginValue.Map(("drag", PluginValue.Map(("object", PluginValue.From(0x80001001L)))))));
        Assert.Equal(0u, HostContract.Drag(PluginValue.Map(("drag", PluginValue.Null))));
    }

    /// <summary>
    /// An item the player drags from the host's windows over a plugin's own ImGui drop target (RynthAi's Mini Remote
    /// slots) reaches it as RynthCore's item drag does in the engine: carried over the slot, nothing is taken; let go
    /// over it, the slot takes it; a drag given up while over it leaves it be.
    /// </summary>
    [Fact]
    public void An_item_dragged_from_the_host_drops_into_a_plugins_own_slot_only_when_let_go_there()
    {
        using var rig = new FacesRig("fakeai.dll", new[] { "Radar" }, new[] { PluginWindows.Parse("RynthAi window:slot 500 300") });
        var host = new FakeContract();
        RynthCore.Faces.FacesHost.Contract = host;
        rig.Frames(3);
        string at = rig.Logged.Single(l => l.StartsWith("[Plugin] fakeai: slot at "))["[Plugin] fakeai: slot at ".Length..];
        float[] xy = at.Split(' ').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        string Took(uint item) => $"[Plugin] fakeai: slot took 0x{item:X8}";

        // Carried over the slot: nothing is taken.
        const uint dagger = 0x80000061, bread = 0x80000060;
        host.Dragging = dagger;
        rig.Windows.Handle("ui.immediate.input", Input("move", xy[0], xy[1]));
        rig.Frames(4);
        Assert.DoesNotContain(Took(dagger), rig.Logged);

        // Let go over it: the slot takes it.
        rig.Windows.Handle("ui.dropped", PluginValue.Map(("window", PluginValue.From(1L)), ("object", PluginValue.From((long)dagger)),
            ("x", PluginValue.From((double)xy[0])), ("y", PluginValue.From((double)xy[1]))));
        host.Dragging = 0;
        rig.Frames(3);
        Assert.Single(rig.Logged, l => l == Took(dagger));

        // Carried over it again and given up there (the host took it, or Escape): nothing is taken.
        host.Dragging = bread;
        rig.Windows.Handle("ui.immediate.input", Input("move", xy[0], xy[1]));
        rig.Frames(4);
        host.Dragging = 0;
        rig.Frames(3);
        Assert.DoesNotContain(Took(bread), rig.Logged);
    }

    /// <summary>The plugin API's DropTarget, as a plugin window calls it each frame (UnreachedSlotTests has the other unreached slots).</summary>
    [Fact]
    public unsafe void An_object_let_go_of_over_a_plugin_windows_drop_target_is_that_plugins_once()
    {
        var host = new Host();
        using var windows = new PluginWindows(host.Send, Array.Empty<PluginWindows.Surface>());
        uint carried = 0x80001001;
        windows.Carried = () => carried;
        var drop = (delegate* unmanaged[Cdecl]<byte*, float, float, float, float, int, int*, uint>)windows.DropSlot;
        uint Target(string window, int flags, out int dragging)
        {
            byte[] name = System.Text.Encoding.UTF8.GetBytes(window + "\0");
            int d;
            uint got;
            fixed (byte* n = name) got = drop(n, 100, 100, 200, 150, flags, &d);
            dragging = d;
            return got;
        }
        Assert.Equal(0u, Target("Loot", 1, out int dragging));
        Assert.Equal(1, dragging);
        Assert.Equal(0u, Target("Closed", 0, out _));
        windows.Frame(1.0 / 30);
        PluginValue Dropped(double x, double y) => PluginValue.Map(("window", PluginValue.From(1L)),
            ("object", PluginValue.From((long)carried)), ("x", PluginValue.From(x)), ("y", PluginValue.From(y)));
        // Over a rect that isn't accepting, or outside every rect: not a plugin's.
        windows.Handle("ui.dropped", Dropped(300, 300));
        Assert.Equal(0u, Target("Loot", 1, out _));
        windows.Handle("ui.dropped", Dropped(150, 120));
        Assert.Equal(carried, Target("Loot", 1, out _));
        Assert.Equal(0u, Target("Loot", 1, out _));
        carried = 0;
        Target("Loot", 1, out dragging);
        Assert.Equal(0, dragging);
    }

    /// <summary>
    /// A script window (the engine's display lists, API v71) a plugin submits with RynthSort's own writer is drawn as
    /// the engine draws it, and a press of its button comes back to the plugin through UiPollEvents.
    /// </summary>
    [Fact]
    public void A_plugins_script_window_is_drawn_and_its_button_press_comes_back_to_it()
    {
        using var rig = new FacesRig("fakeui.dll", new[] { "Chat" });
        rig.Plugins.LoginComplete();
        rig.Frames(6);
        Assert.Contains("[Plugin] fakeui: script windows True", rig.Logged);
        string key = RynthCore.Faces.FacesHost.Registered.Single(t => t.Contains("FakeUi", StringComparison.Ordinal));
        Assert.True(RynthCore.Faces.FacesHost.IsOpen(key), "the window it asked to be shown is open");
        // A script window shows its own title; its face is its key.
        float[] rect = rig.RectOf($"Stand-in UI###{key}##face");
        Assert.True(rig.Sweep(rect, 30, rect[3], 20, l => l == "[Plugin] fakeui: pressed 1"), string.Join("\n", rig.Logged));
    }
}
