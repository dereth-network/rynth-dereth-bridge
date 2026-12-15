// rynthlink-bridge: Rynth in Dereth, through the author's own rynth-host. Dereth starts it as a
// plugin's program (its package's [process] table), with the endpoint and token in its environment;
// it connects to Dereth as a mirror plugin and to rynth-host as a RynthLink client, and ends when
// Dereth lets it go.
//
//   rynthlink-bridge [endpoint-file]
//
// With no argument it takes Dereth's endpoint from REMOTE_PLUGIN_ENDPOINT and REMOTE_PLUGIN_TOKEN;
// given an endpoint file (a client's plugin-endpoints/<pid>.json), it connects to that client of its
// own accord.

using System;
using System.IO;
using RemotePlugin.Sdk;

namespace RynthLinkBridge;

internal static class Program
{
    private static int Main(string[] args)
    {
        string packageDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        BridgeConfig config;
        try
        {
            config = BridgeConfig.Load(packageDir);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"rynthlink-bridge: bridge.json: {ex.Message}");
            return 2;
        }
        using var log = new Log(config.LogPath);
        log.Line($"rynthlink-bridge {Bridge.Version} starting (pid {Environment.ProcessId}); rynth-host's discovery file {config.DiscoveryPath}");

        ConnectionInfo info;
        try
        {
            info = ConnectionInfo.Discover(args.Length > 0 ? args[0] : null);
        }
        catch (Exception ex)
        {
            log.Line($"no way to reach Dereth: {ex.Message}");
            return 2;
        }

        var manifest = PluginValue.Map(
            ("id", "rynthlink.bridge"), ("name", "RynthLink"), ("version", Bridge.Version), ("api", "0.16"),
            ("game", "dereth"), ("contexts", PluginValue.List("pregame", "world")));
        var hello = new HelloOptions
        {
            Manifest = manifest,
            Mode = PluginMode.Mirror,
            Pace = Pace.Free,
            Feeds = new[] { Messages.FeedMessagesRaw, Messages.FeedFrameFacts, Messages.FeedSnapshot },
            Sdk = "rynthlink-bridge/" + Bridge.Version,
        };
        var bridge = new Bridge(config, log);
        try
        {
            using RemotePluginConnection connection = RemotePluginConnection.Connect(info, hello);
            connection.CallbackError = e => log.Line($"error in the bridge: {e}");
            // Every host frame on its own: the snapshot (a host frame numbered 0) must stay apart from
            // the stream for its replay.
            SessionEnd end = connection.RunMirror(bridge, new MirrorOptions { MergeFrames = false });
            log.Line($"Dereth ended the session: {end.Kind} {end.Reason}");
        }
        catch (RefusedException ex)
        {
            log.Line($"Dereth refused the bridge: {ex.Message}");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or ConnectionClosedException or System.Net.Sockets.SocketException)
        {
            log.Line($"Dereth's connection failed: {ex.Message}");
            return 1;
        }
        finally
        {
            bridge.Close();
        }
        return 0;
    }
}
