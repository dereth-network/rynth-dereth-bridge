//  rynth-sidecar - NativeImGui.cs
//  The cimgui the sidecar and its plugins draw with: RynthCore's own build when there is one (the install's
//  RynthCore.cimgui.dll beside the sidecar on Windows, librynthcore-cimgui beside it elsewhere, or the file
//  RYNTH_CIMGUI names), else ImGui.NET's. RynthCore's build records a failed ImGui assert and carries on, as
//  the engine's does, and carries the meta and Lua source editor; ImGui.NET's ends the process on one (on
//  Windows it waits on a dialog nobody sees). Chosen once, before the first ImGui call; RynthAi's own binding
//  then finds the same instance (on Windows by its module name).

using System.Runtime.InteropServices;
using ImGuiNET;

namespace RynthSidecar;

public static unsafe class NativeImGui
{
    /// <summary>The RynthCore build in use; null: ImGui.NET's own.</summary>
    public static string? Loaded { get; private set; }

    private static IntPtr _handle;
    private static delegate* unmanaged[Cdecl]<int> _assertCount;
    private static delegate* unmanaged[Cdecl]<int, byte*, int, int> _assertText;
    private static int _assertsSeen;

    /// <summary>The file a RynthCore build has beside the sidecar on this OS.</summary>
    public static string Beside => Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "RynthCore.cimgui.dll" : OperatingSystem.IsMacOS() ? "librynthcore-cimgui.dylib" : "librynthcore-cimgui.so");

    /// <summary>Uses RynthCore's build when there is one. Before the first ImGui call; once.</summary>
    public static void Use(Action<string>? log = null)
    {
        if (Loaded != null) return;
        string path = Environment.GetEnvironmentVariable("RYNTH_CIMGUI") is { Length: > 0 } named ? named : Beside;
        if (!File.Exists(path)) return;
        IntPtr handle = NativeLibrary.Load(path);
        if (!NativeLibrary.TryGetExport(handle, "RynthImGui_BuildTag", out _))
        {
            log?.Invoke($"[imgui] {path} isn't RynthCore's cimgui; ImGui.NET's is used");
            return;
        }
        NativeLibrary.SetDllImportResolver(typeof(ImGui).Assembly,
            (name, _, _) => string.Equals(name, "cimgui", StringComparison.OrdinalIgnoreCase) ? handle : IntPtr.Zero);
        _handle = handle;
        if (NativeLibrary.TryGetExport(handle, "RynthImGui_GetAssertCount", out IntPtr count)
            && NativeLibrary.TryGetExport(handle, "RynthImGui_GetAssertText", out IntPtr text))
        {
            _assertCount = (delegate* unmanaged[Cdecl]<int>)count;
            _assertText = (delegate* unmanaged[Cdecl]<int, byte*, int, int>)text;
        }
        Loaded = path;
        log?.Invoke($"[imgui] RynthCore's cimgui: {path}");
    }

    /// <summary>The ImGui asserts that failed since the last call, each as one log line.</summary>
    public static void DrainAsserts(Action<string>? log)
    {
        if (_assertCount == null) return;
        int count = _assertCount();
        if (count == _assertsSeen) return;
        byte* buf = stackalloc byte[512];
        for (int i = Math.Max(_assertsSeen, count - 32); i < count; i++)
            if (_assertText(i, buf, 512) >= 0)
                log?.Invoke("[imgui] assert failed: " + Marshal.PtrToStringUTF8((IntPtr)buf));
        _assertsSeen = count;
    }
}
