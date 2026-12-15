// Rynth's movement frames (KEY, AUTORUN, STOP, FACE, JUMP) as the contract's movements. Rynth holds
// AC's motion keys the way a player does; the contract holds a control with a motion of its own
// (nav.motion with no time) until nav.release lets that control go, so a key is held once however
// often Rynth presses it, and let go only while it is held. The run lock outlives Rynth's turns: the
// host keeps a plugin's own run lock through its nav.face but lets go of it when a held key's or a
// jump's movement ends, so then the lock is asked for again while Rynth still wants to run.

using System;
using System.Collections.Generic;
using RemotePlugin.Sdk;

namespace RynthLinkBridge;

public sealed class Movement
{
    // AC's motion commands, as RynthLink's KEY carries them.
    public const uint WalkForward = 0x45000005, RunForward = 0x44000007, WalkBackward = 0x45000006,
        TurnRight = 0x6500000D, TurnLeft = 0x6500000E, SideStepRight = 0x6500000F, SideStepLeft = 0x65000010,
        Ready = 0x41000003;

    /// <summary>The speed below which a jump's ground speed is a walk (RynthLink: forward at most 3.12).</summary>
    public const float WalkSpeed = 3.2f;

    private bool _autoRun;
    private string? _heldKey;
    private long _heldAction = -1;   // the nav.motion holding _heldKey, once the host gave its id

    /// <summary>Key presses and releases that needed no call: a key already held, or one let go that wasn't.</summary>
    public int NoOps { get; private set; }

    /// <summary>Times the run lock was asked for again after one of Rynth's movements ended.</summary>
    public int RunLockRestored { get; private set; }

    /// <summary>The contract's control for AC's motion, or null for one it has none of (Ready).</summary>
    public static string? Kind(uint motion) => motion switch
    {
        WalkForward or RunForward => "forward",
        WalkBackward => "backward",
        TurnRight => "turn_right",
        TurnLeft => "turn_left",
        SideStepRight => "strafe_right",
        SideStepLeft => "strafe_left",
        _ => null,
    };

    /// <summary>KEY: hold or let go of a motion.</summary>
    public IReadOnlyList<ContractCall> Key(uint motion, bool down, bool run)
    {
        string? kind = Kind(motion);
        if (kind == null)
        {
            // Ready: stop, as letting go of every key does.
            if (!down) { NoOps++; return Array.Empty<ContractCall>(); }
            _autoRun = false;
            _heldKey = null;
            _heldAction = -1;
            return new[] { GameActions.Act("nav.stop"), GameActions.Act("nav.autorun", ("on", false)) };
        }
        if (down)
        {
            if (_heldKey == kind) { NoOps++; return Array.Empty<ContractCall>(); }
            _heldKey = kind;
            _heldAction = -1;
            return new[] { GameActions.Act("nav.motion", ("kind", kind), ("walk", !run)) };
        }
        if (_heldKey != kind) { NoOps++; return Array.Empty<ContractCall>(); }
        _heldKey = null;
        _heldAction = -1;
        return new[] { GameActions.Act("nav.release", ("kind", kind)) };
    }

    public IReadOnlyList<ContractCall> AutoRun(bool on)
    {
        _autoRun = on;
        return new[] { GameActions.Act("nav.autorun", ("on", on)) };
    }

    public IReadOnlyList<ContractCall> Stop()
    {
        _autoRun = false;
        _heldKey = null;
        _heldAction = -1;
        return new[] { GameActions.Act("nav.stop"), GameActions.Act("nav.autorun", ("on", false)) };
    }

    /// <summary>FACE: Rynth sets the heading at once and reads it straight back, as the engine does.</summary>
    public static IReadOnlyList<ContractCall> Face(float heading)
        => float.IsFinite(heading)
            ? new[] { GameActions.Act("nav.face", ("heading", Math.Round((double)heading, 3)), ("at_once", true)) }
            : Array.Empty<ContractCall>();

    /// <summary>
    /// JUMP: <paramref name="extent"/> 0 to 1 is the charge (a second's is a full one); vx and vy are the
    /// character's own frame (x right, y ahead), and say which controls a player would hold.
    /// </summary>
    public static IReadOnlyList<ContractCall> Jump(float extent, float vx, float vy)
    {
        int ms = (int)Math.Round(Math.Clamp(float.IsFinite(extent) ? extent : 0f, 0f, 1f) * 1000);
        var args = new List<(string, PluginValue)> { ("ms", ms) };
        var direction = new List<PluginValue>();
        if (float.IsFinite(vy) && Math.Abs(vy) > 0.05f) direction.Add(vy > 0 ? "forward" : "backward");
        if (float.IsFinite(vx) && Math.Abs(vx) > 0.05f) direction.Add(vx > 0 ? "strafe_right" : "strafe_left");
        if (direction.Count == 1) args.Add(("direction", direction[0]));
        else if (direction.Count == 2) args.Add(("direction", PluginValue.List(direction)));
        float ground = MathF.Sqrt((float.IsFinite(vx) ? vx * vx : 0) + (float.IsFinite(vy) ? vy * vy : 0));
        if (direction.Count > 0) args.Add(("walk", ground < WalkSpeed));
        return new[] { GameActions.Act("nav.jump", args.ToArray()) };
    }

    /// <summary>The host's id for the nav.motion that holds the key now (its call's answer).</summary>
    public void Holding(string kind, long id)
    {
        if (kind == _heldKey && _heldAction < 0) _heldAction = id;
    }

    /// <summary>
    /// One of Rynth's movements ended (its action completed or failed): the key the motion held is no
    /// longer held, and a run lock Rynth still wants is asked for again.
    /// </summary>
    public IReadOnlyList<ContractCall> Ended(string action, long id)
    {
        if (id >= 0 && id == _heldAction)
        {
            _heldAction = -1;
            _heldKey = null;
        }
        if (!_autoRun || action is not ("nav.motion" or "nav.jump")) return Array.Empty<ContractCall>();
        RunLockRestored++;
        return new[] { GameActions.Act("nav.autorun", ("on", true)) };
    }

    /// <summary>Rynth's link went away: nothing is held any more.</summary>
    public void Forget()
    {
        _autoRun = false;
        _heldKey = null;
        _heldAction = -1;
    }
}
