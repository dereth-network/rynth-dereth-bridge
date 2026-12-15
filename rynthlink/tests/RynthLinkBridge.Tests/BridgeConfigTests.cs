using System;
using System.IO;
using RynthLinkBridge;
using Xunit;

namespace RynthLinkBridge.Tests;

public class BridgeConfigTests
{
    [Fact]
    public void A_relative_discovery_path_is_the_package_folders()
    {
        string root = Path.Combine(Path.GetTempPath(), "rynthlink-config-" + Guid.NewGuid().ToString("N"));
        string package = Path.Combine(root, "bridge");
        Directory.CreateDirectory(package);
        try
        {
            Environment.SetEnvironmentVariable("RYNTHLINK_DISCOVERY", null);
            Environment.SetEnvironmentVariable("RYNTHLINK_LOG", null);
            File.WriteAllText(Path.Combine(package, "bridge.json"), "{ \"discovery\": \"../link.json\", \"log\": \"logs/bridge.log\" }");
            BridgeConfig config = BridgeConfig.Load(package);
            Assert.Equal(Path.Combine(root, "link.json"), config.DiscoveryPath);
            Assert.Equal(Path.Combine(package, "logs", "bridge.log"), config.LogPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void An_absolute_discovery_path_is_itself()
    {
        string package = Path.Combine(Path.GetTempPath(), "rynthlink-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(package);
        try
        {
            Environment.SetEnvironmentVariable("RYNTHLINK_DISCOVERY", null);
            string link = Path.Combine(Path.GetTempPath(), "elsewhere", "link.json");
            File.WriteAllText(Path.Combine(package, "bridge.json"), "{ \"discovery\": \"" + link.Replace("\\", "/") + "\" }");
            Assert.Equal(Path.GetFullPath(link), BridgeConfig.Load(package).DiscoveryPath);
        }
        finally
        {
            Directory.Delete(package, recursive: true);
        }
    }
}
