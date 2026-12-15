// RynthChat's exports for the chat faces, standing in: two lines of scrollback; a line sent is logged and
// handed to the host's chat parser, as RynthChat does.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using RynthCore.PluginSdk;

namespace FakeChat;

public static unsafe class Exports
{
    private static IntPtr _log, _invokeChat;
    private static IntPtr _json, _empty;
    private static int _polls;
    private static readonly IntPtr Name = Marshal.StringToHGlobalAnsi("RynthChat");

    /// <summary>A say and a tell, as RynthChat keeps them.</summary>
    public const string Scrollback = """
        [{"seq":1,"ts":"12:00","chan":"Local","type":2,"sender":"Somebody","text":"Somebody says, \"hello\""},
         {"seq":2,"ts":"12:01","chan":"Tell","type":3,"sender":"Friend","text":"Friend tells you, \"hi there\""}]
        """;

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
        _invokeChat = api->InvokeChatParserFn;
        // Each test loads the stand-in afresh, but the process keeps one copy of its statics.
        _polls = 0;
        return 0;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginShutdown", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void Shutdown() { }

    [UnmanagedCallersOnly(EntryPoint = "RynthPluginName", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetName() => Name;

    /// <summary>The lines after <paramref name="since"/>: both at first, none after.</summary>
    [UnmanagedCallersOnly(EntryPoint = "RynthChatGetScrollbackJson", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static IntPtr GetScrollbackJson(ulong since)
    {
        if (_json == IntPtr.Zero) _json = Marshal.StringToHGlobalAnsi(Scrollback);
        if (_empty == IntPtr.Zero) _empty = Marshal.StringToHGlobalAnsi("[]");
        if (_polls++ == 0) Log("fakechat: scrollback asked for");
        return since >= 2 ? _empty : _json;
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthChatSendLine", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static void SendLine(IntPtr ansi)
    {
        string line = Marshal.PtrToStringAnsi(ansi) ?? "";
        Log("fakechat: send " + line);
        if (_invokeChat == IntPtr.Zero) return;
        IntPtr utf16 = Marshal.StringToHGlobalUni(line);
        try { ((delegate* unmanaged[Cdecl]<IntPtr, int>)_invokeChat)(utf16); }
        finally { Marshal.FreeHGlobal(utf16); }
    }

    [UnmanagedCallersOnly(EntryPoint = "RynthChatSetCapacity", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int SetCapacity(int lines) => lines;

    [UnmanagedCallersOnly(EntryPoint = "RynthChatSetPlayerCapacity", CallConvs = new[] { typeof(CallConvCdecl) })]
    private static int SetPlayerCapacity(int lines) => lines;
}
