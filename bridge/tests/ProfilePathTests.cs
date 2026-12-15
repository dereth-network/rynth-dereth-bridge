// The bridge's settings profiles (ProfilePaths): a RynthAi profile imported from the player's Rynth names its nav,
// loot, meta and buff files by full paths into the Rynth install's suite folder. Before the plugins load, each such
// path is pointed at the data folder's copy where the copy exists, so RynthAi loads (and saves) the copy; a path with
// no copy is left as it was and reported; and nothing in the install's folder is written.

using System.Text.Json;
using Xunit;

namespace RynthSidecar.Tests;

public sealed class ProfilePathTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bridge-profiles-" + Guid.NewGuid().ToString("N"));
    private string Real => Path.Combine(_root, "Games", "RynthSuite");
    private string Data => Path.Combine(_root, "settings", "plugin-data", "rynth.dereth-bridge", "RynthSuite");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static string Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>An imported profile, as RynthAi writes one (fields, indented), naming the originals.</summary>
    private string Profile(string nav, string loot, string meta)
    {
        string json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["CurrentNavPath"] = nav,
            ["CurrentLootPath"] = loot,
            ["CurrentMetaPath"] = meta,
            ["CurrentBuffProfilePath"] = "",
            ["MonsterRules"] = new object[] { new Dictionary<string, object> { ["Name"] = "Default" } },
            ["NavProfileIdx"] = 1,
        }, new JsonSerializerOptions { WriteIndented = true });
        return Write(Path.Combine(Data, "RynthAi", "SettingsProfiles", "Coldeve", "_Rynthcaster", "Default.json"), json);
    }

    private static string Field(string profile, string name) =>
        JsonDocument.Parse(File.ReadAllText(profile)).RootElement.GetProperty(name).GetString()!;

    [Fact]
    public void A_profile_naming_an_original_loads_the_imported_copy_and_the_original_is_left_alone()
    {
        string realNav = Write(Path.Combine(Real, "RynthAi", "NavProfiles", "hunt.nav"), "uTank2 NAV 1.2\noriginal\n");
        string realLoot = Write(Path.Combine(Real, "RynthAi", "LootProfiles", "keep.utl"), "UTL original");
        string copyNav = Write(Path.Combine(Data, "RynthAi", "NavProfiles", "hunt.nav"), "uTank2 NAV 1.2\ncopy\n");
        string copyLoot = Write(Path.Combine(Data, "RynthAi", "LootProfiles", "keep.utl"), "UTL copy");
        DateTime navTime = File.GetLastWriteTimeUtc(realNav);
        // The meta was never imported: no copy.
        string realMeta = Path.Combine(Real, "RynthAi", "MetaFiles", "farm.af");
        // Written as a player's Rynth writes them: another case, forward slashes.
        string profile = Profile(realNav.Replace('\\', '/'), realLoot.ToUpperInvariant(), realMeta);

        ProfilePaths.Result r = ProfilePaths.PointAtCopies(Data, new[] { Real, null });

        Assert.Equal(1, r.Profiles);
        Assert.Equal(2, r.Pointed);
        Assert.Equal(copyNav, Field(profile, "CurrentNavPath"));
        Assert.Equal(copyLoot, Field(profile, "CurrentLootPath"), ignoreCase: true);
        // What RynthAi does with the profile at login: the route and the loot rules it loads are the copies.
        Assert.Equal("uTank2 NAV 1.2\ncopy\n", File.ReadAllText(Field(profile, "CurrentNavPath")));
        Assert.Equal("UTL copy", File.ReadAllText(Field(profile, "CurrentLootPath")));
        // No copy: left as it was, and said.
        Assert.Equal(realMeta, Field(profile, "CurrentMetaPath"));
        Assert.Equal(new[] { realMeta }, r.NoCopy);
        // The rest of the profile kept, and nothing of the install's written.
        Assert.Equal("Default", JsonDocument.Parse(File.ReadAllText(profile)).RootElement.GetProperty("MonsterRules")[0].GetProperty("Name").GetString());
        Assert.Equal("uTank2 NAV 1.2\noriginal\n", File.ReadAllText(realNav));
        Assert.Equal(navTime, File.GetLastWriteTimeUtc(realNav));
        Assert.Equal(new[] { realNav, realLoot }.OrderBy(p => p), Directory.EnumerateFiles(Real, "*", SearchOption.AllDirectories).OrderBy(p => p));

        // Run again (every start does): nothing left to point, nothing rewritten.
        DateTime profileTime = File.GetLastWriteTimeUtc(profile);
        ProfilePaths.Result again = ProfilePaths.PointAtCopies(Data, new[] { Real });
        Assert.Equal(0, again.Profiles);
        Assert.Equal(profileTime, File.GetLastWriteTimeUtc(profile));
    }

    [Fact]
    public void Paths_outside_the_install_are_kept_whatever_they_are()
    {
        string elsewhere = Write(Path.Combine(_root, "elsewhere", "RynthAi", "NavProfiles", "hunt.nav"), "x");
        Write(Path.Combine(Data, "RynthAi", "NavProfiles", "hunt.nav"), "copy");
        string profile = Profile(elsewhere, "hunt", "");

        ProfilePaths.Result r = ProfilePaths.PointAtCopies(Data, new[] { Real });

        Assert.Equal(0, r.Pointed);
        Assert.Equal(elsewhere, Field(profile, "CurrentNavPath"));
        Assert.Equal("hunt", Field(profile, "CurrentLootPath"));
        Assert.Empty(r.NoCopy);
    }
}
