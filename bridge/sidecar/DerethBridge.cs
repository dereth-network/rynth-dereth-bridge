// ============================================================================
//  rynth-sidecar - DerethBridge.cs
//  `rynth-sidecar bridge --data <dir> [--package <dir>]`: the sidecar as a Dereth plugin package
//  starts it (its launcher, rynth-dereth-bridge.exe, passes these). It runs the player's own Rynth
//  install's plugins, loaded in place, on the client that started it:
//
//    - the install: <data>\bridge.json's "install" and "suite", else the installer's entry in the
//      registry (InstallLocation), else HKCU/HKLM Software\Rynth CoreDir/SuiteDir, else
//      C:\Games\RynthCore and C:\Games\RynthSuite; its plugins are the ones the player's RynthCore
//      loads (%APPDATA%\RynthCore\engine.json's PluginPaths), else RynthAi alone, with its
//      Runtime\PluginShared;
//    - the release: the API its PluginShared SDK declares. This host's table is v100's layout, which
//      v101 kept, so it reports 101 for a 2026.12.13.1 install; a newer API is refused, by name;
//    - the plugins' data shared with the player's Rynth: RYNTHSUITE_DIR is the install's RynthSuite,
//      so RynthAi's profiles, metas, navs and loot, the Lua scripts and the other plugins' folders are
//      the ones the player's Rynth uses (Rynth already runs one copy per game client against them).
//      The first run copies that folder's files, but not its programs, to <data>\backup;
//    - the engine's own settings apart from the player's Rynth, since Dereth draws its windows itself:
//      RYNTHCORE_DIR (<data>\RynthCore), RYNTHNAV_NAVDATA
//      (<data>\RynthCore\NavData), the plugins' AppData (<data>\profile) and the faces' (<data>\faces),
//      set before anything else in the process asks for them;
//    - RynthNav's map: RynthNav writes _player.txt, atlas.txt, recalls.txt and custom-portals.txt in
//      its map folder, so it never gets the install's. <data>\RynthCore\NavData holds hard links to
//      the install's map files (nothing is written into the install) and copies of those four, made
//      again when the install's navdata.id changes, and <data>\RynthCore\MapPacks links to the
//      install's map packs; on another drive it has no map. Both sit where RynthCore's own code
//      looks, under its folder: the World Map's picture and vectors, the mini map and the place
//      names read them there, not from RynthNav's folder;
//    - the dats: RynthAi reads client_portal.dat and client_cell_1.dat beside its program, so they
//      are hard-linked (else copied) beside the sidecar from "dats", else the Dereth launcher's
//      library, else the usual AC folders.
//  It connects to the client first (the client gives a started program 10 seconds), with the
//  snapshot feed, so it joins a session already in the world.
// ============================================================================

using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace RynthSidecar;

public static class DerethBridge
{
    /// <summary>The API this host's table serves: v100's layout, which v101 left as it was.</summary>
    public const uint HighestApi = 101;

    /// <summary>The plugins' own chat words, claimed so the client routes them here.</summary>
    private static readonly string[] Claims =
        { "ra", "mt", "vt", "na", "rnav", "ub", "lua", "rn", "rdef", "rc", "rsort", "ro", "rv", "ginv" };

    private static readonly string[] PlayerNavFiles = { "_player.txt", "atlas.txt", "recalls.txt", "custom-portals.txt" };

    private sealed class Settings
    {
        public string Install { get; set; } = "";
        public string Suite { get; set; } = "";
        public List<string>? Plugins { get; set; }
        public string Dats { get; set; } = "";
        public string NavData { get; set; } = "link";
        public List<string>? Faces { get; set; }
        public bool OpenFaces { get; set; }
        public List<string>? Windows { get; set; }
        public List<string>? Commands { get; set; }
        /// <summary>Write every frame's messages and events to logs	race.tsv (diagnosis).</summary>
        public bool Trace { get; set; }
    }

    public static int Run(string dataDir, string? packageDir)
    {
        if (dataDir.Length == 0) { Console.Error.WriteLine("bridge: --data is required"); return 2; }
        string data = Path.GetFullPath(dataDir);
        // The player's own folders, before the plugins' are moved: where their RynthCore and Dereth keep things.
        string realAppData = Environment.GetEnvironmentVariable("APPDATA") ?? "";
        string realLocal = Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "";
        string coreData = Dir(data, "RynthCore"), navData = Dir(coreData, "NavData");
        string packs = Dir(coreData, "MapPacks");
        MoveOldNavData(Path.Combine(data, "NavData"), navData);
        string profile = Dir(data, "profile"), faces = Dir(data, "faces"), logs = Dir(data, "logs"), status = Dir(data, "status");
        Environment.SetEnvironmentVariable("RYNTHCORE_DIR", coreData);
        Environment.SetEnvironmentVariable("RYNTHNAV_NAVDATA", navData);
        Environment.SetEnvironmentVariable("RYNTH_FACES_DATA_DIR", faces);
        Environment.SetEnvironmentVariable(PluginProfile.EnvironmentVariable, profile);

        // A second client's bridge shares this folder: the logs are appended to by both, and what
        // is each run's own (its stop file, summary and trace) is named by its process id.
        var log = SharedLog.Open(Path.Combine(logs, "bridge.log"));
        int pid = Environment.ProcessId;
        void Say(string s)
        {
            string line = SharedLog.Line(s);
            log.WriteLine(line);
            Console.Error.WriteLine("rynth: " + s);
        }
        Say($"bridge: data {data}; {(Environment.Is64BitProcess ? 64 : 32)}-bit; {ClockPage.Describe()}");

        Settings settings = ReadSettings(Path.Combine(data, "bridge.json"), Say);
        string? core = FindCore(settings, Say);
        string? suite = FindSuite(settings, core);
        if (core == null || suite == null)
        {
            Say("no Rynth install found (the registry, then C:\\Games\\RynthCore): install Rynth, or name it in bridge.json");
            return 4;
        }
        string shared = Path.Combine(core, "Runtime", "PluginShared");
        Say($"Rynth install: {core}, plugins in {suite}, release {Release(core)}");

        uint? api = SharedApi(shared, out string why);
        if (api is not uint v) { Say($"can't read the install's plugin API: {why}"); return 4; }
        if (v > HighestApi)
        {
            Say($"this Rynth release's plugin API is {v}, newer than the {HighestApi} this bridge serves: its plugins stay off until the bridge is updated");
            return 5;
        }
        Environment.SetEnvironmentVariable("RYNTH_HEADLESS_API", v.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Say($"the install's plugin API is {v}; the host reports {v}");

        // The plugins' data is the player's own: set before anything in the process asks for it.
        Environment.SetEnvironmentVariable("RYNTHSUITE_DIR", suite);
        BackUpSuite(suite, Path.Combine(data, "backup"), Say);
        if (Directory.Exists(Path.Combine(data, "RynthSuite")))
            Say($"{Path.Combine(data, "RynthSuite")} is no longer used: the plugins use {suite}, as your Rynth does");

        List<string> plugins = PickPlugins(settings, suite, realAppData, Say);
        string? dats = FindDats(settings, realAppData, realLocal, Say);
        if (dats != null) LinkDats(dats, AppContext.BaseDirectory, Say);
        else Say("no dats found (bridge.json's \"dats\", the Dereth launcher's library): RynthAi's geometry is off");

        // RynthCore's own cimgui, from the install, when it is this process's kind: the plugins bind to it by name.
        string engineImGui = Path.Combine(core, "Runtime", "RynthCore.cimgui.dll");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RYNTH_CIMGUI")) && !Environment.Is64BitProcess && File.Exists(engineImGui))
            Environment.SetEnvironmentVariable("RYNTH_CIMGUI", engineImGui);

        var cfg = new SidecarConfig
        {
            // Stands in until the client names the player's account (HostRig.AccountIs).
            Account = "dereth",
            AcFolder = dats ?? "",
            SuiteDir = suite,
            StatusDir = status,
            LogFile = Path.Combine(logs, "sidecar.log"),
            Plugins = plugins,
            PluginShared = shared,
            Commands = settings.Commands ?? new List<string>(),
            Pace = "free",
            Claims = Claims.ToList(),
            Draw = true,
            Windows = settings.Windows ?? new List<string> { "RynthAi window:dashboard 40 40" },
            Faces = settings.Faces ?? FacesHostDefault(),
            OpenFaces = settings.OpenFaces,
            FacesData = faces,
            PluginProfile = profile,
            StopFile = Path.Combine(data, $"stop-{pid}"),
            Summary = Path.Combine(logs, $"summary-{pid}.txt"),
            ConnectFirst = true,
            Snapshot = true,
            ConfigDir = data,
            Trace = settings.Trace ? Path.Combine(logs, $"trace-{pid}.tsv") : "",
        };
        // RynthNav's map can take a while the first time: once connected, before the plugins load.
        if (!settings.NavData.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            string source = NavSource(core, realAppData);
            cfg.AfterConnect = () =>
            {
                LinkNavData(source, navData, Say);
                LinkPacks(Path.Combine(Path.GetDirectoryName(source) ?? source, "MapPacks"), packs, Say);
            };
        }
        File.Delete(cfg.StopFile);
        string? applied = PluginProfile.Apply(cfg);
        Say(applied != null ? $"the plugins' user folders: {applied}" : "the plugins' user folders could NOT be moved");
        NativeImGui.Use(Say);
        Say($"plugins: {string.Join(", ", plugins.Select(Path.GetFileNameWithoutExtension))}");
        int rc = MirrorRunner.Run(cfg);
        Say($"bridge: ended ({rc})");
        return rc;
    }

    private static List<string> FacesHostDefault() => new()
    {
        "Meta", "Nav", "LootEditor", "Damage", "Items", "ItemTool", "Lua", "Tracker", "Settings", "Radar",
        "DungeonMap", "RynthNav", "WorldMap", "MiniMap", "Chat", "Skills", "Inventory", "ItemCount", "Sense", "SpellBar",
    };

    /// <summary>The first run's copy of the suite folder's files, without its programs: the plugins
    /// write to the player's own files from now on. Never made again once there.</summary>
    private static void BackUpSuite(string suite, string backups, Action<string> say)
    {
        string done = Path.Combine(backups, "RynthSuite.done");
        if (File.Exists(done)) return;
        string target = Path.Combine(backups, "RynthSuite-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        int files = 0;
        long bytes = 0;
        try
        {
            foreach (string from in Directory.EnumerateFiles(suite, "*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(from);
                if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                string to = Path.Combine(target, Path.GetRelativePath(suite, from));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(from, to);
                files++;
                bytes += new FileInfo(from).Length;
            }
            File.WriteAllText(done, target);
            say($"your Rynth's plugin data backed up to {target}: {files} files, {bytes / 1024} KiB");
        }
        catch (Exception e) { say($"backing up your Rynth's plugin data stopped after {files} files ({e.GetType().Name}: {e.Message}); it is tried again at the next start"); }
    }

    private static string Dir(string root, string name)
    {
        string d = Path.Combine(root, name);
        Directory.CreateDirectory(d);
        return d;
    }

    private static Settings ReadSettings(string path, Action<string> say)
    {
        if (!File.Exists(path)) return new Settings();
        try
        {
            return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
            }) ?? new Settings();
        }
        catch (Exception e)
        {
            say($"{path}: {e.Message}; using the defaults");
            return new Settings();
        }
    }

    // ── the install ─────────────────────────────────────────────────────────

    private static bool IsCore(string? dir) =>
        !string.IsNullOrWhiteSpace(dir) && Directory.Exists(Path.Combine(dir, "Runtime", "PluginShared"));

    private static string? FindCore(Settings s, Action<string> say)
    {
        if (s.Install.Length > 0) return IsCore(s.Install) ? Path.GetFullPath(s.Install) : null;
        foreach (string? dir in UninstallLocations().Append(RegistryValue("CoreDir")).Append(@"C:\Games\RynthCore"))
            if (IsCore(dir)) return Path.GetFullPath(dir!.Trim().Trim('"'));
        return null;
    }

    private static string? FindSuite(Settings s, string? core)
    {
        foreach (string? dir in new[] { s.Suite, RegistryValue("SuiteDir"), core != null ? Path.Combine(Path.GetDirectoryName(core.TrimEnd('\\'))!, "RynthSuite") : null, @"C:\Games\RynthSuite" })
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir)) return Path.GetFullPath(dir);
        return null;
    }

    /// <summary>The RynthCore installer's InstallLocation, from every uninstall list (the user's first).</summary>
    private static IEnumerable<string?> UninstallLocations()
    {
        const string key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        var found = new List<string?>();
        foreach (RegistryKey root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using RegistryKey baseKey = RegistryKey.OpenBaseKey(root == Registry.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view);
                    using RegistryKey? list = baseKey.OpenSubKey(key);
                    if (list == null) continue;
                    foreach (string name in list.GetSubKeyNames())
                    {
                        using RegistryKey? app = list.OpenSubKey(name);
                        if (app?.GetValue("DisplayName") is string display && display.StartsWith("RynthCore", StringComparison.OrdinalIgnoreCase))
                            found.Add(app.GetValue("InstallLocation") as string);
                    }
                }
                catch { }
            }
        return found;
    }

    private static string? RegistryValue(string name)
    {
        foreach (RegistryKey root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using RegistryKey? k = root.OpenSubKey(@"Software\Rynth");
                if (k?.GetValue(name) is string v && v.Length > 0) return v;
            }
            catch { }
        }
        return null;
    }

    private static string Release(string core)
    {
        try
        {
            string[] lines = File.ReadAllLines(Path.Combine(core, "release.txt"));
            return lines.LastOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "?";
        }
        catch { return "?"; }
    }

    /// <summary>PluginContractVersion.Current, as the install's PluginShared SDK was built with it.</summary>
    private static uint? SharedApi(string shared, out string why)
    {
        why = "";
        string sdk = Path.Combine(shared, "RynthCore.PluginSdk.dll");
        try
        {
            using var fs = new FileStream(sdk, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var pe = new PEReader(fs);
            MetadataReader md = pe.GetMetadataReader();
            foreach (TypeDefinitionHandle th in md.TypeDefinitions)
            {
                TypeDefinition t = md.GetTypeDefinition(th);
                if (md.GetString(t.Name) != "PluginContractVersion") continue;
                foreach (FieldDefinitionHandle fh in t.GetFields())
                {
                    FieldDefinition f = md.GetFieldDefinition(fh);
                    if (md.GetString(f.Name) != "Current") continue;
                    ConstantHandle ch = f.GetDefaultValue();
                    if (ch.IsNil) continue;
                    BlobReader br = md.GetBlobReader(md.GetConstant(ch).Value);
                    return br.ReadUInt32();
                }
            }
            why = $"{sdk} names no PluginContractVersion.Current";
        }
        catch (Exception e) { why = $"{sdk}: {e.Message}"; }
        return null;
    }

    /// <summary>The plugins the player's RynthCore loads, as far as they are in the suite folder; else RynthAi.</summary>
    private static List<string> PickPlugins(Settings s, string suite, string realAppData, Action<string> say)
    {
        IEnumerable<string> named = s.Plugins ?? Enumerable.Empty<string>();
        if (s.Plugins == null)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(realAppData, "RynthCore", "engine.json")));
                if (doc.RootElement.TryGetProperty("PluginPaths", out JsonElement paths) && paths.ValueKind == JsonValueKind.Array)
                    named = paths.EnumerateArray().Select(p => p.GetString() ?? "").Where(p => p.Length > 0).ToList();
            }
            catch { }
        }
        var found = new List<string>();
        foreach (string n in named)
        {
            // A name ("RynthAi") is the suite's own; a path is taken as it is.
            string path = n.Contains('\\') || n.Contains('/') ? n : Path.Combine(suite, n, $"RynthCore.Plugin.{n}.dll");
            if (File.Exists(path)) found.Add(Path.GetFullPath(path));
            else say($"plugin {n}: not found ({path})");
        }
        if (found.Count == 0)
        {
            string ai = Path.Combine(suite, "RynthAi", "RynthCore.Plugin.RynthAi.dll");
            if (File.Exists(ai)) found.Add(ai);
        }
        return found;
    }

    // ── the dats ────────────────────────────────────────────────────────────

    private static readonly string[] DatFiles = { "client_portal.dat", "client_cell_1.dat" };

    private static bool HasDats(string? dir) =>
        !string.IsNullOrWhiteSpace(dir) && DatFiles.All(f => File.Exists(Path.Combine(dir, f)));

    private static string? FindDats(Settings s, string realAppData, string realLocal, Action<string> say)
    {
        var tried = new List<string?> { s.Dats };
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(realAppData, "Dereth", "launcher", "launcher-state.json")));
            if (doc.RootElement.TryGetProperty("dat_sets", out JsonElement sets) && sets.ValueKind == JsonValueKind.Array)
            {
                var all = sets.EnumerateArray().ToList();
                bool Shared(JsonElement e) => e.TryGetProperty("origin", out var o) && o.TryGetProperty("kind", out var k) && k.GetString() == "shared";
                foreach (JsonElement e in all.Where(Shared).Concat(all.Where(e => !Shared(e))))
                    if (e.TryGetProperty("path", out JsonElement p)) tried.Add(p.GetString());
            }
        }
        catch { }
        tried.Add(Path.Combine(realLocal, "Dereth", "launcher", "library", "end-of-retail"));
        foreach (string? d in tried)
            if (HasDats(d)) return Path.GetFullPath(d!);
        return RynthCore.Headless.Dat.DatFile.FindAcFolder(null);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existing, IntPtr reserved);

    /// <summary>A hard link of <paramref name="from"/> at <paramref name="to"/> (replacing a different file there), else a copy.</summary>
    private static string Link(string from, string to, bool copyIfNot)
    {
        if (File.Exists(to)) File.Delete(to);
        if (CreateHardLink(to, from, IntPtr.Zero)) return "linked";
        if (!copyIfNot) return $"not linked (error {Marshal.GetLastWin32Error()})";
        File.Copy(from, to);
        return "copied";
    }

    private static void LinkDats(string dats, string beside, Action<string> say)
    {
        foreach (string f in DatFiles)
        {
            string from = Path.Combine(dats, f), to = Path.Combine(beside, f);
            if (File.Exists(to) && new FileInfo(to).Length == new FileInfo(from).Length) continue;
            say($"{f}: {Link(from, to, copyIfNot: true)} beside the sidecar from {dats}");
        }
    }

    // ── RynthNav's map ──────────────────────────────────────────────────────

    private static string NavSource(string core, string realAppData)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(realAppData, "RynthCore", "rynthnav.json")));
            if (doc.RootElement.TryGetProperty("navDataDir", out JsonElement d) && d.GetString() is { Length: > 0 } dir && Path.IsPathFullyQualified(dir))
                return dir;
        }
        catch { }
        return Path.Combine(core, "NavData");
    }

    /// <summary>An earlier bridge kept RynthNav's map in <data>\NavData: the player's own places in it
    /// move to the map folder now used, and the rest is left for the player to delete.</summary>
    private static void MoveOldNavData(string old, string target)
    {
        if (!Directory.Exists(old)) return;
        foreach (string name in PlayerNavFiles)
        {
            string from = Path.Combine(old, name), to = Path.Combine(target, name);
            if (File.Exists(from) && !File.Exists(to)) File.Move(from, to);
        }
    }

    /// <summary>The install's map packs (the World Map's larger pictures), linked into <paramref
    /// name="target"/>; each is linked again when its size changes.</summary>
    private static void LinkPacks(string source, string target, Action<string> say)
    {
        if (!Directory.Exists(source)) return;
        int linked = 0, failed = 0;
        foreach (string from in Directory.EnumerateFiles(source))
        {
            string to = Path.Combine(target, Path.GetFileName(from));
            if (File.Exists(to) && new FileInfo(to).Length == new FileInfo(from).Length) continue;
            if (Link(from, to, copyIfNot: false) == "linked") linked++;
            else failed++;
        }
        if (linked + failed > 0)
            say($"RynthCore's map packs from {source}: {linked} linked, {failed} not (another drive?)");
    }

    private static void LinkNavData(string source, string target, Action<string> say)
    {
        if (!Directory.Exists(source)) { say($"RynthNav's map: {source} isn't there; RynthNav has no map"); return; }
        string id = File.Exists(Path.Combine(source, "navdata.id")) ? File.ReadAllText(Path.Combine(source, "navdata.id")).Trim() : "";
        string stampPath = Path.Combine(target, "linked-from.txt");
        string stamp = $"{source}|{id}";
        if (File.Exists(stampPath) && File.ReadAllText(stampPath) == stamp) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int linked = 0, copied = 0, failed = 0;
        foreach (string from in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(source, from);
            string to = Path.Combine(target, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (PlayerNavFiles.Contains(Path.GetFileName(from), StringComparer.OrdinalIgnoreCase))
            {
                // The player's own places: copied once, then RynthNav's here.
                if (!File.Exists(to)) { File.Copy(from, to); copied++; }
                continue;
            }
            if (Link(from, to, copyIfNot: false) == "linked") linked++;
            else if (++failed == 1)
                say($"RynthNav's map: can't link {from} (another drive?); RynthNav's map is missing what isn't linked");
        }
        if (failed == 0) File.WriteAllText(stampPath, stamp);
        say($"RynthNav's map from {source} ({id}): {linked} files linked, {copied} copied, {failed} not, in {clock.ElapsedMilliseconds} ms");
    }
}
