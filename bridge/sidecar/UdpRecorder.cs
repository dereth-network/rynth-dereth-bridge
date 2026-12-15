// ============================================================================
//  rynth-sidecar - UdpRecorder.cs
//  `rynth-sidecar record --config <json>`: one character on its own UDP session, run as
//  rynth-headless runs it (its plugins, its commands, its walking), with a tap on the
//  session. Each tick becomes one recorded frame: the messages received (as the session
//  applied them) and sent, the chat lines the host made of them, the requests the plugins'
//  actions became, and at the end of the tick the selection, the player's place and the
//  world model's digest. That is the stream a client in mirror mode hands a sidecar.
// ============================================================================

using System.Diagnostics;
using RynthCore.Headless.Dat;
using RynthCore.Headless.Host;
using RynthCore.Headless.Movement;
using RynthCore.Headless.Net;
using RynthCore.Headless.Session;

namespace RynthSidecar;

public static class UdpRecorder
{
    public static int Run(SidecarConfig cfg)
    {
        if (cfg.Record.Length == 0) { Console.Error.WriteLine("config: record names no file"); return 2; }
        string password = cfg.PasswordFile.Length > 0 ? File.ReadLines(cfg.PasswordFile).First().Trim() : Environment.GetEnvironmentVariable("RYNTH_PW") ?? "";
        if (password.Length == 0) { Console.Error.WriteLine("no password (passwordFile or RYNTH_PW)"); return 2; }

        var clock = Stopwatch.StartNew();
        string? ac = DatFile.FindAcFolder(cfg.AcFolder.Length > 0 ? cfg.AcFolder : null);
        using GeometryWalk? geo = ac != null ? GeometryWalk.Open(ac) : null;
        SpellTable? spells = ac != null ? SpellTable.Load(ac, out _) : null;

        using UdpLink link = UdpLink.Open(cfg.Host, cfg.Port);
        ClientSession session = ClientSession.Connect(link, new SessionOptions
        {
            Account = cfg.Account,
            Character = cfg.Character,
            PickFirstCharacter = cfg.Character == null,
        });
        if (geo != null)
        {
            session.Walker = geo;
            geo.TrackDoors(session.World);
        }

        var requests = new RequestLog();
        var tap = new TapSource(session, requests);
        using var rig = new HostRig(cfg, tap, geo, spells, () => clock.ElapsedMilliseconds, datFolder: ac);
        session.Log += rig.Note;
        rig.Say($"{(geo != null ? "walking on the dats in " + ac : "no dats: flat walking")}; recording to {cfg.Record}");

        var frame = new RecordedFrame();
        session.RawMessage += (_, m) => frame.Received.Add(m.ToArray());
        session.Transport.MessageSent += m => frame.Sent.Add(m.ToArray());
        // The chat window's lines as the host prints them (HostBridge's own sources, not plugin echoes).
        session.Chat += l => frame.Chat.Add((l.ChatType, HostBridge.ChatText(l)));
        session.World.TransientMessage += t => frame.Chat.Add((0x05, t));
        session.World.InventoryFailed += (_, code) => { if (RetailErrorText.For(code) is { } t) frame.Chat.Add((0x05, t)); };
        session.World.Error += (code, text) => { if (text.Length == 0 && RetailErrorText.For(code) is { } t) frame.Chat.Add((0x05, t)); };

        using var writer = new RecordingWriter(cfg.Record, new[]
        {
            ("started", DateTimeOffset.Now.ToString("O")),
            ("server", $"{cfg.Host}:{cfg.Port}"),
            ("account", cfg.Account),
            ("character", cfg.Character ?? ""),
            ("plugins", string.Join(";", cfg.Plugins.Select(Path.GetFileName))),
        });

        int ctrlC = 0;
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; if (++ctrlC == 1) rig.Stop(); };

        session.Start(password);
        long n = 0;
        double digestMs = 0;
        long digests = 0, loggingOutSince = -1;
        var links = new List<UdpLink> { link };
        while (!session.Finished && ctrlC < 2)
        {
            UdpLink.WaitAny(links, 15);
            session.Tick();
            rig.Tick();

            frame.N = ++n;
            frame.T = session.NowMs;
            frame.Server = session.ServerTimeNow;
            frame.Selection = rig.Context.SelectedId;
            frame.Place = session.World.PlayerObject?.Position;
            if (cfg.DigestEvery > 0 && (n % cfg.DigestEvery == 0 || frame.Received.Count > 0))
            {
                long t0 = Stopwatch.GetTimestamp();
                frame.Digest = WorldDump.Digest(session.World);
                digestMs += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                digests++;
            }
            writer.Write(frame, requests.Requests);
            requests.Requests.Clear();
            frame = Reset(frame);

            if (rig.Finished && loggingOutSince < 0 && session.State == SessionState.InWorld)
            {
                rig.Say("logging out");
                loggingOutSince = clock.ElapsedMilliseconds;
                session.Logout();
            }
        }
        if (!session.Finished) session.Close("stopped");
        writer.Flush();
        if (cfg.Dump.Length > 0) File.WriteAllBytes(cfg.Dump, WorldDump.Dump(session.World, indented: true));
        rig.Say($"session ended: {session.State}{(session.FailReason != null ? " - " + session.FailReason : "")}; {session.Stats}; " +
                $"{n} frames recorded; {digests} digests, {digestMs / Math.Max(1, digests):F2} ms each; final digest {WorldDump.Digest(session.World)}");
        return session.State == SessionState.Failed ? 1 : 0;
    }

    private static RecordedFrame Reset(RecordedFrame f)
    {
        f.Received.Clear();
        f.Sent.Clear();
        f.Chat.Clear();
        f.Requests.Clear();
        f.Digest = null;
        f.Place = null;
        return f;
    }
}
