// The plugins' own user folders: a plugin's settings file (RynthInventory's, under %APPDATA%\RynthCore) lands under
// the sidecar's profile folder, never in this machine's profile, where a player's own RynthCore keeps its files.
// Windows keeps a process's answer for a user folder once asked, so the folders the sidecar gives its plugins are
// read from a sidecar of its own (`rynth-sidecar profile`), as a fresh process sees them.

using System.Diagnostics;
using Xunit;

namespace RynthSidecar.Tests;

public sealed class PluginProfileTests
{
    private static string Config(string dir, string json)
    {
        string path = Path.Combine(dir, "mirror.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void The_profile_folder_is_plugin_profile_beside_the_config_unless_one_is_named()
    {
        string dir = Directory.CreateTempSubdirectory("sidecar-profile-").FullName;
        try
        {
            var plain = SidecarConfig.Load(Config(dir, """{ "account": "a" }"""));
            Assert.Equal(Path.Combine(dir, "plugin-profile"), plain.PluginProfileDir(null));
            var named = SidecarConfig.Load(Config(dir, """{ "account": "a", "pluginProfile": "rynth/profile" }"""));
            Assert.Equal(Path.Combine(dir, "rynth", "profile"), named.PluginProfileDir(""));
            Assert.Equal(Path.GetFullPath(Path.Combine(dir, "elsewhere")), named.PluginProfileDir(Path.Combine(dir, "elsewhere")));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_plugins_settings_file_lands_under_the_sidecars_profile_folder()
    {
        string dir = Directory.CreateTempSubdirectory("sidecar-profile-").FullName;
        try
        {
            string config = Config(dir, """{ "account": "a" }""");
            Dictionary<string, string> seen = Folders(config);
            string profile = Path.Combine(dir, "plugin-profile");
            Assert.Equal(profile, seen["profile"]);

            // Where RynthInventory keeps its settings: %APPDATA%\RynthCore\rynthinventory.json.
            string settings = Path.Combine(seen["ApplicationData"], "RynthCore", "rynthinventory.json");
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(settings, "{}");
            Assert.StartsWith(profile + Path.DirectorySeparatorChar, Path.GetFullPath(settings), StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(Path.Combine(profile, "AppData", "Roaming", "RynthCore", "rynthinventory.json")));

            // And %LOCALAPPDATA% (RynthAi's session numbers, RynthDefective's hotkeys), never this machine's.
            Assert.Equal(Path.Combine(profile, "AppData", "Local"), seen["LocalApplicationData"]);
            string mine = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            Assert.False(Path.GetFullPath(settings).StartsWith(mine + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>`rynth-sidecar profile --config <paramref name="config"/>` in a process of its own: each folder it names.</summary>
    private static Dictionary<string, string> Folders(string config)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "rynth-sidecar.exe");
        var psi = File.Exists(exe)
            ? new ProcessStartInfo(exe)
            : new ProcessStartInfo("dotnet") { ArgumentList = { Path.Combine(AppContext.BaseDirectory, "rynth-sidecar.dll") } };
        psi.ArgumentList.Add("profile");
        psi.ArgumentList.Add("--config");
        psi.ArgumentList.Add(config);
        psi.RedirectStandardOutput = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.Environment.Remove(PluginProfile.EnvironmentVariable);
        using Process p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd();
        Assert.True(p.WaitForExit(60_000), "rynth-sidecar profile ended");
        Assert.True(p.ExitCode == 0, output);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split(' ', 2)).Where(w => w.Length == 2).ToDictionary(w => w[0], w => w[1]);
    }
}
