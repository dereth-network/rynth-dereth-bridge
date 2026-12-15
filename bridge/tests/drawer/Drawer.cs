// A stand-in plugin: the host's ImGui context from its API table; a HUD from RynthPluginRender;
// "window:panel" (and "window:loose", the same) from RynthPluginRenderEmbed, a button whose presses it logs,
// asking for 200 by 100.
// Its manifest (RynthPluginGetSectionsJson) asks for two windows: "Drawer Panel" (window:panel) and
// the frameless "Drawer Bar" (window:bar), as tall as it draws, a grip that drags it by the last
// item. Remote commands (RynthPluginApplyRemoteCommand, "<title>|<n>") call the table's panel
// entries and log their answers: open (SetPanelOpen), textsize, scale and popout; "manifest" with n 0
// drops "Drawer Panel" from the manifest (as RynthAi drops its dashboard for the Classic look), 1 asks again.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ImGuiNET;
using RynthCore.PluginSdk;

namespace Drawer;

public static unsafe class Exports
{
    private static IntPtr _context;
    private static IntPtr _log;
    private static RynthCoreApiNative _api;
    private static readonly IntPtr Sections = Marshal.StringToCoTaskMemUTF8("""
        {"version":1,"windows":[
          {"id":"panel","title":"Drawer Panel","surface":"window:panel","icon":"","width":240,"height":160,
           "minWidth":200,"minHeight":100,"bar":false,"edgeToEdge":true},
          {"id":"bar","title":"Drawer Bar","surface":"window:bar","icon":"","width":150,"height":26,
           "minWidth":80,"minHeight":20,"bar":true,"edgeToEdge":true,"chrome":"none","fitHeight":true,"scale":"draw"},
          {"id":"elsewhere","title":"Drawer Elsewhere","surface":"window:elsewhere","server":"another"}],
         "sections":[],"contributions":[]}
        """);
    private static readonly IntPtr WithoutPanel = Marshal.StringToCoTaskMemUTF8("""
        {"version":1,"windows":[
          {"id":"bar","title":"Drawer Bar","surface":"window:bar","icon":"","width":150,"height":26,
           "minWidth":80,"minHeight":20,"bar":true,"edgeToEdge":true,"chrome":"none","fitHeight":true,"scale":"draw"}],
         "sections":[],"contributions":[]}
        """);
    private static IntPtr _sections = Sections;
    private static int _presses;
    private static readonly IntPtr Name = Marshal.StringToHGlobalAnsi("Drawer");

    private static void Log(string line)
    {
        if (_log == IntPtr.Zero) return;
        IntPtr s = Marshal.StringToHGlobalAnsi(line);
        try { ((delegate* unmanaged[Cdecl]<IntPtr, void>)_log)(s); }
        finally { Marshal.FreeHGlobal(s); }
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginInit", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int Init(RynthCoreApiNative* api)
    {
        _context = api->ImGuiContext;
        _log = api->LogFn;
        _api = *api;
        Log(_context == IntPtr.Zero ? "drawer: no context" : "drawer: a context");
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginShutdown", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Shutdown() { }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginName", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetName() => Name;

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginRender", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Render()
    {
        if (_context == IntPtr.Zero) return;
        ImGui.SetCurrentContext(_context);
        ImGui.SetNextWindowPos(new Vector2(500, 20));
        ImGui.SetNextWindowSize(new Vector2(120, 40));
        ImGui.Begin("Drawer HUD", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoSavedSettings);
        ImGui.Text("hud");
        ImGui.End();
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginGetSectionsJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetSectionsJson() => _sections;

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginApplyRemoteCommand", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void ApplyRemoteCommand(IntPtr action, IntPtr value)
    {
        string a = Marshal.PtrToStringAnsi(action) ?? "", v = Marshal.PtrToStringAnsi(value) ?? "";
        string[] p = v.Split('|');
        byte[] key = System.Text.Encoding.UTF8.GetBytes(p[0] + "\0");
        int n = int.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture);
        if (a == "manifest")
        {
            _sections = n == 0 ? WithoutPanel : Sections;
            Log($"drawer: manifest {(n == 0 ? "without" : "with")} the panel");
            return;
        }
        IntPtr fn = a switch
        {
            "open" => _api.SetPanelOpenFn,
            "textsize" => _api.PanelTextSizeFn,
            "scale" => _api.PanelScaleFn,
            "popout" => _api.SetPanelPopOutFn,
            _ => IntPtr.Zero,
        };
        if (fn == IntPtr.Zero)
        {
            Log($"drawer: no {a}");
            return;
        }
        fixed (byte* k = key)
            Log($"drawer: {a} {p[0]} {n} = {((delegate* unmanaged[Cdecl]<byte*, int, int>)fn)(k, n)}");
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginRenderEmbed", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int RenderEmbed(byte* surface, float width, float height, float* wantWidth, float* wantHeight)
    {
        if (_context == IntPtr.Zero || surface == null) return 0;
        if (MemoryMarshal.CreateReadOnlySpanFromNullTerminated(surface).SequenceEqual("window:bar"u8))
        {
            // One row: a grip that drags the window, as tall as it draws.
            ImGui.SetCurrentContext(_context);
            ImGui.Button("grip", new Vector2(60, 30));
            if (_api.PanelDragWithLastItemFn != IntPtr.Zero) ((delegate* unmanaged[Cdecl]<void>)_api.PanelDragWithLastItemFn)();
            *wantWidth = width;
            *wantHeight = 40;
            return 1;
        }
        // "window:loose" is the same body under a name the manifest doesn't give, for a host that hosts surfaces bare.
        if (!MemoryMarshal.CreateReadOnlySpanFromNullTerminated(surface).SequenceEqual("window:panel"u8)
            && !MemoryMarshal.CreateReadOnlySpanFromNullTerminated(surface).SequenceEqual("window:loose"u8)) return 0;
        ImGui.SetCurrentContext(_context);
        // The whole window is the surface's own: its frame drawn here.
        ImGui.GetWindowDrawList().AddRectFilled(ImGui.GetWindowPos(), ImGui.GetWindowPos() + new Vector2(width, height), 0xFF303030);
        ImGui.SetCursorPos(new Vector2(10, 10));
        if (ImGui.Button("Go", new Vector2(80, 24)))
        {
            _presses++;
            Log($"drawer: pressed {_presses}");
        }
        *wantWidth = 200;
        *wantHeight = 100;
        return 1;
    }
}
