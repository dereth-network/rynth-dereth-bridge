// The faces' host in the sidecar: what the facade answers from, and the faces' windows.
//
// The sidecar sets the hooks (the plugins' exports, the player's pose, the log, the font upload), then
// each frame steps the data hub after its plugins' tick and draws the open faces inside its ImGui frame.

using System;
using System.Collections.Generic;
using System.Numerics;
using ImGuiNET;
using RynthCore.Engine.ImGuiBackend;
using RynthCore.Engine.ImGuiBackend.Panels;
using RynthCore.Engine.UI;

namespace RynthCore.Faces;

/// <summary>The player's pose, as the pose snapshot answers it.</summary>
public readonly record struct Pose(uint Cell, float X, float Y, float Z, float Qw, float Qz, bool HeadingValid, float Heading);

/// <summary>A loaded plugin: its display name and its exports by name.</summary>
public sealed record PluginExports(string Name, IReadOnlyDictionary<string, IntPtr> Exports);

public static partial class FacesHost
{
    private sealed class Face
    {
        public required string Title;
        public required PanelSpec Spec;
        public required Func<IImGuiPanel> Factory;
        public IImGuiPanel? Instance;
        public int Index;
        public bool Open;
        public bool Failed;
        /// <summary>Where its window belongs, and the size it was last drawn at.</summary>
        public readonly WindowPlace Place = new();
        public Vector2? Size;
    }

    private static readonly Dictionary<string, Face> Faces = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> Order = new();
    /// <summary>The faces' fonts and windows were made in the current ImGui context, since the last
    /// <see cref="Stop"/>.</summary>
    private static bool _started;

    /// <summary>One line for the sidecar's log (the faces' own log lines and the stubs' "not available").</summary>
    public static Action<string>? Log { get; set; }
    /// <summary>The loaded plugins and their exports, which the faces' data sources call.</summary>
    public static Func<IReadOnlyList<PluginExports>>? Plugins { get; set; }
    /// <summary>The player's pose, from the frame facts; null while unknown.</summary>
    public static Func<Pose?>? PlayerPose { get; set; }
    /// <summary>Called when the faces replace the font atlas, so it is uploaded again.</summary>
    public static Action? FontsChanged { get; set; }
    /// <summary>The loaded cimgui module, where the native text editor is looked up.</summary>
    public static IntPtr NativeImGui { get; set; }
    /// <summary>Prints a line in the host's chat window, in a chat colour; null: nowhere to print.</summary>
    public static Action<string, int>? Print { get; set; }

    /// <summary>Client pixels per logical unit.</summary>
    public static float FontScale { get; set; } = 1f;

    /// <summary>
    /// Where a face's window first opens when it names no place of its own: here with no other face open, each
    /// other one open moving it 30 down and right (the engine's cascade). It is drawn on the screen wherever it is.
    /// </summary>
    public static Vector2 FirstAt { get; set; } = new(40, 40);

    /// <summary>
    /// The window a plugin is drawing now, inside the host's frame (null outside it): a settings drawer's body
    /// is drawn only there, as the engine draws one only inside a panel.
    /// </summary>
    public static string? PluginDrawing { get; set; }

    private static bool _drawerFailSaid;

    /// <summary>
    /// The body of a dashboard drawer that shows the Settings rows ("ranges", "patrol", "pinned"; RynthAi's
    /// own dashboard asks for them, plugin API v90 RenderSettingsDrawer) at the cursor, <paramref name="width"/>
    /// wide and at most <paramref name="room"/> tall (0: its own height); <paramref name="pinList"/> opens My
    /// settings' list of settings to pin. Returns the height it wants, -1 for another key or outside a
    /// plugin's drawing.
    /// </summary>
    public static float DrawSettingsDrawer(string key, float width, float room, bool pinList)
    {
        if (PluginDrawing == null || !_started) return -1f;
        bool drawing = Drawing;
        string? title = ImGuiPanelHost.DrawingTitle;
        Drawing = true;
        ImGuiPanelHost.DrawingTitle = PluginDrawing;
        try { return SettingsDrawerBodies.Draw(key, width, MathF.Max(0f, room), pinList); }
        catch (Exception e)
        {
            if (!_drawerFailSaid)
            {
                _drawerFailSaid = true;
                Say($"[faces] settings drawer {key}: {e.GetType().Name}: {e.Message}");
            }
            return -1f;
        }
        finally
        {
            Drawing = drawing;
            ImGuiPanelHost.DrawingTitle = title;
        }
    }

    /// <summary>The place and size the faces asked for their windows, applied when each next draws.</summary>
    private static readonly Dictionary<string, (Vector2? Pos, Vector2? Size)> Pending = new();

    internal static void RequestPos(string title, Vector2 pos) =>
        Pending[title] = (pos, Pending.TryGetValue(title, out var p) ? p.Size : null);

    internal static void RequestSize(string title, Vector2 size) =>
        Pending[title] = (Pending.TryGetValue(title, out var p) ? p.Pos : null, size);

    /// <summary>
    /// An icon (kind 0, a 0x06 id), object (1, its icon with underlay and overlay), spell (2), retail picture (3)
    /// or retail font sheet (4) as an ImGui texture, for a plugin's own drawing (plugin API v90 GetIconTexture,
    /// as the engine answers it); 0 while it is being made (ask again next frame) or outside a plugin's drawing.
    /// </summary>
    public static IntPtr GetIconTexture(int kind, uint id)
    {
        if (kind is < 0 or > 4 || id == 0 || !_started || (PluginDrawing == null && !Drawing)) return IntPtr.Zero;
        try
        {
            IntPtr texture;
            if (kind == 3) texture = RetailSprites.TryGet(id, out IntPtr sprite) ? sprite : IntPtr.Zero;
            else if (kind == 4) texture = RetailSprites.TryGetFontSheet(id, out IntPtr sheet) ? sheet : IntPtr.Zero;
            else texture = ScriptIcons.TryGet((RynthCore.Engine.UI.ScriptWindows.ScriptIconKind)kind, id, out IntPtr icon) ? icon : IntPtr.Zero;
            if (texture != IntPtr.Zero && !_iconSaid)
            {
                // Once a session: a plugin's icons do reach the host (a run's log says so).
                _iconSaid = true;
                Say($"[faces] icons: a plugin's first icon is a texture (kind {kind}, id 0x{id:X8})");
            }
            return texture;
        }
        catch { return IntPtr.Zero; }
    }

    private static bool _iconSaid;

    /// <summary>How far a face's own drag handle moved its window this frame.</summary>
    internal static Vector2 PendingDrag;

    /// <summary>True while the faces draw: the data hub's export lookups are refused then, as in the engine.</summary>
    internal static bool Drawing { get; private set; }

    /// <summary>The faces registered, by title.</summary>
    public static IReadOnlyList<string> Registered => Order;

    internal static void Say(string line) => Log?.Invoke(line);

    /// <summary>
    /// The faces another face opens itself, registered with it, as the engine registers them together:
    /// Damage opens Monster Detail on the monster chosen, and Chat its filters.
    /// </summary>
    private static readonly Dictionary<string, string[]> Companions = new()
    {
        ["Damage"] = new[] { "DamageDetail" },
        ["Chat"] = new[] { "ChatFilters" },
    };

    /// <summary>
    /// Register the faces named (by their class, "Meta" for MetaFace), and the faces they open themselves,
    /// and add the faces' fonts to the current ImGui context's atlas. Inside the ImGui context, before the
    /// first frame. Returns the titles of the faces named, which the host opens.
    /// </summary>
    public static IReadOnlyList<string> Start(IEnumerable<string> faces)
    {
        Generated.NotAvailable.Sink = Say;
        if (!_started)
        {
            // The fonts go into this context's atlas.
            _started = true;
            try { ImGuiFonts.Build(ImGui.GetIO(), FontScale); }
            catch (Exception e) { Say($"[faces] fonts: {e.GetType().Name}: {e.Message}"); }
        }
        // The chat input line's keys, hooked up as the engine does at its start.
        RynthCore.Engine.UI.Data.ChatModel.InstallInput();
        var named = new List<string>();
        foreach (string name in faces)
        {
            int before = Order.Count;
            if (!RegisterFace(name, out string? title)) continue;
            // A config that opens the Classic window asks for the Classic look.
            if (name == "Classic") RynthAiDashboardState.SetClassic(true);
            // The face named opens (its Title, else the first window its Register added); what its Register adds
            // beside it (the RynthNav arrow) opens when asked.
            if (title != null && Faces.ContainsKey(title)) named.Add(title);
            else if (Order.Count > before) named.Add(Order[before]);
            foreach (string companion in Companions.GetValueOrDefault(name, Array.Empty<string>()))
                RegisterFace(companion, out _);
        }
        // The dashboard's Classic look is a window here: registered always (after the faces named, which keep
        // their places), open while the look is Classic (RynthCore keeps it across sessions; /rc dashboard
        // switches it).
        if (!Faces.ContainsKey(ClassicFace.Title)) RegisterFace("Classic", out _);
        return named;
    }

    /// <summary>
    /// The faces whose registration upstream sits in a file the faces don't carry, registered as it does:
    /// the Tracker (RynthTracker's) with its spec from P1Faces.Register, and the Classic look, which the engine
    /// draws inside its own dashboard face (not carried).
    /// </summary>
    private static readonly Dictionary<string, Action> Registrars = new()
    {
        ["Classic"] = () => ImGuiPanelHost.Register(ClassicFace.Title,
            new PanelSpec(new Vector2(400, 520), new Vector2(300, 200)), () => new ClassicFace()),
        ["Tracker"] = () => ImGuiPanelHost.Register("Tracker",
            new PanelSpec(new Vector2(165, 190), new Vector2(60, 20), Background: 0, GripInBody: true),
            () => new TrackerFace()),
    };

    private static bool RegisterFace(string name, out string? title)
    {
        var type = typeof(FacesHost).Assembly.GetType($"RynthCore.Engine.ImGuiBackend.Panels.{name}Face");
        title = type?.GetField("Title", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null) as string;
        if (Registrars.TryGetValue(name, out Action? registrar))
        {
            registrar();
            return true;
        }
        var register = type?.GetMethod("Register", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, Type.EmptyTypes);
        if (register == null)
        {
            Say($"[faces] no face called {name} here");
            return false;
        }
        register.Invoke(null, null);
        return true;
    }

    /// <summary>
    /// The faces' ImGui context is about to go: each open face is closed and the faces are forgotten; the
    /// next <see cref="Start"/> registers them and builds the fonts again in its context. (A new context can reuse the old one's
    /// address, so the host is told, not left to notice.)
    /// </summary>
    public static void Stop()
    {
        foreach (Face f in Faces.Values)
            if (f.Open) Close(f.Title);
        Faces.Clear();
        Order.Clear();
        RetailSprites.Shutdown();
        WorldMapTiles.Shutdown();
        ScriptIcons.Shutdown();
        _iconSaid = false;
        RynthCore.Engine.ImGuiBackend.Win32Backend.ChatCaptureActive = false;
        Objects = null;
        Items = null;
        Training = null;
        Contract = null;
        Casting = null;
        PluginWindow = null;
        PluginWindows = null;
        Print = null;
        Textures = null;
        Pending.Clear();
        _started = false;
    }

    /// <summary>A face's Register: kept for <see cref="Open"/>.</summary>
    internal static void Register(string title, PanelSpec spec, Func<IImGuiPanel> factory)
    {
        if (!Faces.ContainsKey(title)) Order.Add(title);
        Faces[title] = new Face { Title = title, Spec = spec, Factory = factory, Index = Order.IndexOf(title) };
    }

    /// <summary>Open a face by its title (its window shows from the next frame).</summary>
    public static bool Open(string title)
    {
        if (!Faces.TryGetValue(title, out var f)) return false;
        f.Open = true;
        return true;
    }

    /// <summary>Close a face: it unsubscribes from its sources.</summary>
    public static void Close(string title)
    {
        if (!Faces.TryGetValue(title, out var f) || !f.Open) return;
        f.Open = false;
        try { f.Instance?.OnHidden(); }
        catch (Exception e) { Say($"[faces] {title}: OnHidden: {e.Message}"); }
    }

    private static readonly Dictionary<string, string> DisplayTitles = new();

    internal static void SetDisplayTitle(string title, string display)
    {
        if (string.IsNullOrEmpty(display) || display == title) DisplayTitles.Remove(title);
        else DisplayTitles[title] = display;
    }

    /// <summary>
    /// The face's ImGui window name: its title, or the display title it shows (the engine's Damage face shows
    /// "Monsters") with the title kept as its ID.
    /// </summary>
    public static string WindowName(string title) =>
        DisplayTitles.TryGetValue(title, out string? display) ? $"{display}###{title}##face" : title + "##face";

    /// <summary>Whether a face is registered for the title.</summary>
    public static bool HasFace(string title) => Faces.ContainsKey(title);

    /// <summary>A face added while running goes: closed, then forgotten.</summary>
    internal static void Unregister(string title)
    {
        Close(title);
        if (Faces.Remove(title)) Order.Remove(title);
        DisplayTitles.Remove(title);
    }

    /// <summary>Whether a face is open.</summary>
    public static bool IsOpen(string title) => Faces.TryGetValue(title, out var f) && f.Open;

    /// <summary>The data hub's step: the sources poll the plugins' exports. After the plugins' tick, outside the frame.</summary>
    public static void Step()
    {
        uint select = PendingSelect;
        PendingSelect = 0;
        if (select != 0) Objects?.Select(select);
        RynthCore.Engine.UI.Data.UiDataHub.Step();
        // The Inventory's model: its item action, watched, and its capture of the packs (only while the player is
        // in the world and not portaling, as the engine holds it through a world transition).
        if (Objects is { InWorld: true, Portaling: false })
        {
            Ticking = true;
            try { RynthCore.Engine.Compatibility.InventoryModel.MainThreadTick(); }
            catch (Exception e) { Log?.Invoke($"[faces] inventory: {e.GetType().Name}: {e.Message}"); }
            finally { Ticking = false; }
        }
    }

    /// <summary>True while the step runs what the engine runs on the client's main thread (the inventory's tick).</summary>
    public static bool Ticking { get; private set; }

    /// <summary>The plugins were unloaded: the faces' sources let go of their exports.</summary>
    public static void Unloaded() => RynthCore.Engine.Plugins.PluginManager.RaiseUnloaded();

    /// <summary>
    /// The dashboard's look is Classic: the faces' Classic window draws RynthAi's dashboard, and RynthAi's own window
    /// steps aside for it. RynthAi steps aside by itself only inside the game client; outside it the host hides its
    /// window, as rynth-host stands its own copy of the face in.
    /// </summary>
    public static bool ClassicLook => _started && RynthAiDashboardState.Classic;

    /// <summary>Each open face in a window of its own. Inside the ImGui frame.</summary>
    public static void Draw()
    {
        Drawing = true;
        try
        {
            ApplyPendingPanels();
            SyncClassic();
            // The retail pictures and map tiles read since the last frame become textures, before anything draws.
            RetailSprites.BeginFrame(IntPtr.Zero);
            WorldMapTiles.BeginFrame(IntPtr.Zero);
            ScriptIcons.BeginFrame(IntPtr.Zero);
            foreach (string title in Order)
            {
                Face f = Faces[title];
                if (!f.Open || f.Failed) continue;
                DrawFace(f);
            }
            // A drawer body not drawn for a while lets its sources go (after the panels, as the engine).
            SettingsDrawerBodies.EndFrame();
        }
        finally { Drawing = false; }
    }

    private static void DrawFace(Face f)
    {
        if (f.Instance == null)
        {
            try
            {
                f.Instance = f.Factory();
                f.Instance.OnShown();
            }
            catch (Exception e)
            {
                f.Failed = true;
                Say($"[faces] {f.Title} would not start: {e.GetType().Name}: {e.Message}");
                return;
            }
        }
        Vector2 min = (f.Instance.MinSize ?? f.Spec.MinSize) * FontScale;
        Vector2 lastSize = f.Size ?? Vector2.Max(f.Spec.DefaultSize * FontScale, min);
        // Where it first opens, as the engine places a panel; then on the screen, wherever it belongs.
        if (!f.Place.IsSet) f.Place.SetHome(FirstHome(f, lastSize));
        if (f.Place.Before(lastSize, ImGui.GetIO().DisplaySize) is { } at) ImGui.SetNextWindowPos(at);
        ImGui.SetNextWindowSize(Vector2.Max(f.Spec.DefaultSize * FontScale, min), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(min, new Vector2(float.MaxValue, float.MaxValue));
        if (Pending.Remove(f.Title, out var asked))
        {
            if (asked.Pos is { } pos) ImGui.SetNextWindowPos(pos * FontScale);
            if (asked.Size is { } size) ImGui.SetNextWindowSize(Vector2.Max(size * FontScale, min));
        }
        bool open = true;
        // A display title shows another label; "###" keeps the window's ID the face's.
        string label = WindowName(f.Title);
        // An edge-to-edge face (the Radar, Sense, the Spell Bar) fills its window: no padding, and its body never
        // scrolls, as the engine draws it.
        bool edge = f.Spec.EdgeToEdge;
        if (edge) ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        bool shown = ImGui.Begin(label, ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings);
        if (shown)
        {
            ImGui.BeginChild("##body", Vector2.Zero, ImGuiChildFlags.AlwaysUseWindowPadding,
                edge ? ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None);
            ImGuiPanelHost.DrawingTitle = f.Title;
            try { f.Instance.Draw(); }
            catch (Exception e) { Say($"[faces] {f.Title}: Draw: {e}"); }
            finally { ImGuiPanelHost.DrawingTitle = null; }
            ImGui.EndChild();
            if (PendingDrag != Vector2.Zero) ImGui.SetWindowPos(ImGui.GetWindowPos() + PendingDrag);
        }
        PendingDrag = Vector2.Zero;
        f.Place.After(ImGui.GetWindowPos());
        f.Size = ImGui.GetWindowSize();
        ImGui.End();
        if (edge) ImGui.PopStyleVar();
        if (!open)
        {
            Close(f.Title);
            // The Classic window's close is the Modern look, as the engine's dashboard has it.
            if (f.Title == ClassicFace.Title) RynthAiDashboardState.SetClassic(false);
        }
    }

    /// <summary>
    /// Where a face's window first opens (client px), in the engine's order: the face's own first spot (a script
    /// window's), its corner of the screen, the middle of the screen, else the cascade from <see cref="FirstAt"/>
    /// by how many other faces are open.
    /// </summary>
    private static Vector2 FirstHome(Face f, Vector2 size)
    {
        Vector2 display = ImGui.GetIO().DisplaySize;
        bool known = display.X > 1 && display.Y > 1;
        if (f.Spec.DefaultPos is { } pos) return pos * FontScale;
        if (known && f.Spec.OpenCorner != PanelCorner.None)
        {
            float m = 8f * FontScale;
            PanelCorner c = f.Spec.OpenCorner;
            float x = c is PanelCorner.TopRight or PanelCorner.BottomRight ? display.X - size.X - m
                : c is PanelCorner.Top or PanelCorner.Bottom ? (display.X - size.X) * 0.5f : m;
            float y = c is PanelCorner.BottomLeft or PanelCorner.BottomRight or PanelCorner.Bottom ? display.Y - size.Y - m : m;
            return Vector2.Max(Vector2.Zero, new Vector2(x, y));
        }
        if (known && f.Spec.OpenCentered) return Vector2.Max(Vector2.Zero, (display - size) * 0.5f);
        int others = 0;
        foreach (Face o in Faces.Values)
            if (o != f && o.Open && !o.Failed && o.Place.IsSet) others++;
        return FirstAt + new Vector2(30, 30) * others;
    }

    // ── script windows (API v71) ──────────────────────────────────────────

    /// <summary>UiSubmit for the plugin named <paramref name="plugin"/>: its whole window set, as the engine takes it.</summary>
    public static unsafe int ScriptSubmit(string plugin, byte* data, int length) =>
        RynthCore.Engine.UI.ScriptWindows.ScriptWindowRegistry.Submit(RynthCore.Engine.Plugins.PluginManager.Named(plugin), data, length);

    /// <summary>UiPollEvents for the plugin named <paramref name="plugin"/>: its windows' events, whole ones only.</summary>
    public static unsafe int ScriptPollEvents(string plugin, byte* buffer, int capacity, int* remaining) =>
        RynthCore.Engine.UI.ScriptWindows.ScriptWindowRegistry.PollEvents(RynthCore.Engine.Plugins.PluginManager.Named(plugin), buffer, capacity, remaining);

    /// <summary>UiGetInfo: the script windows' metrics, up to the size the caller's struct says.</summary>
    public static unsafe int ScriptInfo(IntPtr info) =>
        RynthCore.Engine.UI.ScriptWindows.ScriptWindowRegistry.GetInfo((RynthCore.Engine.Plugins.UiInfoNative*)info);
}
