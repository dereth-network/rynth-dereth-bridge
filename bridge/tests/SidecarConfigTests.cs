// The sidecar's config: where the faces keep their settings files.

using RynthSidecar;
using Xunit;

namespace RynthSidecar.Tests;

public sealed class SidecarConfigTests
{
    private static SidecarConfig Loaded(string json)
    {
        string dir = Directory.CreateTempSubdirectory("sidecar-config-").FullName;
        string path = Path.Combine(dir, "mirror.json");
        File.WriteAllText(path, json);
        try { return SidecarConfig.Load(path); }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void The_faces_settings_folder_is_faces_data_beside_the_config_unless_one_is_named()
    {
        var plain = Loaded("""{ "account": "a", "faces": [ "Meta" ] }""");
        Assert.Equal(Path.Combine(plain.ConfigDir, "faces-data"), plain.FacesDataDir(null));

        var named = Loaded("""{ "account": "a", "facesData": "settings/faces" }""");
        Assert.Equal(Path.Combine(named.ConfigDir, "settings", "faces"), named.FacesDataDir(""));
    }

    [Fact]
    public void An_environment_value_for_the_faces_settings_folder_wins_over_the_config()
    {
        var named = Loaded("""{ "account": "a", "facesData": "settings/faces" }""");
        Assert.Equal("/elsewhere", named.FacesDataDir("/elsewhere"));
    }
}
