// ============================================================================
//  rynth-sidecar - PluginCalls.cs
//  The calls into the plugins the sidecar makes itself, beside RynthCore's plugin host's own:
//  each with the character's host context current and the plugin named as the one being called
//  (the script-window entries answer their caller), and a plugin whose call throws marked failed,
//  as the host marks one.
// ============================================================================

using System.Runtime.InteropServices;
using RynthCore.Headless.Host;

namespace RynthSidecar;

public static unsafe class PluginCalls
{
    [ThreadStatic] private static string? _calling;

    /// <summary>The plugin being called on this thread, by the host or by the sidecar; null outside a plugin's call.</summary>
    public static string? Calling => PluginHost.DispatchingName ?? _calling;

    /// <summary>One call into <paramref name="p"/>; false when it threw (the plugin is failed then).</summary>
    public static bool Call(PluginHost host, PluginHost.Plugin p, Action call)
    {
        using HostContext.Scope _ = host.Context.Enter();
        string? outer = _calling;
        _calling = p.Name;
        try
        {
            call();
            return true;
        }
        catch (Exception e)
        {
            p.Failed = true;
            p.FailReason = $"{e.GetType().Name}: {e.Message}";
            host.Context.Log($"[host] {p.Name} failed: {p.FailReason}");
            return false;
        }
        finally
        {
            _calling = outer;
        }
    }

    /// <summary>
    /// The plugins' own windows, inside the caller's ImGui frame: each live plugin's RynthPluginRender, or
    /// RynthPluginRenderOverlay where it has only that (the same windows, for an engine whose ImGui shell is off).
    /// </summary>
    public static void Render(this PluginHost host)
    {
        foreach (PluginHost.Plugin p in host.LivePlugins())
        {
            IntPtr fn = p.Export("RynthPluginRender");
            if (fn == IntPtr.Zero) fn = p.Export("RynthPluginRenderOverlay");
            if (fn != IntPtr.Zero) Call(host, p, () => ((delegate* unmanaged[Cdecl]<void>)fn)());
        }
    }

    /// <summary>
    /// A plugin's named surface drawn into the caller's current ImGui window: 1 drawn, 0 not ready or unknown, -2 the
    /// plugin gave up on it; -1 when no live plugin has that name. <paramref name="want"/> is the size it asks for.
    /// </summary>
    public static int RenderEmbed(this PluginHost host, string pluginName, string surface, float width, float height, out (float W, float H) want)
    {
        want = (width, height);
        PluginHost.Plugin? p = host.LivePlugins().FirstOrDefault(x => string.Equals(x.Name, pluginName, StringComparison.OrdinalIgnoreCase));
        if (p == null) return -1;
        string? outer = _calling;
        _calling = p.Name;
        int r;
        float w, h;
        try { r = host.RenderEmbed(p, surface, width, height, out w, out h); }
        finally { _calling = outer; }
        if (r == PluginHost.EmbedDrawn) want = (w, h);
        return r == PluginHost.EmbedDrawn ? 1 : r == PluginHost.EmbedFailed ? -2 : 0;
    }

    /// <summary>Each live plugin's window list (RynthPluginGetSectionsJson), for those that have one.</summary>
    public static IEnumerable<(string Plugin, string Json)> SectionsJson(this PluginHost host)
    {
        foreach (PluginHost.Plugin p in host.LivePlugins())
            if (host.SectionsJson(p) is { } json) yield return (p.Name, json);
    }
}
