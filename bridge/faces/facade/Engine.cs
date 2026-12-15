// The engine classes the carried faces call, answered in the sidecar (faces/boundary.txt: "hand").
// Each is partial: a member the faces use and this file doesn't declare is generated as "not available".

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using RynthCore.Faces;

namespace RynthCore.Engine
{
    internal static partial class RynthLog
    {
        internal static void UI(string msg) => FacesHost.Say("[UI] " + msg);
        internal static void Info(string msg) => FacesHost.Say("[Info] " + msg);
        internal static void Compat(string msg) => FacesHost.Say("[Compat] " + msg);
    }

    internal static partial class EngineThreads
    {
        /// <summary>The faces' host never stops the engine's threads under them.</summary>
        public static bool Stopping => false;

        /// <summary>A named background thread, started.</summary>
        public static Thread Start(string name, ThreadStart body, ApartmentState apartment = ApartmentState.MTA)
        {
            var t = new Thread(body) { Name = name, IsBackground = true };
            if (OperatingSystem.IsWindows()) t.SetApartmentState(apartment);
            t.Start();
            return t;
        }
    }

    public static partial class EntryPoint
    {
        /// <summary>The loaded cimgui: the native text editor is looked up there, and is not in ImGui.NET's build.</summary>
        internal static nint ImGuiNativeHandle => FacesHost.NativeImGui;
    }
}

namespace RynthCore.Engine.Compatibility
{
    internal static partial class MainThreadGuard
    {
        /// <summary>The faces' drawing and their step's inventory tick are "the client's thread": the export binder refuses to bind there.</summary>
        public static bool IsOnMainThread() => FacesHost.Drawing || FacesHost.Ticking;
    }

    internal static partial class UiElementHooks
    {
        /// <summary>The game object the player carries on the pointer in the host's windows (the frame fact `drag`).</summary>
        public static uint CurrentDragObject => FacesHost.Contract?.Dragging ?? 0;
    }

    internal static partial class MemoryUse
    {
        public static void Mark(string label) { }
    }

    internal static partial class PlayerPhysicsHooks
    {
        /// <summary>The player's pose from the frame facts.</summary>
        public static bool TryGetPlayerPoseSnapshot(out uint objCellId, out float x, out float y, out float z,
            out float qw, out float qz, out bool headingValid, out float heading)
        {
            Pose? p = FacesHost.PlayerPose?.Invoke();
            objCellId = p?.Cell ?? 0;
            x = p?.X ?? 0;
            y = p?.Y ?? 0;
            z = p?.Z ?? 0;
            qw = p?.Qw ?? 1;
            qz = p?.Qz ?? 0;
            headingValid = p?.HeadingValid ?? false;
            heading = p?.Heading ?? 0;
            return p != null;
        }

        /// <summary>The player's compass bearing (0 north, clockwise).</summary>
        public static bool TryGetPlayerCompassSnapshot(out float compassHeading)
        {
            compassHeading = 0;
            return FacesHost.Objects?.TryGetCompass(out compassHeading) ?? false;
        }
    }
}

namespace RynthCore.Engine.ImGuiBackend
{
    internal static partial class EngineFrameController
    {
        internal static float FontScale => FacesHost.FontScale;
    }

    internal static partial class ImGuiPanelHost
    {
        /// <summary>The faces' windows have no inline resize grip.</summary>
        public static float BodyGripReserve { get; private set; }

        /// <summary>The title of the face drawing now.</summary>
        internal static string? DrawingTitle { get; set; }

        /// <summary>A face here is always drawn in its own window, never inside another panel.</summary>
        internal static bool DrawingEmbedded => false;

        /// <summary>
        /// The last item drags the face's window (a chromeless face's handle): the window moves by the drag
        /// once the face's body is drawn.
        /// </summary>
        public static void DragWindowWithLastItem()
        {
            if (!ImGuiNET.ImGui.IsItemActive() || !ImGuiNET.ImGui.IsMouseDragging(ImGuiNET.ImGuiMouseButton.Left, 0f)) return;
            FacesHost.PendingDrag += ImGuiNET.ImGui.GetIO().MouseDelta;
        }

        public static void Register(string title, PanelSpec spec, Func<IImGuiPanel> factory) =>
            FacesHost.Register(title, spec, factory);

        public static bool IsOpen(string title) => FacesHost.IsOpen(title);

        /// <summary>Whether a face is registered for the title.</summary>
        public static bool HasFace(string title) => FacesHost.HasFace(title);

        /// <summary>No face is popped out here.</summary>
        public static bool IsPopped(string title) => false;
        public static void Redock(string title) { }

        /// <summary>Opens and closes take effect at once here.</summary>
        public static bool IsTransitioning(string title) => false;

        /// <summary>A face added while running (a script window), by key, showing <paramref name="displayTitle"/>.</summary>
        public static void RegisterDynamic(string key, string displayTitle, PanelSpec spec, Func<IImGuiPanel> factory)
        {
            FacesHost.Register(key, spec, factory);
            FacesHost.SetDisplayTitle(key, displayTitle);
        }

        /// <summary>Removes a face added while running: it closes and goes.</summary>
        public static void Unregister(string key) => FacesHost.Unregister(key);

        /// <summary>A face's window shows another title (a chat window, its tab's name); it stays the same window.</summary>
        public static void SetDisplayTitle(string key, string displayTitle) => FacesHost.SetDisplayTitle(key, displayTitle);

        /// <summary>The faces' windows are placed in the host's own units.</summary>
        public static float PlacementScale() => 1f;

        /// <summary>A face asks for its window's place or size: applied when it next draws.</summary>
        public static void RequestPos(string title, System.Numerics.Vector2 logicalPos) => FacesHost.RequestPos(title, logicalPos);
        public static void RequestSize(string title, System.Numerics.Vector2 logicalSize) => FacesHost.RequestSize(title, logicalSize);

        /// <summary>The text size rows of a face's own popup: smaller, bigger, the steps, reset, use for all.</summary>
        public static void TextSizeRows(string title, float s, string heading = "Text size")
        {
            int step = RynthCore.Engine.UI.PanelTextScale.Get(title);
            int max = RynthCore.Engine.UI.PanelTextScale.SizeNames.Length - 1;
            int all = RynthCore.Engine.UI.PanelTextScale.GetAll();
            ImGuiNET.ImGui.TextUnformatted(heading);
            ImGuiNET.ImGui.BeginDisabled(step <= 0);
            if (ImGuiNET.ImGui.Button(PhosphorIcons.Minus + "##ts_smaller")) RynthCore.Engine.UI.PanelTextScale.SetForWindow(title, step - 1);
            ImGuiNET.ImGui.EndDisabled();
            ImGuiNET.ImGui.SameLine();
            ImGuiNET.ImGui.BeginDisabled(step >= max);
            if (ImGuiNET.ImGui.Button(PhosphorIcons.Plus + "##ts_bigger")) RynthCore.Engine.UI.PanelTextScale.SetForWindow(title, step + 1);
            ImGuiNET.ImGui.EndDisabled();
            ImGuiNET.ImGui.SameLine();
            ImGuiNET.ImGui.TextUnformatted(RynthCore.Engine.UI.PanelTextScale.Describe(step));
            int pick = step;
            if (ImGuiNET.ImGui.SliderInt("##ts_step", ref pick, 0, max, "%d", ImGuiNET.ImGuiSliderFlags.AlwaysClamp) && pick != step)
                RynthCore.Engine.UI.PanelTextScale.SetForWindow(title, pick);
            ImGuiNET.ImGui.BeginDisabled(step == all);
            if (ImGuiNET.ImGui.Button(PhosphorIcons.ArrowCounterClockwise + " Reset")) RynthCore.Engine.UI.PanelTextScale.ResetWindow(title);
            ImGuiNET.ImGui.EndDisabled();
            ImGuiNET.ImGui.SameLine();
            if (ImGuiNET.ImGui.Button("Use for all windows")) RynthCore.Engine.UI.PanelTextScale.UseForAll(step);
        }

        /// <summary>No pop-out windows here: the button that would pop one out has nothing to show.</summary>
        public static string PopOutGlyph => "";
        public static string PopOutTooltip => "";
        public static void TogglePopOut(string title) { }

        /// <summary>A chromeless face's "Text size" submenu, as the engine draws it.</summary>
        public static void TextSizeMenu(string title)
        {
            if (!ImGuiNET.ImGui.BeginMenu("Text size")) return;
            try
            {
                var sizes = RynthCore.Engine.UI.PanelTextScale.SizeNames;
                int step = RynthCore.Engine.UI.PanelTextScale.Get(title);
                for (int i = 0; i < sizes.Length; i++)
                {
                    string label = i == 0 ? "Normal" : RynthCore.Engine.UI.PanelTextScale.Describe(i);
                    if (ImGuiNET.ImGui.MenuItem(label, "", i == step) && i != step)
                        RynthCore.Engine.UI.PanelTextScale.SetForWindow(title, i);
                }
                ImGuiNET.ImGui.Separator();
                if (ImGuiNET.ImGui.MenuItem("Use for all windows"))
                    RynthCore.Engine.UI.PanelTextScale.UseForAll(step);
            }
            finally { ImGuiNET.ImGui.EndMenu(); }
        }

        public static void Open(string title) => FacesHost.Open(title);

        public static void Close(string title) => FacesHost.Close(title);
    }

    internal static partial class ImGuiPopOuts
    {
        /// <summary>No pop-out windows here.</summary>
        public static bool InPopOutFrame => false;

        /// <summary>The faces' frame count (ImGui's).</summary>
        public static int FrameNumber => ImGuiNET.ImGui.GetFrameCount();

        public static bool IsCursorOver(string title) => false;

        /// <summary>The faces' windows are drawn in the host's own coordinates.</summary>
        public static System.Numerics.Vector2 ClientOriginOnScreen() => System.Numerics.Vector2.Zero;

        /// <summary>The faces made a new font atlas: it is uploaded again.</summary>
        public static void ReplaceFontAtlas(nint oldAtlas, nint newAtlas) => FacesHost.FontsChanged?.Invoke();
    }
}

namespace RynthCore.Engine.D3D9
{
    /// <summary>The game client's video patch: the sidecar draws no game, so its one choice says so.</summary>
    internal static partial class VideoPatchPolicy
    {
        public static readonly string[] ComboItems = { "Not available here" };
    }

    internal static partial class VideoPatch
    {
        public static VideoPatchMode Mode => default;
        public static int FrameCapFps => 0;
    }
}

namespace RynthCore.Engine.ImGuiBackend.Panels
{
    /// <summary>A face the radar registers beside itself that isn't here (the loot window).</summary>
    internal sealed partial class LootWindowFace
    {
        public static void Register() { }
    }
}

namespace RynthCore.Engine.ImGuiBackend.Hud
{
    /// <summary>The monster HUD isn't drawn here: what faces feed it goes nowhere.</summary>
    internal static partial class HudFeed
    {
        public static void OnHealth(uint id, float prev, float ratio, uint max) { }
    }
}

namespace RynthCore.Engine.UI
{
    /// <summary>The Avalonia overlay isn't here; the radar's Ctrl-to-click-through setting lives on.</summary>
    internal static partial class AvaloniaOverlay
    {
        internal static volatile bool RadarCtrlGatedClickThrough;
    }

    internal static partial class PanelRouter
    {
        /// <summary>Every panel here is an ImGui face.</summary>
        public static PanelFace ResolveDockedFace(string title) => PanelFace.ImGui;

        /// <summary>The monsters panel is the Damage face (the Monsters face is retired).</summary>
        public static void ToggleMonsters() => Toggle("Damage");

        /// <summary>No pop-out windows here.</summary>
        public static bool CanPopOut => false;

        /// <summary>A face's window: opened if closed, closed if open.</summary>
        public static void Toggle(string title)
        {
            if (FacesHost.IsOpen(title)) FacesHost.Close(title);
            else FacesHost.Open(title);
        }
    }
}

namespace RynthCore.Engine.Plugins
{
    internal partial class LoadedPlugin
    {
        public string DisplayName { get; set; } = "";
        /// <summary>A plugin the host gave up on isn't listed here at all.</summary>
        public bool Failed { get; set; }
        /// <summary>The sidecar's plugins report no version through the faces.</summary>
        public string VersionString { get; set; } = "";
        /// <summary>The plugin's place in the host's list, plus one: what <see cref="ManagedPlugins.GetProcAddress"/> takes.</summary>
        public nint ModuleHandle { get; set; }
    }

    internal static partial class PluginManager
    {
        /// <summary>
        /// The sidecar's plugins, each with a handle <see cref="ManagedPlugins.GetProcAddress"/> reads. Each keeps one
        /// record for as long as it is loaded, as the engine's do: the script windows know their owner by it. One gone
        /// from the host loses its script windows.
        /// </summary>
        public static IReadOnlyList<LoadedPlugin> Plugins
        {
            get
            {
                var list = FacesHost.Plugins?.Invoke() ?? Array.Empty<PluginExports>();
                var plugins = new List<LoadedPlugin>(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    LoadedPlugin p = Named(list[i].Name);
                    p.ModuleHandle = i + 1;
                    plugins.Add(p);
                }
                foreach (string gone in Records.Keys.Where(n => !list.Any(x => x.Name == n)).ToList())
                {
                    RynthCore.Engine.UI.ScriptWindows.ScriptWindowRegistry.DropOwner(Records[gone]);
                    Records.Remove(gone);
                }
                return plugins;
            }
        }

        private static readonly Dictionary<string, LoadedPlugin> Records = new(StringComparer.Ordinal);

        /// <summary>The record of the plugin named <paramref name="name"/>, the same one each time.</summary>
        internal static LoadedPlugin Named(string name)
        {
            if (!Records.TryGetValue(name, out LoadedPlugin? p))
                Records[name] = p = new LoadedPlugin { DisplayName = name };
            return p;
        }

        public static event Action? PluginsUnloaded;

        internal static void RaiseUnloaded() => PluginsUnloaded?.Invoke();

        /// <summary>A plugin's remote command (its RynthPluginApplyRemoteCommand), as the engine sends it.</summary>
        internal static unsafe bool SendPluginCommand(string pluginName, string action, string value)
        {
            IntPtr export = 0;
            foreach (LoadedPlugin plugin in Plugins)
                if (plugin.DisplayName.Contains(pluginName, StringComparison.OrdinalIgnoreCase))
                {
                    export = ManagedPlugins.GetProcAddress(plugin.ModuleHandle, "RynthPluginApplyRemoteCommand");
                    break;
                }
            if (export == 0 || string.IsNullOrEmpty(action)) return false;
            IntPtr a = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi(action);
            IntPtr v = System.Runtime.InteropServices.Marshal.StringToHGlobalAnsi(value ?? string.Empty);
            try
            {
                ((delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)export)(a, v);
                return true;
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(a);
                System.Runtime.InteropServices.Marshal.FreeHGlobal(v);
            }
        }
    }

    internal static partial class ManagedPlugins
    {
        /// <summary>A plugin's export by name, from its export map.</summary>
        public static nint GetProcAddress(nint handle, string name)
        {
            var list = FacesHost.Plugins?.Invoke();
            int i = (int)handle - 1;
            if (list == null || i < 0 || i >= list.Count) return 0;
            return list[i].Exports.TryGetValue(name, out IntPtr p) ? p : 0;
        }
    }
}
