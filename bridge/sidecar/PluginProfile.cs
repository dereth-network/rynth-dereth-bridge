// ============================================================================
//  rynth-sidecar - PluginProfile.cs
//  The plugins' own user folders. RynthSuite's plugins keep settings and data in the user's special
//  folders (Environment.GetFolderPath): RynthInventory, RynthOracle and RynthVision under
//  %APPDATA%\RynthCore, RynthAi's dashboard and session numbers under %APPDATA% and %LOCALAPPDATA%,
//  RynthDefective reads RynthCore's hotkeys from %LOCALAPPDATA%. In the sidecar they get a profile
//  folder of the sidecar's own instead (the config's "pluginProfile", "plugin-profile" beside the
//  config by default; RYNTH_PLUGIN_PROFILE_DIR in the environment wins, as RYNTH_FACES_DATA_DIR does
//  for the faces), so a player's RynthCore install keeps its own files and this machine's profile is
//  never written.
//
//  Windows finds those folders from USERPROFILE (and APPDATA, LOCALAPPDATA) as the process has them
//  the first time each folder is asked for, and keeps the answer: so Apply runs before anything in
//  the process asks, first thing in Program.
// ============================================================================

namespace RynthSidecar;

public static class PluginProfile
{
    public const string EnvironmentVariable = "RYNTH_PLUGIN_PROFILE_DIR";

    /// <summary>The special folders the plugins use, as this process finds them now.</summary>
    public static readonly Environment.SpecialFolder[] Folders =
    {
        Environment.SpecialFolder.ApplicationData,
        Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolder.Personal,
    };

    /// <summary>
    /// Points this process's user folders at the plugins' profile folder (made, with its AppData\Roaming,
    /// AppData\Local and Documents) and answers it; null when the folders could not be moved because
    /// something in the process had asked for one already (logged by the caller).
    /// </summary>
    public static string? Apply(SidecarConfig cfg)
    {
        string dir = cfg.PluginProfileDir(Environment.GetEnvironmentVariable(EnvironmentVariable));
        string roaming = Path.Combine(dir, "AppData", "Roaming");
        string local = Path.Combine(dir, "AppData", "Local");
        Directory.CreateDirectory(roaming);
        Directory.CreateDirectory(local);
        Directory.CreateDirectory(Path.Combine(dir, "Documents"));
        Environment.SetEnvironmentVariable("USERPROFILE", dir);
        Environment.SetEnvironmentVariable("APPDATA", roaming);
        Environment.SetEnvironmentVariable("LOCALAPPDATA", local);
        return Holds(dir) ? dir : null;
    }

    /// <summary>Whether the plugins' special folders are under <paramref name="dir"/> in this process.</summary>
    public static bool Holds(string dir)
    {
        string root = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Folders.Take(2).All(f =>
            Path.GetFullPath(Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify) + Path.DirectorySeparatorChar)
                .StartsWith(root, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>`rynth-sidecar profile --config f`: the profile applied, then each folder the plugins see, one a line.</summary>
    public static int Print(SidecarConfig cfg)
    {
        string? dir = Apply(cfg);
        Console.WriteLine($"profile {dir ?? "(not applied)"}");
        foreach (Environment.SpecialFolder f in Folders)
            Console.WriteLine($"{f} {Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify)}");
        return dir != null ? 0 : 1;
    }
}
