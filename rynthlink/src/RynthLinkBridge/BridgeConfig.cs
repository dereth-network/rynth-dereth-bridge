// The bridge's settings: bridge.json beside the program (the package's folder), each overridden by
// its environment variable. All optional. A relative path is the package folder's: "../link.json" is the
// link.json beside a package run in place from its folder.
//
//   discovery  RYNTHLINK_DISCOVERY  where rynth-host wrote its port and token
//                                   (default %LOCALAPPDATA%\RynthCore\link.json, rynth-host's own default)
//   datDir     RYNTHLINK_DAT_DIR    the dat folder told to Rynth in its hello (rynth-host's --ac-folder wins)
//   plugins    RYNTHLINK_PLUGINS    the optional plugins to ask Rynth for, by name (comma-separated)
//   panels     RYNTHLINK_PANELS     whether Rynth's windows show from the start (true unless "false")
//   log        RYNTHLINK_LOG        the log file (default rynthlink-bridge.log in the plugin's data folder)
//   logChat    RYNTHLINK_LOG_CHAT   whether Rynth's chat lines also go to the log ("true"; off by default)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using RynthLink;

namespace RynthLinkBridge;

public sealed class BridgeConfig
{
    /// <summary>What the bridge offers Rynth: every capability RynthLink 0.5 names.</summary>
    public static readonly string[] AllCapabilities = { "move", "jump", "select", "ui", "own_actions", "action_results", "draw3d", "replay" };

    public string DiscoveryPath { get; init; } = Frames.DefaultDiscoveryPath;
    public string DatDir { get; init; } = "";
    public IReadOnlyList<string> Plugins { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Capabilities { get; init; } = AllCapabilities;
    public bool PanelsVisible { get; init; } = true;
    public string? LogPath { get; init; }
    public bool LogChat { get; init; }

    public static BridgeConfig Load(string packageDir)
    {
        string file = Path.Combine(packageDir, "bridge.json");
        JsonElement root = default;
        bool have = false;
        if (File.Exists(file))
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            root = doc.RootElement.Clone();
            have = root.ValueKind == JsonValueKind.Object;
        }
        string? Text(string key, string env)
        {
            string? e = Environment.GetEnvironmentVariable(env);
            if (!string.IsNullOrWhiteSpace(e)) return e.Trim();
            return have && root.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        List<string> plugins = new();
        string? envPlugins = Environment.GetEnvironmentVariable("RYNTHLINK_PLUGINS");
        if (!string.IsNullOrWhiteSpace(envPlugins))
            plugins.AddRange(envPlugins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        else if (have && root.TryGetProperty("plugins", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            plugins.AddRange(list.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()!).Where(p => p.Length > 0));
        bool panels = true;
        string? envPanels = Environment.GetEnvironmentVariable("RYNTHLINK_PANELS");
        if (!string.IsNullOrWhiteSpace(envPanels)) panels = !envPanels.Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
        else if (have && root.TryGetProperty("panels", out JsonElement pv) && pv.ValueKind is JsonValueKind.True or JsonValueKind.False) panels = pv.GetBoolean();
        return new BridgeConfig
        {
            DiscoveryPath = Text("discovery", "RYNTHLINK_DISCOVERY") is { } d ? Place(d, packageDir) : Frames.DefaultDiscoveryPath,
            DatDir = Text("datDir", "RYNTHLINK_DAT_DIR") ?? "",
            Plugins = plugins,
            PanelsVisible = panels,
            LogPath = Text("log", "RYNTHLINK_LOG") is { } l ? Place(l, packageDir) : DefaultLog(packageDir),
            LogChat = string.Equals(Text("logChat", "RYNTHLINK_LOG_CHAT"), "true", StringComparison.OrdinalIgnoreCase),
        };
    }

    /// <summary>A path as a setting gives it: its environment variables expanded, a relative one the package folder's.</summary>
    private static string Place(string path, string packageDir) => Path.GetFullPath(Environment.ExpandEnvironmentVariables(path), packageDir);

    /// <summary>
    /// The plugin's data folder (Dereth's settings folder's plugin-data/&lt;id&gt;) when the package is in the
    /// settings folder's plugins folder; else the package's own folder.
    /// </summary>
    private static string DefaultLog(string packageDir)
    {
        var dir = new DirectoryInfo(packageDir);
        if (dir.Parent is { Name: "plugins", Parent: { } settings })
            return Path.Combine(settings.FullName, "plugin-data", dir.Name, "rynthlink-bridge.log");
        return Path.Combine(packageDir, "rynthlink-bridge.log");
    }
}
