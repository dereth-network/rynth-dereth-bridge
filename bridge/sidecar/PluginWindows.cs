// ============================================================================
//  rynth-sidecar - PluginWindows.cs
//  The plugins' own windows, drawn in the host of the plugin contract: a renderer-less ImGui
//  (RemotePlugin.ImGui's bridge) whose context the plugins get in their API table. Each frame,
//  after the plugins' tick, the plugins draw (RynthPluginRender), and each configured surface
//  (RynthPluginRenderEmbed: "window:dashboard" and so on) is drawn into a frameless window of
//  its own, as the engine hosts it, at the size it asks for; the bridge sends the frame as
//  ui.immediate.frame. The host's ui.immediate.screen and ui.immediate.input go into ImGui.
//
//  The plugins bind ImGui.NET to the cimgui module already loaded (RynthAi's
//  ImGuiNativeBinding: the engine's RynthCore.cimgui.dll, else cimgui.dll), and the bridge
//  loads cimgui.dll before any plugin is loaded, so on Windows they share its one ImGui.
//  Calls made before the link has its host wait for it, in order.
//
//  With faces (RynthCore's engine-drawn faces, faces/RynthCore.Faces: "Meta" for the meta editor),
//  each frame the faces' data hub steps after the plugins' tick (it calls the plugins' exports),
//  and the open faces draw after the plugins, each in a window of its own.
// ============================================================================

using System.Numerics;
using ImGuiNET;
using RemotePlugin.ImGui;
using RemotePlugin.Sdk;
using RynthCore.Faces;
using RynthCore.Headless.Host;

namespace RynthSidecar;

public sealed partial class PluginWindows : IDisposable
{
    /// <summary>A plugin's surface drawn as a window of its own.</summary>
    public sealed record Surface(string Plugin, string Name, Vector2 At);

    /// <summary>The size a surface's window has until it asks for one.</summary>
    public static readonly Vector2 FirstSize = new(420, 560);

    private const ImGuiWindowFlags Frameless = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize
        | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground
        | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings;

    private readonly ImGuiBridge _bridge;
    private readonly Func<string, PluginValue, Task<CallResult>?> _send;
    private readonly Queue<(string Op, PluginValue Args)> _waiting = new();
    private readonly List<Surface> _surfaces;
    private readonly Dictionary<Surface, Vector2> _sizes = new();
    private readonly Dictionary<Surface, WindowPlace> _places = new();
    private readonly HashSet<Surface> _givenUp = new();
    private PluginHost? _plugins;
    private readonly bool _faces;

    /// <summary>Called with one line for each thing worth a note: a failed call, a surface given up.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Called for each player's gesture on the windows (a press, a key, typed text or a paste), before the
    /// frame the windows draw it in: a face's click is the gesture behind what the face asks of the host.</summary>
    public Action? Gesture { get; set; }

    /// <summary>The ImGui context the plugins draw into.</summary>
    public IntPtr Context => _bridge.Context;

    /// <summary>The frames sent so far.</summary>
    public int FramesSent { get; private set; }

    /// <param name="send">Sends a call to the host, or answers null while there is no host yet.</param>
    /// <param name="surfaces">The surfaces drawn as windows of their own.</param>
    /// <param name="faces">The engine's faces drawn here, by name ("Meta"), each opened at the start.</param>
    public PluginWindows(Func<string, PluginValue, Task<CallResult>?> send, IEnumerable<Surface> surfaces,
        IEnumerable<string>? faces = null, bool openFaces = true)
    {
        _send = send;
        _surfaces = surfaces.ToList();
        NativeImGui.Use();   // before the first ImGui call (mirror mode has already, with its log)
        _bridge = new ImGuiBridge(Call);
        _live = this;
        var names = faces?.ToList() ?? new List<string>();
        if (names.Count > 0)
        {
            _faces = true;
            FacesHost.Log = line => Log?.Invoke(line);
            FacesHost.FontsChanged = () => _fontsChanged = true;
            FacesHost.Textures = new BridgeTextures(_bridge);
            FacesHost.CopyText = _bridge.Copy;
            // RynthCore's /rc ui reaches the plugins' own windows too (RynthVision's Vision, RynthNet's Characters).
            FacesHost.PluginWindow = (title, mode) => SetHostedOpen(title.Trim(), mode);
            FacesHost.PluginWindows = () => HostedWindows.Select(w => (w.Title, w.Open)).ToList();
            FacesHost.NativeImGui = System.Runtime.InteropServices.NativeLibrary.TryLoad(
                "cimgui", typeof(ImGui).Assembly, null, out IntPtr cimgui) ? cimgui : IntPtr.Zero;
            // In the bridge's context: the faces' fonts join its atlas, uploaded at the first frame.
            foreach (string title in FacesHost.Start(names))
                if (openFaces) FacesHost.Open(title);
        }
    }

    /// <summary>The engine's faces registered here, by title.</summary>
    public IReadOnlyList<string> Faces => _faces ? FacesHost.Registered : Array.Empty<string>();

    /// <summary>"plugin surface [x y]", as the config writes a surface.</summary>
    public static Surface Parse(string spec)
    {
        string[] p = spec.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length is not (2 or 4))
            throw new FormatException($"a window is \"plugin surface [x y]\", not \"{spec}\"");
        var at = p.Length == 4 ? new Vector2(float.Parse(p[2]), float.Parse(p[3])) : new Vector2(40, 40);
        return new Surface(p[0], p[1], at);
    }

    /// <summary>The plugins that draw, once they are loaded; with faces, the player's pose they read.</summary>
    public void Attach(PluginHost plugins, Func<Pose?>? pose = null, HostSlots? slots = null)
    {
        _plugins = plugins;
        if (!_faces) return;
        FacesHost.Plugins = () => plugins.Plugins.Where(p => p.Initialized && !p.Failed)
            .Select(p => new PluginExports(p.Name, p.Exports)).ToList();
        FacesHost.PlayerPose = pose;
        var objects = new HostObjects(plugins.Context, slots);
        FacesHost.Objects = objects;
        FacesHost.Items = objects;
        FacesHost.Training = objects;
        // RynthCore's /rc commands open and close the faces, typed or invoked by a plugin, answered in chat.
        // The host asks after the plugins have had the line; the faces print their own answer.
        plugins.Context.EngineCommand = line =>
            FacesHost.HandleCommand(line, (text, ok) => plugins.Context.Session.ShowChat(text, ok ? 1 : 0x1A)) ? "" : null;
        FacesHost.Print = (text, color) => plugins.Context.Session.ShowChat(text, color);
    }

    private void Call(string op, PluginValue args)
    {
        _waiting.Enqueue((op, args));
        Flush();
    }

    private void Flush()
    {
        while (_waiting.Count > 0)
        {
            var (op, args) = _waiting.Peek();
            Task<CallResult>? sent = _send(op, args);
            if (sent == null) return;
            _waiting.Dequeue();
            if (op == "ui.immediate.frame") FramesSent++;
            sent.ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) Log?.Invoke($"[windows] {op}: {t.Exception?.GetBaseException().Message ?? "cancelled"}");
                else if (!t.Result.IsOk) Log?.Invoke($"[windows] {op}: {t.Result.ErrorKind} {t.Result.ErrorText}");
            }, TaskScheduler.Default);
        }
    }

    /// <summary>One of the frame's events: the area, or input on the windows. Others are not its.</summary>
    public bool Handle(string name, PluginValue data)
    {
        if (name == InputFeeder.InputEvent && HostContract.IsGesture(data)) Gesture?.Invoke();
        // While a face's chat line has the keyboard, the host's keys, text and pastes are the line's, in the
        // plugins' context (it sends through RynthChat), not ImGui's.
        if (_faces && name == InputFeeder.InputEvent && data.GetString("kind") is "key" or "text" or "paste")
        {
            bool Held(string m) => data[m].Kind == ValueKind.Bool && data[m].AsBool();
            using var scope = _plugins?.Context.Enter();
            if (FacesHost.ChatInput(data.GetString("kind")!, data.GetString("key"), data.GetString("text"), Held("down"), Held("ctrl"), Held("shift")))
                return true;
        }
        if (_faces && name == InputFeeder.InputEvent && data["x"].Kind is ValueKind.Integer or ValueKind.Number)
            FacesHost.Pointer = new Vector2((float)data["x"].AsDouble(), (float)data["y"].AsDouble());
        // A game object the player let go of over a plugin window's drop target: that plugin's.
        if (name == "ui.dropped" && data["object"].Kind == ValueKind.Integer
            && DropOnPluginTarget(data["object"].AsUInt32(), (float)data["x"].AsDouble(), (float)data["y"].AsDouble()))
            return true;
        // A game object the player let go of over the windows: the face under it takes it, if one does.
        if (_faces && name == "ui.dropped" && data["object"].Kind == ValueKind.Integer)
        {
            _dropped = true;
            uint obj = data["object"].AsUInt32();
            float x = (float)data["x"].AsDouble(), y = (float)data["y"].AsDouble();
            // ImGui sees the pointer where the object was let go (a box the face opens for it opens there).
            _bridge.Handle(InputFeeder.InputEvent, PluginValue.Map(("window", data["window"]), ("kind", PluginValue.From("move")),
                ("x", PluginValue.From((double)x)), ("y", PluginValue.From((double)y))));
            if (!FacesHost.Dropped(obj, x, y)) Log?.Invoke($"[faces] 0x{obj:X8} dropped at ({x}, {y}): no face takes it there");
            return true;
        }
        return _bridge.Handle(name, data);
    }

    private uint _carried;
    private bool _dropped;

    /// <summary>Whether the faces are on.</summary>
    public bool FacesOn => _faces;

    /// <summary>One frame of the plugins' windows, <paramref name="seconds"/> after the last.</summary>
    public void Frame(double seconds)
    {
        Flush();
        if (_faces)
        {
            // An item the player carries from the host's windows: a drag given up or taken anywhere but here
            // leaves ImGui's pointer off these windows for the frame it ends, so no drop target here takes it.
            uint carried = FacesHost.Contract?.Dragging ?? 0;
            if (_carried != 0 && carried != _carried && !_dropped)
                _bridge.Handle(InputFeeder.InputEvent, PluginValue.Map(("window", PluginValue.From(0L)), ("kind", PluginValue.From("left"))));
            if (carried != _carried) _dropped = false;
            _carried = carried;
        }
        // The faces' sources call the plugins' exports here, after the plugins' tick, outside the frame, in
        // the plugins' own context: what a plugin logs or asks the host while answering is its character's.
        if (_faces)
        {
            using var scope = _plugins?.Context.Enter();
            FacesHost.Step();
        }
        // The windows the plugins' manifests ask for, and the fonts at the sizes they are drawn at, before the frame.
        ReadManifests(seconds);
        PumpFonts();
        TurnDropTargets();
        _bridge.Frame(seconds, Draw);
        NativeImGui.DrainAsserts(Log);
    }

    private void Draw()
    {
        if (_plugins == null) return;
        // Before any window: the host's drag, as the engine's item drag, until it is let go here.
        if (_faces) FacesHost.CarryDrag(_dropped ? 0 : _carried);
        FacesHost.PluginDrawing = "Plugins";
        try { _plugins.Render(); }
        finally { FacesHost.PluginDrawing = null; }
        foreach (Surface s in _surfaces)
        {
            if (_givenUp.Contains(s) || IsHostedSurface(s) || StepsAside(s.Plugin, s.Name)) continue;
            Vector2 size = _sizes.TryGetValue(s, out Vector2 known) ? known : FirstSize;
            // At its configured place, kept on the screen.
            if (!_places.TryGetValue(s, out WindowPlace? place))
            {
                place = new WindowPlace();
                place.SetHome(s.At);
                _places[s] = place;
            }
            // (Until the surface says its size, only its corner is kept on the screen.)
            if (place.Before(_sizes.ContainsKey(s) ? size : Vector2.Zero, ImGui.GetIO().DisplaySize) is { } at) ImGui.SetNextWindowPos(at);
            ImGui.SetNextWindowSize(size, ImGuiCond.Always);
            // The surface draws the whole window, frame included: no padding or border of ours, so
            // nothing of it is clipped away.
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
            ImGui.Begin($"{s.Plugin} {s.Name}##surface", Frameless);
            ImGui.PopStyleVar(2);
            FacesHost.PluginDrawing = s.Plugin;
            int drawn;
            (float W, float H) want;
            try { drawn = _plugins.RenderEmbed(s.Plugin, s.Name, size.X, size.Y, out want); }
            finally { FacesHost.PluginDrawing = null; }
            place.After(ImGui.GetWindowPos());
            ImGui.End();
            if (drawn == 1 && want.W >= 1 && want.H >= 1) _sizes[s] = new Vector2(want.W, want.H);
            if (drawn == -2)
            {
                _givenUp.Add(s);
                Log?.Invoke($"[windows] {s.Plugin} gave up drawing {s.Name}");
            }
        }
        DrawHosted();
        if (_faces) FacesHost.Draw();
    }

    /// <summary>
    /// The plugin API's RenderSettingsDrawer (v90) for the plugin host's table, while the faces are on: a
    /// plugin's dashboard draws the Settings drawers' bodies through it. Zero without faces.
    /// </summary>
    public unsafe IntPtr SettingsDrawer =>
        _faces ? (IntPtr)(delegate* unmanaged[Cdecl]<byte*, float, float, int, float>)&RenderSettingsDrawer : IntPtr.Zero;

    /// <summary>
    /// The plugin API's GetIconTexture (v90) for the plugin host's table, while the faces are on: icons, objects,
    /// spells and retail pictures from portal.dat as textures for a plugin's own drawing. Zero without faces.
    /// </summary>
    public unsafe IntPtr IconTexture =>
        _faces ? (IntPtr)(delegate* unmanaged[Cdecl]<int, uint, IntPtr>)&GetIconTexture : IntPtr.Zero;

    /// <summary>
    /// The plugin API's CreateTexture and ReleaseTexture (v104) for the plugin host's table: a picture of a plugin's own
    /// (RynthAi's map), sent to the host as the faces' are. RynthCore's own keeps the pixels for its remote clients.
    /// </summary>
    public unsafe IntPtr MakeTextureSlot => (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int, IntPtr>)&MakeTexture;
    /// <inheritdoc cref="MakeTextureSlot"/>
    public unsafe IntPtr DropTextureSlot => (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&DropTexture;

    /// <summary>The most a plugin's picture may hold, as RynthCore's host has it.</summary>
    public const int MaxPictureBytes = 16 * 1024 * 1024 - 13;

    /// <summary>
    /// The plugin API's SetPanelOpen (v89) for the plugin host's table: a plugin's button that opens, closes or asks
    /// about a panel by its key reaches the windows the manifests ask for (by title) and, while the faces are on,
    /// the faces (RynthAi's dashboard's Settings, Monsters, Nav, Loot Editor, Meta).
    /// </summary>
    public unsafe IntPtr PanelOpen => (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int>)&SetPanelOpen;

    /// <summary>
    /// The plugin API's GetUiColor and GetUiFont (v89) for the plugin host's table, while the faces are on: the
    /// player's colour theme and the engine's fonts, as the faces draw with them, for a plugin's own windows.
    /// Zero without faces.
    /// </summary>
    public unsafe IntPtr UiColor => _faces ? (IntPtr)(delegate* unmanaged[Cdecl]<int, uint>)&GetUiColor : IntPtr.Zero;

    /// <inheritdoc cref="UiColor"/>
    public unsafe IntPtr UiFont => _faces ? (IntPtr)(delegate* unmanaged[Cdecl]<int, IntPtr>)&GetUiFont : IntPtr.Zero;

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static uint GetUiColor(int token)
    {
        try { return FacesHost.ThemeColor(token); }
        catch { return 0; }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static IntPtr GetUiFont(int font)
    {
        try { return FacesHost.ThemeFont(font); }
        catch { return IntPtr.Zero; }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static unsafe int SetPanelOpen(byte* key, int mode)
    {
        try
        {
            string? name = key == null ? null : System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)key);
            if (name != null && mode is >= -1 and <= 2 && _live?.SetHostedOpen(name.Trim(), mode) is int hosted) return hosted;
            return _live is { _faces: true } ? FacesHost.SetPanelOpen(name, mode) : -1;
        }
        catch { return -1; }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static IntPtr GetIconTexture(int kind, uint id)
    {
        try { return FacesHost.GetIconTexture(kind, id); }
        catch { return IntPtr.Zero; }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static unsafe IntPtr MakeTexture(byte* rgba, int width, int height)
    {
        try
        {
            if (_live is not { } live || rgba == null || width <= 0 || height <= 0 || (long)width * height * 4 > MaxPictureBytes) return IntPtr.Zero;
            IntPtr made = live._bridge.AddTexture(new ReadOnlySpan<byte>(rgba, width * height * 4), width, height);
            live._pluginTextures.Add(made);
            return made;
        }
        catch { return IntPtr.Zero; }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static void DropTexture(IntPtr texture)
    {
        // Only a picture a plugin made: never the font's or a face's.
        try { if (_live is { } live && live._pluginTextures.Remove(texture)) live._bridge.RemoveTexture(texture); }
        catch { }
    }

    [System.Runtime.InteropServices.UnmanagedCallersOnly(CallConvs = new[] { typeof(System.Runtime.CompilerServices.CallConvCdecl) })]
    private static unsafe float RenderSettingsDrawer(byte* key, float width, float room, int flags)
    {
        try
        {
            if (key == null || !float.IsFinite(width) || !float.IsFinite(room)) return -1f;
            string? name = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)key);
            if (string.IsNullOrEmpty(name) || name.Length > 64) return -1f;
            return FacesHost.DrawSettingsDrawer(name, width, room, (flags & 1) != 0);
        }
        catch { return -1f; }
    }

    /// <summary>The pictures the plugins made and haven't let go.</summary>
    private readonly HashSet<IntPtr> _pluginTextures = new();

    /// <summary>The faces' textures, sent to the host as the bridge sends its own.</summary>
    private sealed class BridgeTextures : ITextures
    {
        private readonly ImGuiBridge _bridge;
        public BridgeTextures(ImGuiBridge bridge) => _bridge = bridge;
        public IntPtr Create(ReadOnlySpan<byte> rgba, int width, int height) => _bridge.AddTexture(rgba, width, height);
        public void Release(IntPtr texture) => _bridge.RemoveTexture(texture);
    }

    public void Dispose()
    {
        if (_faces)
        {
            FacesHost.Unloaded();
            FacesHost.Stop();
        }
        _bridge.Dispose();
        if (_live == this) _live = null;
    }

    /// <summary>The player's pose as the faces read it, from a position the world model holds.</summary>
    public static Pose? PoseOf(RynthCore.Headless.Messages.WorldPosition? at)
    {
        if (at is not { } p) return null;
        double yaw = 2.0 * Math.Atan2(p.Qz, p.Qw) * (180.0 / Math.PI);
        return new Pose(p.Cell, p.X, p.Y, p.Z, p.Qw, p.Qz, true, (float)((-yaw % 360.0 + 720.0) % 360.0));
    }
}
