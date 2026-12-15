// ============================================================================
//  rynth-sidecar - Program.cs
//
//    rynth-sidecar record --config <json>
//    rynth-sidecar replay-host --recording <file> --endpoint-file <file>
//                  [--speed <x>] [--selection recorded|requested] [--calls <file>] [--frames <n>]
//    rynth-sidecar mirror --config <json> [--endpoint-file <file>] [--dump <file>] [--digests <file>]
//                  [--summary <file>] [--pace free|lockstep] [--no-plugins] [--stay <s>] [--log <file>] [--trace <file>]
//                  [--enter-world] [--stop-file <file>] [--quit-host]
//    rynth-sidecar compare digests <recording> <digests.tsv>
//    rynth-sidecar compare dumps <a.json> <b.json>
//    rynth-sidecar profile --config <json>      the user folders the plugins see (PluginProfile)
//    rynth-sidecar bridge --data <dir> [--package <dir>]   as a Dereth plugin package starts it (DerethBridge)
//    rynth-sidecar clock                        what is at acclient's game clock page, before and after the
//                                               host's own try at it (ClockPage)
// ============================================================================

using System.Globalization;

namespace RynthSidecar;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 0) return Usage();
        var opts = new Dictionary<string, string>(StringComparer.Ordinal);
        var rest = new List<string>();
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] is "--no-plugins" or "--enter-world" or "--quit-host") { flags.Add(args[i]); continue; }
            if (args[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length) opts[args[i]] = args[++i];
            else rest.Add(args[i]);
        }
        string Opt(string k, string d = "") => opts.TryGetValue(k, out string? v) ? v : d;

        try
        {
            switch (args[0])
            {
                case "record":
                {
                    SidecarConfig cfg = SidecarConfig.Load(Opt("--config"));
                    UseProfile(cfg);
                    return UdpRecorder.Run(cfg);
                }
                case "profile":
                    return PluginProfile.Print(SidecarConfig.Load(Opt("--config")));
                case "replay-host":
                    return ReplayHost.Run(new ReplayHost.Options(Opt("--recording"), Opt("--endpoint-file"),
                        double.Parse(Opt("--speed", "1"), CultureInfo.InvariantCulture), Opt("--selection", "recorded") == "requested",
                        Opt("--calls"), long.Parse(Opt("--frames", "0"), CultureInfo.InvariantCulture)));
                case "mirror":
                {
                    SidecarConfig cfg = SidecarConfig.Load(Opt("--config"));
                    // Before anything in the process asks where the user's folders are.
                    UseProfile(cfg);
                    NativeImGui.Use(Console.Error.WriteLine);
                    if (opts.ContainsKey("--endpoint-file")) cfg.EndpointFile = Opt("--endpoint-file");
                    if (opts.ContainsKey("--dump")) cfg.Dump = Opt("--dump");
                    if (opts.ContainsKey("--digests")) cfg.Digests = Opt("--digests");
                    if (opts.ContainsKey("--summary")) cfg.Summary = Opt("--summary");
                    if (opts.ContainsKey("--pace")) cfg.Pace = Opt("--pace");
                    if (opts.ContainsKey("--log")) cfg.LogFile = Opt("--log");
                    if (opts.ContainsKey("--trace")) cfg.Trace = Opt("--trace");
                    if (opts.ContainsKey("--stay")) cfg.StaySeconds = int.Parse(Opt("--stay"), CultureInfo.InvariantCulture);
                    if (opts.ContainsKey("--stop-file")) cfg.StopFile = Opt("--stop-file");
                    if (flags.Contains("--enter-world")) cfg.EnterWorld = true;
                    if (flags.Contains("--quit-host")) cfg.QuitHost = true;
                    if (flags.Contains("--no-plugins")) { cfg.Plugins.Clear(); cfg.Commands.Clear(); cfg.EndCommands.Clear(); cfg.StatusDir = ""; }
                    return MirrorRunner.Run(cfg);
                }
                case "bridge":
                    return DerethBridge.Run(Opt("--data"), opts.ContainsKey("--package") ? Opt("--package") : null);
                case "clock":
                    return ClockPage.Report();
                case "compare" when rest.Count == 3 && rest[0] == "digests":
                    return Compare.Digests(rest[1], rest[2]);
                case "compare" when rest.Count == 3 && rest[0] == "dumps":
                    return Compare.Dumps(rest[1], rest[2]);
                default:
                    return Usage();
            }
        }
        catch (Exception e) when (e is InvalidDataException or FileNotFoundException or IOException)
        {
            Console.Error.WriteLine($"{args[0]}: {e.Message}");
            return 2;
        }
    }

    /// <summary>The plugins' own user folders (PluginProfile), said on the console; a profile that couldn't be applied is said too.</summary>
    private static void UseProfile(SidecarConfig cfg)
    {
        string? dir = PluginProfile.Apply(cfg);
        Console.Error.WriteLine(dir != null
            ? $"plugins' user folders: {dir}"
            : "plugins' user folders: NOT moved (something asked for them first); the plugins write to this machine's profile");
    }

    private static int Usage()
    {
        Console.Error.WriteLine("usage: rynth-sidecar record --config <json>");
        Console.Error.WriteLine("       rynth-sidecar replay-host --recording <file> --endpoint-file <file> [--speed x] [--selection recorded|requested] [--calls <file>] [--frames n]");
        Console.Error.WriteLine("       rynth-sidecar mirror --config <json> [--endpoint-file f] [--dump f] [--digests f] [--summary f] [--pace free|lockstep] [--no-plugins] [--stay s] [--log f] [--trace f]");
        Console.Error.WriteLine("                            [--enter-world] [--stop-file f] [--quit-host]");
        Console.Error.WriteLine("       rynth-sidecar compare digests <recording> <digests.tsv> | compare dumps <a.json> <b.json>");
        Console.Error.WriteLine("       rynth-sidecar profile --config <json>   (the user folders the plugins see)");
        return 2;
    }
}
