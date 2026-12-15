// ============================================================================
//  rynth-sidecar - HostRig.cs
//  RynthCore's headless plugin host over a world source, as rynth-headless's Bot sets it
//  up: the HostContext, the plugins (each in its own load context), the HostBridge that
//  turns the world model into plugin events, the status files and their inbox, and the
//  run's commands (once in the world: 4 s, then 2 s apart; when the stay is up, the end
//  commands 3 s apart, then Finished). Raises and trains are priced from the run's own dats.
//  Tick() after the source has taken the frame's messages.
// ============================================================================

using System.Text;
using RynthCore.Headless.Dat;
using RynthCore.Headless.Host;
using RynthCore.Headless.Host.Status;
using RynthCore.Headless.Movement;
using RynthCore.Headless.Session;

namespace RynthSidecar;

public sealed class HostRig : IDisposable
{
    private readonly SidecarConfig _cfg;
    private readonly IWorldSource _source;
    private readonly StreamWriter? _log;
    private readonly Func<long> _now;
    private readonly StatusExporter? _status;
    private long _inWorldAt = -1, _nextCommand, _nextEnd;
    private int _commandIndex, _endIndex;
    private bool _stopping;

    public HostContext Context { get; }
    public PluginHost? Plugins { get; }
    public HostBridge? Bridge { get; }
    public bool Finished { get; private set; }

    /// <param name="windows">The plugins' windows (<see cref="PluginWindows"/>), whose context and API table entries they get, or none.</param>
    /// <param name="datFolder">The run's dats, which the XP and skill tables come from; null: the host's own default.</param>
    /// <param name="fill">More of the API table's entries this host answers, set before the plugins load (the shortcut bar and keys).</param>
    public HostRig(SidecarConfig cfg, IWorldSource source, GeometryWalk? geo, SpellTable? spells, Func<long> nowMs,
        PluginWindows? windows = null, string? datFolder = null, Action<PluginHost>? fill = null)
    {
        _cfg = cfg;
        _source = source;
        _now = nowMs;
        if (cfg.LogFile.Length > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cfg.LogFile))!);
            _log = new StreamWriter(cfg.LogFile, append: true, Encoding.UTF8) { AutoFlush = true };
        }
        if (cfg.SuiteDir.Length > 0)
        {
            Directory.CreateDirectory(cfg.SuiteDir);
            Environment.SetEnvironmentVariable("RYNTHSUITE_DIR", cfg.SuiteDir);
        }
        source.StateChanged += s => Note($"state: {s}");
        source.World.InventoryFailed += (item, error) => Note($"[server] inventory move of 0x{item:X8} failed (error 0x{error:X})");
        source.World.Error += (code, text) => Note($"[server] error 0x{code:X}{(text.Length > 0 ? ": " + text : "")}");

        Context = new HostContext(source, cfg.Account, geo, spells) { LogSink = Note, TraceActions = true };
        ClockPage.Hold();
        if (datFolder != null) PriceFrom(Context, datFolder, Note);
        if (cfg.Plugins.Count > 0)
        {
            Plugins = new PluginHost(Context);
            Say($"process: {(Environment.Is64BitProcess ? "64" : "32")}-bit; {ClockPage.Describe()}");
            windows?.Fill(Plugins);
            fill?.Invoke(Plugins);
            string? shared = cfg.PluginShared.Length > 0 ? Path.GetFullPath(cfg.PluginShared) : null;
            if (shared != null) Say($"plugins' shared folder: {shared}");
            foreach (string p in cfg.Plugins)
                Say($"plugin {Path.GetFileName(p)}: {(Plugins.Load(p, shared) ? "loaded" : "FAILED")}");
            Bridge = new HostBridge(Context, Plugins);
        }
        if (cfg.StatusDir.Length > 0)
        {
            _status = new StatusExporter(cfg.StatusDir, StatusExporter.MakeClientId(0), cfg.Account) { LastCharacter = cfg.Character ?? "" };
            _status.Context = Context;
        }
    }

    /// <summary>
    /// The XP table raises are priced from and the skill table trains are (and the character sheet's skill formulas),
    /// from <paramref name="folder"/>'s client_portal.dat, the faces' own: never another install's. Unreadable, the
    /// host has neither (raises answer NotReady, trains NotRaisable), and says so once.
    /// </summary>
    public static void PriceFrom(HostContext ctx, string folder, Action<string> note)
    {
        XpTable? xp = null;
        SkillTable? skills = null;
        string why = "";
        try
        {
            xp = XpTable.Load(folder, out why);
            if (xp != null) skills = SkillTable.Load(folder, out why);
        }
        catch (Exception e)
        {
            why = e.Message;
        }
        ctx.Xp = xp;
        ctx.Skills = skills;
        if (xp == null || skills == null) note($"[host] no XP or skill table from {folder}: {why}");
    }

    public void Say(string s)
    {
        Note(s);
        Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {s}");
    }

    public void Note(string s) => _log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {s}");

    /// <summary>
    /// The player's account, once the source knows it (the character list, or the host's session.info): what the
    /// plugins' GetAccountName answers from then on, as the engine reads the client's. The config's stands in until
    /// then. RynthInventory files each character under it.
    /// </summary>
    public void AccountIs(string account)
    {
        if (account.Length == 0 || account == Context.AccountName) return;
        Note($"[host] the account is \"{account}\"");
        Context.AccountName = account;
    }

    /// <summary>Ask the run to finish: its end commands, then Finished.</summary>
    public void Stop() => _stopping = true;

    /// <summary>The run is finishing: asked to stop, or its stay is up.</summary>
    public bool Stopping => _stopping;

    public void Tick()
    {
        SetGameClock();
        Bridge?.Tick();
        _status?.Tick();
        if (Finished) return;
        long now = _now();
        if (_source.State != SessionState.InWorld)
        {
            if (_stopping && _inWorldAt < 0) Finished = true;
            return;
        }
        if (_inWorldAt < 0)
        {
            _inWorldAt = now;
            _nextCommand = now + 4000;
            Say($"in the world as {_source.World.PlayerObject?.Name ?? "?"}");
        }
        if (_commandIndex < _cfg.Commands.Count && now >= _nextCommand && !_stopping)
        {
            string cmd = _cfg.Commands[_commandIndex++];
            Say($"command {cmd}: {(Invoke(cmd) ? "handled" : "refused")}");
            _nextCommand = now + 2000;
        }
        bool timeUp = _cfg.StaySeconds > 0 && now - _inWorldAt > _cfg.StaySeconds * 1000L;
        if (!timeUp && !_stopping) return;
        _stopping = true;
        if (_endIndex < _cfg.EndCommands.Count)
        {
            if (now >= _nextEnd)
            {
                string cmd = _cfg.EndCommands[_endIndex++];
                Say($"end command {cmd}: {(Invoke(cmd) ? "handled" : "refused")}");
                _nextEnd = now + 3000;
            }
            return;
        }
        if (now >= _nextEnd) Finished = true;
    }

    private bool? _clockSet;

    /// <summary>
    /// The game's clock where Rynth's plugins read it (ClockPage), before they tick: the server's time as the client
    /// keeps it, which the server sets and the client runs on between its syncs. Until the server has said it, the
    /// clock is left at 0, which the plugins read as not yet known. Said once, and again if it stops being written.
    /// </summary>
    private void SetGameClock()
    {
        double game = Context.ServerTimeNow;
        if (game <= 0) return;
        bool set = ClockPage.SetGameTime(game);
        if (_clockSet == set) return;
        _clockSet = set;
        Note(set
            ? $"[clock] the game clock is the server's time, {game:F1} s"
            : $"[clock] the game clock can't be written: {ClockPage.Describe()}");
    }

    /// <summary>A line as the player would type it in the chat bar: the plugins first, then the source.</summary>
    public bool Invoke(string cmd)
    {
        if (cmd == "!assess-self")
        {
            uint me = _source.World.Player.Id;
            if (me == 0) return false;
            _source.Identify(me);
            return true;
        }
        return Context.ActInvokeChatParser(cmd);
    }

    public void Dispose()
    {
        if (_status != null)
        {
            _status.Context = null;
            _status.Retire();
        }
        Plugins?.Dispose();
        _log?.Dispose();
    }
}
