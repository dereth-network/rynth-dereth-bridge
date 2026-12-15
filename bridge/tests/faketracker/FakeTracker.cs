// RynthTracker's exports for the tracker face, standing in: a session's numbers; each reset logged.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RynthCore.PluginSdk;

namespace FakeTracker;

public static unsafe class Exports
{
    private static IntPtr _log;
    private static IntPtr _json;
    private static int _polls;
    private static readonly IntPtr Name = Marshal.StringToHGlobalAnsi("RynthTracker");

    /// <summary>Twenty minutes in: 12 kills, no deaths, some experience and luminance.</summary>
    public const string Snapshot = """{"ss":1200,"xh":360000,"lh":3000,"kh":36,"xt":120000,"lt":1000,"kt":12,"xk":10000,"dt":0}""";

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
        // Each test loads the stand-in afresh, but the process keeps one copy of its statics.
        _polls = 0;
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginShutdown", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Shutdown() { }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginName", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetName() => Name;

    [UnmanagedCallersOnly(EntryPoint = "RynthTrackerGetSnapshotJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetSnapshotJson()
    {
        if (_json == IntPtr.Zero) _json = Marshal.StringToHGlobalAnsi(Snapshot);
        if (_polls++ == 0) Log("faketracker: session asked for");
        return _json;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthTrackerReset", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Reset() => Log("faketracker: reset");
}
