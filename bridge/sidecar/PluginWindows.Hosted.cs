// ============================================================================
//  rynth-sidecar - PluginWindows.Hosted.cs
//  The windows the plugins' manifests ask for (WindowManifest), hosted as RynthCore hosts them
//  (UI/Sections/PluginWindows.cs, ImGui/Panels/PluginWindowFace.cs): each manifest is read every
//  couple of seconds, as the engine polls it; a window is drawn under its title (its panel key)
//  with its first and least sizes, a header and a close unless frameless, and its body is the
//  plugin's surface. A configured surface of the same plugin and name opens its window at the
//  start, at the configured place; a plugin's SetPanelOpen opens and closes the others.
//
//  The API table's panel entries (v90) answer for them: PanelTextSize and PanelScale keep each
//  window's text size and draw size in RynthCore's stores (PanelTextScale, PanelDrawScale), and
//  with the faces on the window's fonts are baked at its size; PanelDragWithLastItem moves the
//  window being drawn while its last item is dragged; SetPanelPopOut answers docked, as an engine
//  without pop-out windows does.
// ============================================================================

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImGuiNET;
using RynthCore.Faces;
using RynthCore.Headless.Host;
using RynthCore.PluginSdk;

namespace RynthSidecar;

public sealed partial class PluginWindows
{
    /// <summary>How often the plugins' manifests are read, as the engine polls them.</summary>
    public const double ManifestSeconds = 2.0;

    private sealed class Hosted
    {
        public required WindowDecl Decl;
        public bool Open;
        public Vector2? At;
        // fitHeight: the height the plugin last drew, the text size factor and width it was fitted at.
        public float ContentHeight, FitK, FitWidth;
        public Vector2 Shown, ShownAt;
        /// <summary>Where it belongs; it is drawn there pulled onto the screen.</summary>
        public readonly WindowPlace Place = new();
    }

    /// <summary>A window the manifests ask for: whether it is open, and where and how big it was last drawn.</summary>
    public sealed record HostedWindow(string Title, bool Open, Vector2 At, Vector2 Size);

    // The window of each title (its panel key); written on the frame thread, read by the slots from any thread.
    private readonly Dictionary<string, Hosted> _hosted = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _hostedSync = new();
    private double _sinceManifest = ManifestSeconds;
    private Hosted? _drawingHosted;
    private Vector2 _pendingDrag;
    private bool _fontsChanged;

    // The slots are the plugin API table's: one sidecar draws one set of windows.
    private static PluginWindows? _live;

    /// <summary>The windows the manifests ask for, by title.</summary>
    public IReadOnlyList<HostedWindow> HostedWindows
    {
        get { lock (_hostedSync) return _hosted.Values.Select(h => new HostedWindow(h.Decl.Title, h.Open, h.ShownAt, h.Shown)).ToList(); }
    }

    /// <summary>The manifests read again, every <see cref="ManifestSeconds"/>; outside the ImGui frame.</summary>
    private void ReadManifests(double seconds)
    {
        if (_plugins == null) return;
        _sinceManifest += seconds;
        if (_sinceManifest < ManifestSeconds) return;
        _sinceManifest = 0;
        var asked = new Dictionary<string, WindowDecl>(StringComparer.OrdinalIgnoreCase);
        foreach (var (plugin, json) in _plugins.SectionsJson())
            foreach (WindowDecl d in WindowManifest.Parse(plugin, json))
                asked.TryAdd(d.Title, d);
        lock (_hostedSync)
        {
            foreach (string gone in _hosted.Keys.Where(t => !asked.ContainsKey(t)).ToList())
                _hosted.Remove(gone);
            foreach (WindowDecl d in asked.Values)
            {
                if (_hosted.TryGetValue(d.Title, out Hosted? known))
                {
                    known.Decl = d;
                    continue;
                }
                Surface? configured = _surfaces.FirstOrDefault(s => Same(s, d));
                if (configured != null) _manifested.Add(configured);
                _hosted[d.Title] = new Hosted { Decl = d, Open = configured != null, At = configured?.At };
            }
        }
    }

    private static bool Same(Surface s, WindowDecl d) =>
        string.Equals(s.Plugin, d.Plugin, StringComparison.OrdinalIgnoreCase) && s.Name == d.Surface;

    // The configured surfaces a manifest has asked for: the plugin's own say whether they show from then on.
    private readonly HashSet<Surface> _manifested = new();

    /// <summary>
    /// Whether a configured surface is drawn as a manifest's window instead, or isn't drawn at all: one a manifest
    /// asked for and has since dropped is one the plugin doesn't want shown (RynthAi's dashboard while the Classic
    /// look is on), not one to draw bare.
    /// </summary>
    private bool IsHostedSurface(Surface s)
    {
        lock (_hostedSync) return _manifested.Contains(s) || _hosted.Values.Any(h => Same(s, h.Decl));
    }

    /// <summary>With the faces on: a text size change re-bakes the fonts (before the frame), as the engine does.</summary>
    private void PumpFonts()
    {
        if (!_faces) return;
        ImGui.SetCurrentContext(_bridge.Context);
        bool changed = FacesHost.PumpFonts();
        if (changed || _fontsChanged) _bridge.UploadFonts();
        _fontsChanged = false;
    }

    private void DrawHosted()
    {
        List<Hosted> open;
        lock (_hostedSync) open = _hosted.Values.Where(h => h.Open && !StepsAside(h.Decl.Plugin, h.Decl.Surface)).ToList();
        foreach (Hosted h in open) DrawHosted(h);
    }

    /// <summary>RynthAi and its dashboard window's surface.</summary>
    public const string DashboardPlugin = "RynthAi", DashboardSurface = "window:dashboard";

    /// <summary>
    /// RynthAi's dashboard window while the faces draw the Classic look in its place: not drawn. (RynthAi drops it from
    /// its own window list only inside the game client.)
    /// </summary>
    private bool StepsAside(string plugin, string surface) =>
        _faces && FacesHost.ClassicLook && surface == DashboardSurface && plugin.Equals(DashboardPlugin, StringComparison.OrdinalIgnoreCase);

    private void DrawHosted(Hosted h)
    {
        WindowDecl d = h.Decl;
        float k = FacesHost.PanelTextFactor(d.Title, baked: _faces);
        Vector2 min = d.MinSize;
        if (d.FitHeight)
        {
            min.X *= k;
            if (h.ContentHeight > 0) min.Y = h.ContentHeight;
        }
        // Where it first goes (its configured place, else its corner, else ImGui's own first spot), and on the
        // screen wherever it belongs.
        if (!h.Place.IsSet)
        {
            if (h.At is { } at) h.Place.SetHome(at);
            else if (WindowManifest.CornerPlace(d.Corner, Vector2.Max(d.Size, min), ImGui.GetIO().DisplaySize) is { } corner)
                h.Place.SetHome(corner);
        }
        if (h.Place.Before(h.Shown.X > 0 ? h.Shown : Vector2.Max(d.Size, min), ImGui.GetIO().DisplaySize) is { } place)
            ImGui.SetNextWindowPos(place);
        ImGui.SetNextWindowSize(Vector2.Max(d.Size, min), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(min, new Vector2(float.MaxValue, float.MaxValue));
        if (d.FitHeight && h.ContentHeight > 0 && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            // As tall as the plugin draws it; a text size change scales its width (PluginWindowFace.Fit).
            float width = h.Shown.X > 0 ? h.Shown.X : d.Size.X;
            if (h.FitK > 0 && MathF.Abs(k - h.FitK) > 0.001f) width = MathF.Max(h.FitWidth * (k / h.FitK), d.MinSize.X * k);
            if (MathF.Abs(h.Shown.Y - h.ContentHeight) > 0.5f || MathF.Abs(h.Shown.X - width) > 0.5f)
                ImGui.SetNextWindowSize(new Vector2(width, h.ContentHeight));
            h.FitK = k;
            h.FitWidth = width;
        }
        ImGuiWindowFlags flags = ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings;
        if (d.Frameless)
            flags |= ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoScrollbar
                | ImGuiWindowFlags.NoScrollWithMouse;
        if (d.EdgeToEdge || d.Frameless) ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        if (d.Frameless) ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        bool open = true;
        // The title shows; the ID is the window's own, so a manifest that renames it keeps its place.
        bool shown = d.Frameless
            ? ImGui.Begin($"{d.Title}###{d.Plugin}/{d.Surface}##window", flags)
            : ImGui.Begin($"{d.Title}###{d.Plugin}/{d.Surface}##window", ref open, flags);
        ImGui.PopStyleVar((d.EdgeToEdge || d.Frameless ? 1 : 0) + (d.Frameless ? 1 : 0));
        if (shown)
        {
            Vector2 avail = ImGui.GetContentRegionAvail();
            if (_faces) FacesHost.PushPanelFont(d.Title, d.DrawScale);
            _drawingHosted = h;
            FacesHost.PluginDrawing = d.Plugin;
            int drawn;
            (float W, float H) want;
            try { drawn = _plugins!.RenderEmbed(d.Plugin, d.Surface, avail.X, avail.Y, out want); }
            finally
            {
                FacesHost.PluginDrawing = null;
                _drawingHosted = null;
                if (_faces) FacesHost.PopPanelFont();
            }
            if (drawn == 1 && d.FitHeight && want.H > 0) h.ContentHeight = MathF.Ceiling(want.H);
            if (drawn != 1)
                ImGui.TextDisabled(drawn == -1 ? $"{d.Title} comes with {d.Plugin}; it isn't loaded." : $"Waiting for {d.Plugin}...");
            if (_pendingDrag != Vector2.Zero) ImGui.SetWindowPos(ImGui.GetWindowPos() + _pendingDrag);
            h.Shown = ImGui.GetWindowSize();
            h.ShownAt = ImGui.GetWindowPos();
        }
        _pendingDrag = Vector2.Zero;
        h.Place.After(ImGui.GetWindowPos());
        ImGui.End();
        if (!open)
            lock (_hostedSync) h.Open = false;
    }

    /// <summary>A plugin's SetPanelOpen for a manifest's window: its state after (1 open, 0 closed); null for another title.</summary>
    private int? SetHostedOpen(string title, int mode)
    {
        lock (_hostedSync)
        {
            if (!_hosted.TryGetValue(title, out Hosted? h)) return null;
            bool want = mode switch { 0 => false, 1 => true, 2 => !h.Open, _ => h.Open };
            h.Open = want;
            return want ? 1 : 0;
        }
    }

    private bool IsHostedOpen(string title)
    {
        lock (_hostedSync) return _hosted.TryGetValue(title, out Hosted? h) && h.Open;
    }

    /// <summary>The plugin API's panel entries (v90) for the plugin host's table: PanelTextSize, PanelScale, PanelDragWithLastItem, SetPanelPopOut.</summary>
    public unsafe IntPtr TextSizeSlot => (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int>)&PanelTextSize;
    /// <inheritdoc cref="TextSizeSlot"/>
    public unsafe IntPtr ScaleSlot => (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int>)&PanelScale;
    /// <inheritdoc cref="TextSizeSlot"/>
    public unsafe IntPtr DragSlot => (IntPtr)(delegate* unmanaged[Cdecl]<void>)&PanelDragWithLastItem;
    /// <inheritdoc cref="TextSizeSlot"/>
    public unsafe IntPtr PopOutSlot => (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int>)&SetPanelPopOut;

    /// <summary>
    /// Before the plugins load: the ImGui context they draw into and the API table's entries this host answers (the
    /// panel entries and a plugin's own pictures always; the faces' drawers, icons, theme and fonts and the script windows while the faces are
    /// on). RynthCore's own answers for those draw with its own panels' code, which isn't here: without the faces
    /// the entry is left empty, as the engine leaves one it has no answer for.
    /// </summary>
    public unsafe void Fill(BridgeTable table, PluginHost plugins)
    {
        // The host whose plugins the windows draw, from its first load on.
        _plugins ??= plugins;
        plugins.ImGuiContext = Context;
        RynthCoreApiNative* api = table.Api;
        api->RenderSettingsDrawerFn = SettingsDrawer;
        api->GetIconTextureFn = IconTexture;
        api->CreateTextureFn = MakeTextureSlot;
        api->ReleaseTextureFn = DropTextureSlot;
        api->SetPanelOpenFn = PanelOpen;
        api->GetUiColorFn = UiColor;
        api->GetUiFontFn = UiFont;
        api->PanelTextSizeFn = TextSizeSlot;
        api->PanelScaleFn = ScaleSlot;
        api->PanelDragWithLastItemFn = DragSlot;
        api->SetPanelPopOutFn = PopOutSlot;
        api->DropTargetFn = DropSlot;
        // Script windows (v71) are the engine's, drawn here only with the faces.
        api->UiSubmitFn = _faces ? UiSubmitSlot : IntPtr.Zero;
        api->UiPollEventsFn = _faces ? UiPollEventsSlot : IntPtr.Zero;
        api->UiGetInfoFn = _faces ? UiGetInfoSlot : IntPtr.Zero;
    }

    private static unsafe string? ReadKey(byte* key)
    {
        if (key == null) return null;
        string? k = Marshal.PtrToStringUTF8((IntPtr)key);
        return string.IsNullOrWhiteSpace(k) || k.Length > 128 ? null : k.Trim();
    }

    /// <summary>
    /// Steps the window's own text size by <paramref name="delta"/> (0 asks) and answers it as a percentage of
    /// normal, as RynthCore's does (UiKit.PanelTextSize); -1 for a bad key.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe int PanelTextSize(byte* key, int delta)
    {
        try
        {
            return ReadKey(key) is string title ? FacesHost.PanelTextSize(title, delta) : -1;
        }
        catch { return -1; }
    }

    /// <summary>
    /// The size a frameless window draws itself at, in percent of normal, as RynthCore's (UiKit.PanelScale): 0
    /// asks, -1 goes back to following the text size, 30-250 sets it. Answers it now (0 follows the text size).
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe int PanelScale(byte* key, int percent)
    {
        try
        {
            return ReadKey(key) is string title ? FacesHost.PanelScale(title, percent) : -1;
        }
        catch { return -1; }
    }

    /// <summary>While a window's body is drawn: the window follows the mouse while the last item is held and dragged.</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void PanelDragWithLastItem()
    {
        try
        {
            if (_live is not { _drawingHosted: not null } w) return;
            if (!ImGui.IsItemActive() || !ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0f)) return;
            w._pendingDrag += ImGui.GetIO().MouseDelta;
        }
        catch { }
    }

    /// <summary>
    /// Pop out, dock, toggle or ask (1, 0, 2, -1): an open window answers docked (0), as an engine without pop-out
    /// windows does; -1 for one that isn't open or a bad call.
    /// </summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe int SetPanelPopOut(byte* key, int mode)
    {
        try
        {
            if (ReadKey(key) is not string title || mode is < -1 or > 2 || _live is not { } w) return -1;
            bool open = w.IsHostedOpen(title) || (w._faces && FacesHost.IsOpen(title));
            return open ? 0 : -1;
        }
        catch { return -1; }
    }

    // ── script windows (v71): the plugins' display lists, drawn as the engine draws them ──

    /// <summary>The API table's script-window entries, with the faces on: UiSubmit, UiPollEvents, UiGetInfo.</summary>
    public unsafe IntPtr UiSubmitSlot => (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int>)&UiSubmit;
    /// <inheritdoc cref="UiSubmitSlot"/>
    public unsafe IntPtr UiPollEventsSlot => (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int*, int>)&UiPollEvents;
    /// <inheritdoc cref="UiSubmitSlot"/>
    public unsafe IntPtr UiGetInfoSlot => (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, int>)&UiGetInfo;

    /// <summary>The plugin calling now, as the engine finds a script window's owner; null outside a plugin's call.</summary>
    private static string? Caller() => PluginCalls.Calling;

    /// <summary>The calling plugin's whole window set: 0, or -1 malformed, -2 not called from a plugin's own call, -3
    /// over a limit, -4 an unsupported format, as the engine answers.</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe int UiSubmit(byte* data, int length)
    {
        try
        {
            return Caller() is string plugin ? FacesHost.ScriptSubmit(plugin, data, length) : -2;
        }
        catch { return -1; }
    }

    /// <summary>The calling plugin's windows' events, whole ones only: the bytes written; *remaining those still queued.</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static unsafe int UiPollEvents(byte* buffer, int capacity, int* remaining)
    {
        try
        {
            if (remaining != null) *remaining = 0;
            return Caller() is string plugin ? FacesHost.ScriptPollEvents(plugin, buffer, capacity, remaining) : -2;
        }
        catch { return 0; }
    }

    /// <summary>The script windows' metrics, up to info->Size: the bytes written.</summary>
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int UiGetInfo(IntPtr info)
    {
        try { return FacesHost.ScriptInfo(info); }
        catch { return 0; }
    }
}
