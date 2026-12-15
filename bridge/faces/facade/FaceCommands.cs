// RynthCore's own /rc commands for the faces, as the engine takes them from the chat bar (a line the player
// types or a plugin invokes): open and close a face by its name, or a plugin's own window by its title (RynthVision's
// Vision, RynthNet's Characters), the dashboard's Classic look, Settings on a tab. Any other /rc verb is RynthCore's
// engine's, which isn't here: it says so instead of going to the server.

using System;
using System.Collections.Generic;
using System.Linq;
using RynthCore.Engine.ImGuiBackend;
using RynthCore.Engine.ImGuiBackend.Panels;
using RynthCore.Engine.UI;
using RynthCore.Engine.UI.Data;

namespace RynthCore.Faces
{
    public static partial class FacesHost
    {
        /// <summary>Every face here, by the name a config or a command gives it (its class name, less "Face").</summary>
        public static readonly string[] Known =
        {
            "Meta", "Nav", "LootEditor", "Damage", "Items", "ItemTool", "Lua", "Tracker", "Settings", "Radar",
            "DungeonMap", "Classic", "RynthNav", "WorldMap", "MiniMap", "Chat", "Skills", "Inventory", "ItemCount",
            "Sense", "SpellBar", "ChatFilters", "DamageDetail",
        };

        /// <summary>
        /// The plugins' own windows (their manifests'), by title, as the engine's /rc ui reaches them: mode 1 opens, 0
        /// closes, 2 toggles, -1 asks; answers 1 open or 0 closed, null for no such window. Set by their host.
        /// </summary>
        public static Func<string, int, int?>? PluginWindow { get; set; }

        /// <summary>The plugins' own windows' titles, each with whether it is open, for /rc ui list.</summary>
        public static Func<IReadOnlyList<(string Title, bool Open)>>? PluginWindows { get; set; }

        /// <summary>The Classic look's tabs, as the engine's /rc dashboard tab takes them.</summary>
        private static string[] ClassicTabs => RynthAiDashboardState.ClassicTabKeys;

        /// <summary>
        /// A chat line that is one of RynthCore's /rc commands: taken (true) and answered through
        /// <paramref name="reply"/> (the text, and whether it went well). Any other line: false.
        /// </summary>
        public static bool HandleCommand(string line, Action<string, bool> reply)
        {
            string t = line.Trim();
            if (!t.Equals("/rc", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("/rc ", StringComparison.OrdinalIgnoreCase))
                return false;
            string[] words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string verb = words.Length > 1 ? words[1].ToLowerInvariant() : "";
            string[] args = words.Skip(2).ToArray();
            switch (verb)
            {
                case "ui":
                case "panels":
                    Panels(verb, args, reply);
                    break;
                case "dashboard":
                    Dashboard(args, reply);
                    break;
                case "settings":
                    if (!Show("Settings", reply, toggle: false)) break;
                    if (args.Length > 0)
                    {
                        string want = string.Join(' ', args);
                        var tab = SettingsSchema.Tabs.FirstOrDefault(x => x.Name.Equals(want, StringComparison.OrdinalIgnoreCase));
                        if (tab == null) { reply($"No Settings tab \"{want}\".", false); break; }
                        SettingsFace.RequestTab(tab.Name);
                    }
                    break;
                case "itemtool":
                    Show("ItemTool", reply, toggle: true);
                    break;
                case "inv":
                case "inventory":
                    Show("Inventory", reply, toggle: true);
                    break;
                case "itemcount":
                case "itemhud":
                    Show("ItemCount", reply, toggle: true);
                    break;
                case "sense":
                    Show("Sense", reply, toggle: true);
                    break;
                case "spellbar":
                    // As the engine: /rc spellbar [show|hide|toggle|status], toggle by default.
                    switch (args.Length > 0 ? args[0].ToLowerInvariant() : "toggle")
                    {
                        case "show": Show("SpellBar", reply, toggle: false); break;
                        case "hide":
                            Close(TitleOf("SpellBar"));
                            reply(TitleOf("SpellBar") + " closed.", true);
                            break;
                        case "toggle": Show("SpellBar", reply, toggle: true); break;
                        case "status":
                            uint[][]? bars = RynthCore.Engine.Compatibility.AcSpellFavorites.Tabs;
                            RynthCore.Engine.Compatibility.AcSpellFavorites.Want();
                            reply($"Spell bar window is {(IsOpen(TitleOf("SpellBar")) ? "open" : "closed")}. " + (bars == null
                                ? "The spell bars aren't read yet; try again in a moment."
                                : SpellBarModel.DescribeTabs(bars) + "."), true);
                            break;
                        default: reply("Usage: /rc spellbar [show|hide|toggle|status]", false); break;
                    }
                    break;
                case "characters":
                case "chars":
                    // RynthNet's Characters window: a plugin window, keyed by its title, as the engine opens it.
                    if (PluginWindow?.Invoke("Characters", 2) is int chars)
                        reply(chars == 1 ? "Characters opened." : "Characters closed.", true);
                    else
                        reply("The Characters window comes with the RynthNet plugin.", false);
                    break;
                case "skills":
                    // As the engine: /rc skills [show|hide|toggle], toggle by default.
                    switch (args.Length > 0 ? args[0].ToLowerInvariant() : "toggle")
                    {
                        case "show": Show("Skills", reply, toggle: false); break;
                        case "hide":
                            Close(TitleOf("Skills"));
                            reply(TitleOf("Skills") + " closed.", true);
                            break;
                        case "toggle": Show("Skills", reply, toggle: true); break;
                        default: reply("Usage: /rc skills [show|hide|toggle]", false); break;
                    }
                    break;
                case "oracle-skills":
                    // RynthOracle's Skills, Attributes and Progress tabs: which body of the Skills face its window draws
                    // under its tab strip (the carried ScriptWindowFace draws it), as the engine takes the command. Oracle
                    // sends it at each tab change, so a good one answers nothing, as the engine's does to a plugin.
                    int? embed = OracleSkillsTab(string.Join(' ', args));
                    if (embed == null)
                    {
                        reply("Usage: /rc oracle-skills <skills|attrs|progress|off>", false);
                        break;
                    }
                    OracleSkillsEmbed.Announce();
                    if (embed < 0) OracleSkillsEmbed.Clear();
                    else OracleSkillsEmbed.SetActiveTab(embed.Value);
                    break;
                case "":
                    reply("RynthCore here: /rc ui list | open|close|toggle <panel>, /rc dashboard classic|modern|tab <tab>, /rc settings [tab], /rc itemtool, /rc inventory, /rc itemcount, /rc skills [show|hide|toggle]", true);
                    break;
                default:
                    reply($"/rc {verb} isn't available here (it is RynthCore's engine's).", false);
                    break;
            }
            return true;
        }

        /// <summary>"/rc oracle-skills"'s word as the engine reads it: 0 Skills, 1 Attributes, 2 Progress, -1 off; null for another.</summary>
        internal static int? OracleSkillsTab(string arg) => arg.Trim().ToLowerInvariant() switch
        {
            "off" or "clear" or "none" or "-1" => -1,
            "0" or "skills" or "skill" => 0,
            "1" or "attrs" or "attributes" or "vitals" => 1,
            "2" or "progress" or "progression" => 2,
            _ => null,
        };

        private static void Panels(string verb, string[] args, Action<string, bool> reply)
        {
            string action = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
            if (action == "list")
            {
                var windows = PluginWindows?.Invoke() ?? Array.Empty<(string Title, bool Open)>();
                reply("Panels: " + string.Join(", ", Known.Select(n => TitleOf(n) + (IsOpen(TitleOf(n)) ? " (open)" : ""))
                    .Concat(windows.Select(w => w.Title + (w.Open ? " (open)" : "")))), true);
                return;
            }
            string? name = args.Length > 1 ? Resolve(string.Join(' ', args.Skip(1))) : null;
            // Not a face: a plugin's own window by its title (RynthVision's Vision), as the engine's panels include them.
            int mode = action switch { "open" => 1, "close" => 0, "toggle" => 2, _ => -2 };
            if (name == null && args.Length > 1 && mode >= 0 && PluginWindow?.Invoke(string.Join(' ', args.Skip(1)), mode) is int state)
            {
                reply($"{string.Join(' ', args.Skip(1))} {(state == 1 ? "opened" : "closed")}.", true);
                return;
            }
            if (name == null)
            {
                reply(args.Length > 1 ? $"No panel \"{string.Join(' ', args.Skip(1))}\" here: /rc {verb} list" : $"Usage: /rc {verb} open|close|toggle <panel>", false);
                return;
            }
            switch (action)
            {
                case "open": Show(name, reply, toggle: false); break;
                case "close":
                    Close(TitleOf(name));
                    if (name == "Classic") RynthAiDashboardState.SetClassic(false);
                    reply(TitleOf(name) + " closed.", true);
                    break;
                case "toggle": Show(name, reply, toggle: true); break;
                default: reply($"Usage: /rc {verb} open|close|toggle <panel>", false); break;
            }
        }

        private static void Dashboard(string[] args, Action<string, bool> reply)
        {
            string a = args.Length > 0 ? args[0].ToLowerInvariant() : "";
            switch (a)
            {
                case "classic":
                    EnsureRegistered("Classic");
                    RynthAiDashboardState.SetClassic(true);
                    reply("RynthAi dashboard: Classic look.", true);
                    break;
                case "modern":
                    RynthAiDashboardState.SetClassic(false);
                    reply("RynthAi dashboard: Modern look.", true);
                    break;
                case "tab" when args.Length > 1 && Array.IndexOf(ClassicTabs, args[1].ToLowerInvariant()) is int i and >= 0:
                    EnsureRegistered("Classic");
                    RynthAiDashboardState.SetClassicTab(i);
                    // The last tabs are the Advanced Options' (Loot, Advanced), which it shows, as the engine does.
                    if (i >= ClassicTabs.Length - RynthAiDashboardState.ClassicAdvancedTabs) RynthAiDashboardState.SetClassicAdvanced(true);
                    RynthAiDashboardState.SetClassic(true);
                    reply($"RynthAi dashboard: Classic look, {ClassicTabs[i]} tab.", true);
                    break;
                default:
                    reply("Usage: /rc dashboard classic|modern|tab <" + string.Join("|", ClassicTabs) + ">", false);
                    break;
            }
        }

        /// <summary>Opens (or, with <paramref name="toggle"/>, closes an open) face, registering it first.</summary>
        private static bool Show(string name, Action<string, bool> reply, bool toggle)
        {
            if (!EnsureRegistered(name))
            {
                reply($"{name} isn't available here.", false);
                return false;
            }
            string title = TitleOf(name);
            if (toggle && IsOpen(title))
            {
                Close(title);
                if (name == "Classic") RynthAiDashboardState.SetClassic(false);
                reply(title + " closed.", true);
                return true;
            }
            if (name == "Classic") RynthAiDashboardState.SetClassic(true);
            Open(title);
            reply(title + " opened.", true);
            return true;
        }

        /// <summary>
        /// The plugin API's SetPanelOpen (v89), as the engine answers it: a face by its key (its title or its name,
        /// "Monsters" being the Damage panel it was retired into), mode 1 open, 0 close, 2 toggle, -1 ask. Returns
        /// 1 open or 0 closed as it will be, -1 for no such panel or a bad call. The change lands on the faces' next
        /// frame (a plugin may ask from its tick). A key with no face here is logged once, so a button that opens
        /// nothing says so.
        /// </summary>
        public static int SetPanelOpen(string? key, int mode)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(key) || key.Length > 128 || mode is < -1 or > 2) return -1;
                string k = key.Trim();
                if (k.Equals("Monsters", StringComparison.OrdinalIgnoreCase)) k = "Damage";
                string? name = Resolve(k);
                if (name == null)
                {
                    lock (UnknownPanels)
                        if (UnknownPanels.Add(k)) Say($"[faces] a plugin asked for the panel \"{k}\", which isn't here");
                    return -1;
                }
                bool open = IsOpen(TitleOf(name));
                bool want = mode switch { 0 => false, 1 => true, 2 => !open, _ => open };
                if (mode != -1 && want != open) PendingPanels.Enqueue((name, want));
                return want ? 1 : 0;
            }
            catch { return -1; }
        }

        private static readonly HashSet<string> UnknownPanels = new(StringComparer.OrdinalIgnoreCase);
        private static readonly System.Collections.Concurrent.ConcurrentQueue<(string Name, bool Open)> PendingPanels = new();

        /// <summary>The faces a plugin opened or closed since the last frame, on the faces' own thread.</summary>
        private static void ApplyPendingPanels()
        {
            while (PendingPanels.TryDequeue(out var p))
            {
                string title = TitleOf(p.Name);
                if (p.Open)
                {
                    if (!EnsureRegistered(p.Name)) continue;
                    if (p.Name == "Classic") RynthAiDashboardState.SetClassic(true);
                    if (!IsOpen(title)) Open(title);
                }
                else if (IsOpen(title))
                {
                    Close(title);
                    if (p.Name == "Classic") RynthAiDashboardState.SetClassic(false);
                }
            }
        }

        /// <summary>A face named by its config name or its title (case and spaces aside); null when none.</summary>
        private static string? Resolve(string what)
        {
            static string Key(string s) => s.Replace(" ", "").ToLowerInvariant();
            string k = Key(what);
            return Known.FirstOrDefault(n => Key(n) == k || Key(TitleOf(n)) == k);
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Titles = new();

        /// <summary>A face's window title: its class's Title, else its name.</summary>
        private static string TitleOf(string name)
        {
            if (Titles.TryGetValue(name, out string? t)) return t;
            var type = typeof(FacesHost).Assembly.GetType($"RynthCore.Engine.ImGuiBackend.Panels.{name}Face");
            t = type?.GetField("Title", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)?.GetValue(null) as string ?? name;
            Titles[name] = t;
            return t;
        }

        private static bool EnsureRegistered(string name)
        {
            if (Faces.ContainsKey(TitleOf(name))) return true;
            if (!Known.Contains(name) || !RegisterFace(name, out _)) return false;
            // What it opens itself (Damage's Monster Detail, Chat's filters) comes with it, as at the start.
            foreach (string companion in Companions.GetValueOrDefault(name, Array.Empty<string>()))
                RegisterFace(companion, out _);
            return Faces.ContainsKey(TitleOf(name));
        }

        /// <summary>The Classic window follows the dashboard's look (RynthCore keeps it across sessions): a command
        /// or the Classic look's own Modern button switches it.</summary>
        private static void SyncClassic()
        {
            if (!Faces.TryGetValue(ClassicFace.Title, out Face? f)) return;
            bool want = RynthAiDashboardState.Classic;
            if (want && !f.Open) Open(ClassicFace.Title);
            else if (!want && f.Open) Close(ClassicFace.Title);
        }
    }
}
