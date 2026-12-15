// A plugin with a script window, standing in for RynthSort, RynthInventory and the rest: RynthSort's own writer and
// host make the window ("Stand-in UI": a line of text and a Press button) and submit it each tick it changes; the
// window's events come back through UiPollEvents, and a press is logged.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RynthCore.Plugin.RynthSort.Ui;
using RynthCore.PluginSdk;

namespace FakeUi;

public static unsafe class Exports
{
    private static IntPtr _log;
    private static RynthCoreHost? _host;
    private static UiHost? _ui;
    private static UiWindow? _window;
    private static int _presses;
    private static readonly IntPtr Name = Marshal.StringToHGlobalAnsi("FakeUi");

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
        _log = api->LogFn;
        var host = new RynthCoreHost(*api);
        _host = host;
        _presses = 0;
        _ui = new UiHost { Log = Log };
        _window = _ui.Add(new UiWindow("FakeUi/Main", "Stand-in UI")
        {
            Visible = true, DefaultWidth = 300f, DefaultHeight = 200f, MinWidth = 200f, MinHeight = 120f,
        });
        Log($"fakeui: script windows {host.HasUi}");
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginShutdown", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Shutdown() { }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginName", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetName() => Name;

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginTick", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Tick()
    {
        if (_host is not { } host || _ui is not { } ui || _window is not { } w) return;
        ui.Poll(host);
        w.Begin();
        w.Text($"Pressed {_presses} times");
        w.Button("Press", "press", () => { _presses++; Log($"fakeui: pressed {_presses}"); }, 260f, 60f);
        w.End();
        ui.Submit(host, Environment.TickCount64);
    }
}
