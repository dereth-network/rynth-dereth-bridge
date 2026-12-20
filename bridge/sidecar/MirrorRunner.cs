// ============================================================================
//  rynth-sidecar - MirrorRunner.cs
//  `rynth-sidecar mirror --config <json> [--endpoint-file <file>]`: the sidecar. RynthCore's
//  headless host and its plugins over a FedSession, fed by a host of the plugin contract in
//  mirror mode (a Dereth client, or `replay-host`). The endpoint comes from the environment
//  (REMOTE_PLUGIN_ENDPOINT and REMOTE_PLUGIN_TOKEN, for a host that starts the sidecar) or
//  the host's endpoint file. It runs until the host says bye or closes, or until the stay is
//  up (or its stop file appears) and the end commands are done, then, with quitHost, until the
//  host has logged the character off and quit (HostSession); then it writes the world model
//  (dump), and a summary of the requests and what became of them.
// ============================================================================

using System.Diagnostics;
using RemotePlugin.Sdk;
using RynthCore.Headless.Dat;
using RynthCore.Headless.Host;
using RynthCore.Headless.Movement;

namespace RynthSidecar;

public static class MirrorRunner
{
    /// <summary>How long the plugins of a sidecar that joined in the world wait for the world's name.</summary>
    public const long WorldNameWaitMs = 5000;

    public static int Run(SidecarConfig cfg)
    {
        var clock = Stopwatch.StartNew();
        // A host that started this program waits only a few seconds for it: connect first, then the rest.
        ConnectionInfo? earlyInfo = null;
        RemotePluginConnection? early = null;
        if (cfg.ConnectFirst)
        {
            try
            {
                earlyInfo = ConnectionInfo.Discover(cfg.EndpointFile.Length > 0 ? cfg.EndpointFile : null);
                early = Connect(cfg, earlyInfo);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"can't connect{(earlyInfo != null ? $" to {earlyInfo}" : "")}: {e.Message}");
                return 1;
            }
            Console.Error.WriteLine($"connected to {earlyInfo}");
            cfg.AfterConnect?.Invoke();
        }
        // The dats: the config's folder, else beside the sidecar (where build.sh links them), else the usual places.
        // Spells, geometry, the host's raise prices and the faces' tables all come from this one folder.
        string? ac = DatFile.FindAcFolder(cfg.AcFolder.Length > 0 ? cfg.AcFolder : AppContext.BaseDirectory);
        using GeometryWalk? geo = ac != null ? GeometryWalk.Open(ac) : null;
        SpellTable? spells = ac != null ? SpellTable.Load(ac, out _) : null;

        MirrorLink? link = null;
        Trainer? trainer = null;
        Action<string>? note = null;
        // Each request goes to the host as the contract's calls; a raise or a train goes through the trainer, which
        // the contract raises a rank at a time.
        var fed = new FedSession(() => clock.ElapsedMilliseconds, new ForwardSink(r =>
        {
            bool? sent = trainer!.Take(r);
            if (sent == false) note?.Invoke($"[trainer] {r} not sent: one is under way, or no player's gesture is behind it");
            if (sent == null) link!.Request(r);
        }));
        link = new MirrorLink(fed, cfg.Claims);
        // The open vendor for the faces' buy box, through the contract.
        var vendors = VendorDesk.Over(link);
        // What the plugins draw in the world, to the host as its batch of world drawing.
        var drawing = new NavDrawing(link.CallThen);
        // The faces' side of the contract (the vendor, the game's pages and the drags), and the plugins' AcPanel.
        var contract = new HostContract(link, vendors, () => clock.ElapsedMilliseconds);
        trainer = new Trainer((a, args, done) => link.ActThen(a, args, done), () => contract.Activated);
        // The game's shortcut bar and the player's keys by action, for the table's five entries (toolbar, bindings).
        var keys = ShortcutsAndKeys.Over(link, () => contract.Activated, () => clock.ElapsedMilliseconds);
        keys.Tell = (text, ok) => fed.ShowChat(text, ok ? 1 : 2);
        link.OtherEvent += keys.OnEvent;
        link.OtherEvent += vendors.OnEvent;
        // The faces' settings files go to the sidecar's own folder, never a RynthCore install's.
        // The retail pictures and the skill tables come from the same dats as the host's (a folder already in the
        // environment wins).
        if (cfg.Draw && cfg.Faces.Count > 0)
        {
            Environment.SetEnvironmentVariable("RYNTH_FACES_DATA_DIR",
                cfg.FacesDataDir(Environment.GetEnvironmentVariable("RYNTH_FACES_DATA_DIR")));
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("RYNTH_FACES_AC_DIR")) && ac != null)
                Environment.SetEnvironmentVariable("RYNTH_FACES_AC_DIR", ac);
        }
        // The plugins' windows: their ImGui context is in place before they load.
        using PluginWindows? windows = cfg.Draw
            ? new PluginWindows((op, a) => link.Host?.Call(op, a), cfg.Windows.Select(PluginWindows.Parse), cfg.Faces, cfg.OpenFaces)
            : null;
        // RynthCore's host prices raises and trains from the dats it finds, the process's folder among them: the
        // run's own, as the faces' and the spells'.
        if (ac != null) Environment.CurrentDirectory = ac;
        using var rig = new HostRig(cfg, fed, geo, spells, () => clock.ElapsedMilliseconds, windows, ac, keys.Fill, slots =>
        {
            slots.Panels = contract;
            slots.Camera = contract;
            slots.Light = contract;
            slots.Trainer = trainer;
        });
        note = rig.Note;
        link.Log = rig.Note;
        keys.Log = rig.Note;
        trainer.Log = rig.Note;
        drawing.Log = rig.Note;
        if (windows != null)
        {
            windows.Log = rig.Note;
            if (rig.Plugins != null) windows.Attach(rig.Plugins, () => PluginWindows.PoseOf(fed.World.PlayerObject?.Position), rig.Slots);
        }
        double? lastFrame = null;
        using StreamWriter? trace = cfg.Trace.Length > 0 ? new StreamWriter(cfg.Trace) { AutoFlush = true } : null;
        link.Trace = trace;
        link.Command = line =>
        {
            contract.NoteGesture();
            rig.Say($"typed {line}: {(rig.Context.ActInvokeChatParser(line) ? "handled" : "refused")}");
        };
        link.Unsent = (r, why) =>
        {
            rig.Note($"[mirror] {r} was not sent ({why}): busy count {rig.Context.BusyCount} given back");
            if (rig.Context.BusyCount > 0) rig.Context.ForceResetBusy();
        };

        var session = new HostSession(cfg, link, fed, rig, () => clock.ElapsedMilliseconds);
        StreamWriter? digests = cfg.Digests.Length > 0 ? new StreamWriter(cfg.Digests) { AutoFlush = false } : null;
        double digestMs = 0;
        RemotePluginConnection? connection = null;
        if (windows?.FacesOn == true) RynthCore.Faces.FacesHost.Contract = contract;
        // The Spell Bar face's spell bars and casts: the host's spell bars, and the plugins' cast slot.
        var casting = new SpellCasting(link.CallThen, rig.Context, rig.Slots, () => clock.ElapsedMilliseconds);
        if (windows?.FacesOn == true) RynthCore.Faces.FacesHost.Casting = casting;
        if (windows != null)
        {
            windows.Carried = () => HostContract.Drag(link.Facts);
            // A press, a key or text on the windows is the player's gesture (the faces' and the plugins' requests).
            windows.Gesture = contract.NoteGesture;
        }
        using var stall = new StallWatch(rig.Note);
        bool toldNoWorld = false, joinedInWorld = false, heldForName = false, toldName = false;
        long joinedAtMs = 0;
        link.Stage = stall.Stage;
        link.Tick = frame =>
        {
            stall.Stage($"frame {frame.N}: vendors and contract");
            vendors.OnFrame();
            contract.OnFrame();
            casting.OnFrame();
            stall.Stage($"frame {frame.N}: keys");
            keys.OnFrame(fed.State == RynthCore.Headless.Session.SessionState.InWorld);
            if (digests != null)
            {
                // Before the plugins tick: the world as the frame left it.
                long t0 = Stopwatch.GetTimestamp();
                digests.WriteLine($"{frame.N}\t{WorldDump.Digest(fed.World)}");
                digestMs += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            }
            stall.Stage($"frame {frame.N}: the plugins' tick");
            rig.AccountIs(fed.Account);
            // Joined a character already in the world: the world's name comes with session.info's answer, not with the
            // login's messages (the snapshot keeps none from before the world). RynthAi files its settings under that
            // name as it hears the login, so the plugins' tick, and their login, wait for it: a few seconds at most.
            if (joinedInWorld && fed.WorldName.Length == 0 && clock.ElapsedMilliseconds - joinedAtMs < WorldNameWaitMs)
            {
                if (!heldForName) { heldForName = true; rig.Note("[mirror] joined in the world: the plugins wait for the world's name"); }
            }
            else
            {
                if (heldForName && !toldName) { toldName = true; rig.Note($"[mirror] the world is \"{fed.WorldName}\": the plugins go on"); }
                rig.Tick();
            }
            stall.Stage($"frame {frame.N}: world drawing");
            drawing.Send(rig.Context);
            if (windows != null)
            {
                // After the plugins' tick: what the player did on the windows, then the windows.
                stall.Stage($"frame {frame.N}: window events");
                foreach (HostEvent e in frame.Events) windows.Handle(e.Name, e.Data);
                double now = frame.LocalTime ?? clock.Elapsed.TotalSeconds;
                stall.Stage($"frame {frame.N}: the windows");
                windows.Frame(lastFrame is double was ? now - was : 1.0 / 30);
                lastFrame = now;
            }
            stall.Stage($"frame {frame.N}: the session");
            session.Tick();
            // Joined a character already in the world, with no snapshot of it (a client that kept none): the plugins
            // can't run on a world they didn't see arrive. Said once; a log-out and back in brings the whole login.
            if (!toldNoWorld && link.Frames >= 30 && joinedInWorld && fed.State != RynthCore.Headless.Session.SessionState.InWorld
                && fed.State != RynthCore.Headless.Session.SessionState.CharacterSelect)
            {
                toldNoWorld = true;
                rig.Say("joined a character already in the world, and the client sent no snapshot of it: the plugins wait for a log-in");
                fed.ShowChat("Rynth started after this character entered the world and couldn't see it arrive. Log out to the character screen and back in, and Rynth starts.", 1);
            }
            stall.Done(frame.N);
            if (rig.Finished && (!cfg.QuitHost || session.QuitOverdue)) connection?.Dispose();
        };

        ConnectionInfo info;
        if (early != null)
        {
            info = earlyInfo!;
            connection = early;
        }
        else
        {
            try { info = ConnectionInfo.Discover(cfg.EndpointFile.Length > 0 ? cfg.EndpointFile : null); }
            catch (Exception e) { rig.Say(e.Message); return 2; }
            try { connection = Connect(cfg, info); }
            catch (Exception e)
            {
                rig.Say($"can't connect to {info}: {e.Message}");
                return 1;
            }
        }
        Welcome w = connection.Welcome;
        joinedInWorld = string.Equals(w.Session, "world", StringComparison.OrdinalIgnoreCase);
        joinedAtMs = clock.ElapsedMilliseconds;
        rig.Say($"welcomed by {w.HostName} {w.HostVersion}: api {w.Api}, game {w.Game}, mode {w.Mode}, pace {w.Pace}, session {w.Session}; " +
                $"feeds [{string.Join(", ", w.Feeds)}], facts [{string.Join(", ", w.Facts)}], unavailable [{string.Join(", ", w.Unavailable)}]");
        connection.CallbackError = e => rig.Note($"[mirror] callback error: {e}");
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; rig.Stop(); };
        var live = connection;
        Watchdog.Start(info.HostPid, () => live!.End != null, cfg.StopFile, why =>
        {
            rig.Say($"exiting: {why}");
            Environment.Exit(3);
        });

        SessionEnd end = connection.RunMirror(link);
        fed.Closed();
        connection.Dispose();
        digests?.Dispose();

        string digest = WorldDump.Digest(fed.World);
        if (cfg.Dump.Length > 0) File.WriteAllBytes(cfg.Dump, WorldDump.Dump(fed.World, indented: true));
        string summary = Summary(link, fed, end, digest, digestMs, rig.Slots);
        if (cfg.Summary.Length > 0) File.WriteAllText(cfg.Summary, summary);
        rig.Say(summary);
        return end.Kind is SessionEndKind.Bye or SessionEndKind.Closed ? 0 : 1;
    }

    /// <summary>The hello, in mirror mode, with the feeds the sidecar reads (and the snapshot, with <see cref="SidecarConfig.Snapshot"/>).</summary>
    private static RemotePluginConnection Connect(SidecarConfig cfg, ConnectionInfo info)
    {
        // Active at the login and character screens too, so it hears the whole login (PlayerCreate first). A package
        // the host started is the package its plugin.toml describes, whatever this names.
        var manifest = PluginValue.Map(
            ("id", "rynth.sidecar"), ("name", "Rynth sidecar"), ("version", "0.1.0"), ("api", "0.8"), ("game", "dereth"),
            ("contexts", PluginValue.List("pregame", "world")),
            // The plugins' CameraAction works the host's camera (ui.camera), which a manifest must name.
            ("permissions", PluginValue.Map(("ui.camera", PluginValue.From("Turns and zooms the camera for the Rynth plugins that ask.")))));
        var feeds = new List<string> { Messages.FeedMessagesRaw, Messages.FeedFrameFacts, MirrorLink.ChatLinesFeed };
        if (cfg.Snapshot) feeds.Add(Messages.FeedSnapshot);
        return RemotePluginConnection.Connect(info, new HelloOptions
        {
            Manifest = manifest,
            Mode = PluginMode.Mirror,
            Pace = cfg.Pace == "lockstep" ? Pace.Lockstep : Pace.Free,
            Feeds = feeds.ToArray(),
        });
    }

    private static string Summary(MirrorLink link, FedSession fed, SessionEnd end, string digest, double digestMs,
        HostSlots? slots)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"ended: {end.Kind} {end.Reason}");
        sb.AppendLine($"frames {link.Frames}, messages {link.Messages} (received {fed.ReceivedCount}, of them game events with no envelope {fed.UnwrappedEvents}; sent {fed.SentCount}), chat lines {link.ChatLines}; digests {digestMs:F0} ms in all");
        sb.AppendLine($"world: {fed.World.Objects.Count} objects, player 0x{fed.World.Player.Id:X8}, final digest {digest}");
        sb.AppendLine("requests the source made, by op:");
        foreach (var (k, v) in link.RequestCounts) sb.AppendLine($"  {k}\t{v}");
        sb.AppendLine("contract calls made, by op or action:");
        foreach (var (k, v) in link.CallCounts) sb.AppendLine($"  {k}\t{v}");
        sb.AppendLine("requests with no contract call:");
        foreach (var (k, v) in link.Unmapped) sb.AppendLine($"  {k}\t{v.Count}\t{v.Why}");
        sb.AppendLine($"actions completed: {link.Completed}; run lock asked for again after a movement ended: {link.RunLockRestored}; " +
                      $"key presses and releases with nothing to send: {link.KeyNoOps}; " +
                      $"\"Casting X\" lines of the sidecar's own casts kept from the plugins: {link.OwnCastLines}; " +
                      $"casts dropped after waiting {HostSlots.CastDeferMaxMs / 1000} s for the body's motion: {slots?.CastDeferDropCount ?? 0}; " +
                      $"lines the host's bridge had printed already: {fed.DerivedLinesDropped}");
        sb.AppendLine("actions failed, by request and reason:");
        foreach (var (k, v) in link.FailedCounts) sb.AppendLine($"  {k}\t{v}");
        sb.AppendLine("call errors:");
        foreach (var (k, v) in link.ErrorCounts) sb.AppendLine($"  {k}\t{v}");
        return sb.ToString();
    }

    private sealed class ForwardSink : IRequestSink
    {
        private readonly Action<WorldRequest> _to;
        public ForwardSink(Action<WorldRequest> to) => _to = to;
        public void Request(WorldRequest request) => _to(request);
    }
}
