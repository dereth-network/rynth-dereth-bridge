// ============================================================================
//  rynth-sidecar - SidecarConfig.cs
//  One JSON file (comments allowed) for record and mirror runs. Passwords are never in it:
//  record mode reads the first line of passwordFile.
//
//  {
//    "account": "rynthbot", "character": "Rynthcaster",
//    "acFolder": "...",                  // the dats: spells, geometry (and RynthAi reads them beside the exe)
//    "suiteDir": "...", "statusDir": "...", "logFile": "...",
//    "plugins": [ ".../RynthCore.Plugin.RynthAi.dll" ],
//    "pluginShared": "...",              // their common dependencies (a RynthCore install's Runtime\PluginShared)
//    "commands": [ "/ra start" ],        // once in the world, 4 s after and 2 s apart ("!assess-self": identify the player)
//    "endCommands": [ "/ra stop" ],      // when staySeconds is up, 3 s apart
//    "staySeconds": 300,
//    // record
//    "host": "127.0.0.1", "port": 9708, "passwordFile": "...", "record": "...jsonl", "digestEvery": 1,
//    // mirror
//    "endpointFile": "...", "pace": "free" | "lockstep", "claims": [ "ra", "mt", "vt" ],
//    "dump": "...json", "digests": "...tsv", "summary": "...txt",
//    "draw": true, "faces": [ "Meta" ], "facesData": "faces-data",  // the faces' settings, beside the config
//    "pluginProfile": "plugin-profile",  // the plugins' own user folders (%APPDATA%, %LOCALAPPDATA%), beside the config
//    "enterWorld": true,                 // take the character in from the character list (HostSession)
//    "stopFile": "...",                  // stop when this file appears
//    "quitHost": true                    // when finished, the host logs the character off and quits
//  }
// ============================================================================

using System.Text.Json;

namespace RynthSidecar;

public sealed class SidecarConfig
{
    public string Account { get; set; } = "";
    public string? Character { get; set; }
    public string AcFolder { get; set; } = "";
    public string SuiteDir { get; set; } = "";
    public string StatusDir { get; set; } = "";
    public string LogFile { get; set; } = "";
    public List<string> Plugins { get; set; } = new();
    /// <summary>
    /// The folder a plugin's common dependencies come from when its own folder lacks them (a RynthCore install's
    /// Runtime\PluginShared), as the engine gives its managed plugins. Empty: the plugin's own folder, then the sidecar's.
    /// </summary>
    public string PluginShared { get; set; } = "";
    public List<string> Commands { get; set; } = new();
    public List<string> EndCommands { get; set; } = new();
    public int StaySeconds { get; set; }

    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 9708;
    public string PasswordFile { get; set; } = "";
    public string Record { get; set; } = "";
    public int DigestEvery { get; set; } = 1;

    public string EndpointFile { get; set; } = "";
    public string Pace { get; set; } = "free";
    public List<string> Claims { get; set; } = new();
    public string Dump { get; set; } = "";
    public string Digests { get; set; } = "";
    public string Summary { get; set; } = "";
    /// <summary>A file each message and event of every frame is written to, briefly (diagnosis).</summary>
    public string Trace { get; set; } = "";
    /// <summary>
    /// The plugins draw their windows (mirror): through a renderer-less ImGui whose frames go to the
    /// host as its windows of the plugin's own drawing (ui.immediate). Off, they get no ImGui context.
    /// </summary>
    public bool Draw { get; set; }
    /// <summary>
    /// With <see cref="Draw"/>, the plugins' surfaces drawn as windows of their own, each
    /// "plugin surface [x y]": "RynthAi window:dashboard 40 40".
    /// </summary>
    public List<string> Windows { get; set; } = new();
    /// <summary>
    /// With <see cref="Draw"/>, RynthCore's engine-drawn faces drawn here, by name, each opened at the
    /// start: "Meta" (the meta editor). They need the faces built (faces/generator/run.sh).
    /// </summary>
    public List<string> Faces { get; set; } = new();
    /// <summary>
    /// Where the faces keep their own settings files (column widths, the tracker's rows, ...): a folder,
    /// relative to the config's own. Empty: "faces-data" beside the config. Never RynthCore's own folders,
    /// so a player's RynthCore settings are left alone; RYNTH_FACES_DATA_DIR in the environment wins.
    /// </summary>
    public string FacesData { get; set; } = "";

    /// <summary>The folder the config was loaded from.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ConfigDir { get; set; } = "";

    /// <summary>The faces' settings folder: <paramref name="environment"/> (RYNTH_FACES_DATA_DIR) when set, else
    /// <see cref="FacesData"/> against the config's folder.</summary>
    public string FacesDataDir(string? environment) =>
        environment is { Length: > 0 } ? environment
        : Path.GetFullPath(FacesData.Length > 0 ? FacesData : "faces-data", ConfigDir.Length > 0 ? ConfigDir : Directory.GetCurrentDirectory());
    /// <summary>
    /// The plugins' own user folders (<see cref="RynthSidecar.PluginProfile"/>): a folder, relative to the config's
    /// own. Empty: "plugin-profile" beside the config. RYNTH_PLUGIN_PROFILE_DIR in the environment wins.
    /// </summary>
    public string PluginProfile { get; set; } = "";

    /// <summary>The plugins' profile folder: <paramref name="environment"/> (RYNTH_PLUGIN_PROFILE_DIR) when set, else
    /// <see cref="PluginProfile"/> against the config's folder.</summary>
    public string PluginProfileDir(string? environment) =>
        environment is { Length: > 0 } ? Path.GetFullPath(environment)
        : Path.GetFullPath(PluginProfile.Length > 0 ? PluginProfile : "plugin-profile", ConfigDir.Length > 0 ? ConfigDir : Directory.GetCurrentDirectory());

    /// <summary>Take the character into the world from the host's character list.</summary>
    public bool EnterWorld { get; set; }
    /// <summary>A file whose appearance stops the run.</summary>
    public string StopFile { get; set; } = "";
    /// <summary>When the run is finished, ask the host to log the character off and quit.</summary>
    public bool QuitHost { get; set; }
    /// <summary>
    /// Connect to the host before anything else (the dats, the plugins), for a host that gives a program it started a
    /// few seconds to connect; <see cref="AfterConnect"/> then runs before the plugins load.
    /// </summary>
    public bool ConnectFirst { get; set; }
    /// <summary>Ask for the snapshot feed: the state so far, for a sidecar that may join a session already in the world.</summary>
    public bool Snapshot { get; set; }
    /// <summary>With <see cref="Faces"/>, open them at the start (else they are there for /rc and the plugins' buttons).</summary>
    public bool OpenFaces { get; set; } = true;
    /// <summary>What to do once connected, before the plugins load (with <see cref="ConnectFirst"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Action? AfterConnect { get; set; }

    public static SidecarConfig Load(string path)
    {
        var cfg = JsonSerializer.Deserialize<SidecarConfig>(File.ReadAllText(path), new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? throw new InvalidDataException("empty config");
        if (cfg.Account.Length == 0) throw new InvalidDataException("config: no account");
        cfg.ConfigDir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        return cfg;
    }
}
