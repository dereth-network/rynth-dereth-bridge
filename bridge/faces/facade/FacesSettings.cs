// The Settings tabs the faces show: the engine's tabs for the game client itself (its window, video and
// hotkeys) are left out, as nothing here can apply them (faces/faces.toml's rewrite of SettingsSchema.Tabs).

using System;
using System.Linq;
using RynthCore.Engine.UI.Data;

namespace RynthCore.Faces
{
    internal static class FacesSettings
    {
        /// <summary>The tabs that set only the game client and the engine's own hotkeys.</summary>
        public static readonly string[] Hidden = { "Game Client", "Hotkeys" };

        public static SettingsTab[] Shown(SettingsTab[] all) => all.Where(t => !Hidden.Contains(t.Name)).ToArray();
    }
}
