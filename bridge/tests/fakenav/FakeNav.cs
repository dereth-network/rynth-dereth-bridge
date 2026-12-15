// RynthNav's exports for the RynthNav faces, standing in: a pose on a loaded tile; each command logged.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RynthCore.PluginSdk;

namespace FakeNav;

public static unsafe class Exports
{
    private static IntPtr _log;
    private static IntPtr _json;
    private static int _polls;
    private static readonly IntPtr Name = Marshal.StringToHGlobalAnsi("RynthNav");

    /// <summary>Standing in a loaded tile, idle.</summary>
    public const string Status = """{"hasPose":1,"landblock":"A9B4","ns":42.1,"ew":33.6,"tileLoaded":1,"loadedLb":"A9B4","polyCount":120,"status":"idle","runState":0,"turnState":0}""";

    private static void Log(string line)
    {
        if (_log == IntPtr.Zero) return;
        IntPtr s = Marshal.StringToHGlobalAnsi(line);
        try { ((delegate* unmanaged[Cdecl]<IntPtr, void>)_log)(s); }
        finally { Marshal.FreeHGlobal(s); }
    }

    private static string Text(IntPtr p) => p == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(p) ?? "";

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginInit", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int Init(RynthCoreApiNative* api)
    {
        _log = api->LogFn;
        // Each test loads the stand-in afresh, but the process keeps one copy of its statics.
        _polls = 0;
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginShutdown", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Shutdown() { }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginName", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetName() => Name;

    [UnmanagedCallersOnly(EntryPoint = "RynthNavGetStatusJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetStatusJson()
    {
        if (_json == IntPtr.Zero) _json = Marshal.StringToHGlobalAnsi(Status);
        if (_polls++ == 0) Log("fakenav: status asked for");
        return _json;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthNavLoadTile", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void LoadTile() => Log("fakenav: command load tile");

    [UnmanagedCallersOnly(EntryPoint = "RynthNavTestQuery", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void TestQuery() => Log("fakenav: command test");

    [UnmanagedCallersOnly(EntryPoint = "RynthNavPreviewPath", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void PreviewPath(IntPtr coord) => Log("fakenav: command preview " + Text(coord));

    [UnmanagedCallersOnly(EntryPoint = "RynthNavGoto", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Goto(IntPtr coord) => Log("fakenav: command go " + Text(coord));

    [UnmanagedCallersOnly(EntryPoint = "RynthNavMove", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Move(int cmd) => Log("fakenav: command move " + cmd);

    [UnmanagedCallersOnly(EntryPoint = "RynthNavCommand", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Command(IntPtr text) => Log("fakenav: command " + Text(text));
}
