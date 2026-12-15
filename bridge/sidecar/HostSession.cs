// ============================================================================
//  rynth-sidecar - HostSession.cs
//  The host's session, for a sidecar that runs the client's character rather than rides
//  along with a script that does:
//
//    "enterWorld"  once attached, the sidecar takes the configured character in from the
//                  character list (session.info, then the session.select_character action),
//                  trying again every few seconds until the character is in the world;
//    "stopFile"    the run is asked to stop when this file appears: the end commands, then
//                  Finished (a stop with no console signal, from another process);
//    "quitHost"    when the run is Finished, the host is asked to quit (the session.quit action): the
//                  client logs the character off and ends, and the connection closes, so no
//                  character is left standing in the world after its bot stopped.
//
//  Tick() once a frame, after the rig's tick, on the frame thread.
// ============================================================================

using RemotePlugin.Sdk;
using RynthCore.Headless.Session;

namespace RynthSidecar;

public sealed class HostSession
{
    /// <summary>How long the host has to close the connection after session.quit before the sidecar closes it.</summary>
    public const long QuitWaitMs = 20_000;

    private readonly SidecarConfig _cfg;
    private readonly MirrorLink _link;
    private readonly FedSession _fed;
    private readonly HostRig _rig;
    private readonly Func<long> _now;
    private long _nextEnter, _nextStopCheck, _quitAt = -1;
    private bool _asking, _entered, _stopSeen;

    public HostSession(SidecarConfig cfg, MirrorLink link, FedSession fed, HostRig rig, Func<long> nowMs)
    {
        _cfg = cfg;
        _link = link;
        _fed = fed;
        _rig = rig;
        _now = nowMs;
    }

    /// <summary>session.quit was sent, and the host has had its time to close the connection.</summary>
    public bool QuitOverdue => _quitAt >= 0 && _now() - _quitAt > QuitWaitMs;

    public void Tick()
    {
        long now = _now();
        if (_cfg.StopFile.Length > 0 && !_stopSeen && now >= _nextStopCheck)
        {
            _nextStopCheck = now + 500;
            if (File.Exists(_cfg.StopFile))
            {
                _stopSeen = true;
                _rig.Say("stop asked for");
                _rig.Stop();
            }
        }
        if (_cfg.EnterWorld && !_entered && !_rig.Stopping)
        {
            if (_fed.State == SessionState.InWorld) _entered = true;
            else if (!_asking && now >= _nextEnter) Enter();
        }
        if (_rig.Finished && _cfg.QuitHost && _quitAt < 0)
        {
            _quitAt = now;
            _rig.Say("asking the host to log the character off and quit");
            _link.CallThen("act.request", Action("session.quit", PluginValue.EmptyMap), r =>
            {
                if (!r.IsOk) _rig.Say($"session.quit: {r.ErrorKind}: {r.ErrorText}");
            });
        }
    }

    /// <summary>The character list, then the configured character's entry.</summary>
    private void Enter()
    {
        _asking = true;
        _link.CallThen("session.info", PluginValue.EmptyMap, info =>
        {
            if (!info.IsOk || info.Value.GetString("phase") != "character_select")
            {
                Retry(2_000);
                return;
            }
            long? id = FindCharacter(info.Value["characters"], _cfg.Character ?? "");
            if (id == null)
            {
                _rig.Say($"no character {_cfg.Character} on this account");
                Retry(10_000);
                return;
            }
            _rig.Say($"entering the world as {_cfg.Character}");
            _link.CallThen("act.request", Action("session.select_character", PluginValue.Map(("character", id.Value))), sel =>
            {
                if (!sel.IsOk) _rig.Say($"session.select_character: {sel.ErrorKind}: {sel.ErrorText}");
                // The entry takes a few seconds; a refused one (the character's last session still
                // in the world) is tried again.
                Retry(sel.IsOk ? 30_000 : 5_000);
            });
        });
    }

    /// <summary>The session's operations are actions: act.request names one, and its promise ends with action.completed or action.failed.</summary>
    private static PluginValue Action(string name, PluginValue args) => PluginValue.Map(("action", name), ("args", args));

    private void Retry(long afterMs)
    {
        _asking = false;
        _nextEnter = _now() + afterMs;
    }

    /// <summary>
    /// The id of the character named <paramref name="name"/> in session.info's list of { id, name }:
    /// an administrator's characters are listed with a leading '+', which the name may leave out.
    /// </summary>
    public static long? FindCharacter(PluginValue characters, string name)
    {
        if (characters.Kind != ValueKind.List || name.Length == 0) return null;
        string want = name.TrimStart('+');
        foreach (PluginValue c in characters.AsList())
        {
            string listed = (c.GetString("name") ?? "").TrimStart('+');
            if (string.Equals(listed, want, StringComparison.OrdinalIgnoreCase) && c["id"].Kind == ValueKind.Integer)
                return c["id"].AsInt64();
        }
        return null;
    }
}
