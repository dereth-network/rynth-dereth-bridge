// ============================================================================
//  rynth-sidecar - SpellCasting.cs
//  The Spell Bar face's side of the host (RynthCore.Faces.ISpellCasting): the player's eight spell bars
//  as the host tells them (player.get's spell_bars, asked every second while a face shows them, as the
//  engine reads the client's favourites), and a click's cast through the plugin host's cast slot, the
//  one RynthAi's casts take (the engine's cast queue). As the client's own spell bar casts: a spell cast
//  on oneself goes on the player, any other on the selected target.
//
//  Everything runs on the link's frame thread, as the plugins and the faces do.
// ============================================================================

using RemotePlugin.Sdk;
using RynthCore.Faces;
using RynthCore.Headless.Host;

namespace RynthSidecar;

public sealed class SpellCasting : ISpellCasting
{
    /// <summary>How often the spell bars are asked for while a face shows them, and for how long after it last did.</summary>
    public const long EveryMs = 1_000, WantedMs = 2_000;

    private readonly Action<string, PluginValue, Action<CallResult>> _call;
    private readonly HostContext _ctx;
    private readonly HostSlots? _slots;
    private readonly Func<long> _nowMs;
    private long _wantedAt = long.MinValue / 2, _askedAt = long.MinValue / 2;
    private bool _asking;

    public SpellCasting(Action<string, PluginValue, Action<CallResult>> call, HostContext ctx, HostSlots? slots, Func<long> nowMs)
    {
        _call = call;
        _ctx = ctx;
        _slots = slots;
        _nowMs = nowMs;
    }

    public uint[][]? SpellBars { get; private set; }

    public void WantSpellBars() => _wantedAt = _nowMs();

    /// <summary>Each frame of the link: while a face wants them, the spell bars are asked for again, one ask at a time.</summary>
    public void OnFrame()
    {
        long now = _nowMs();
        if (_asking || now - _wantedAt > WantedMs || now - _askedAt < EveryMs) return;
        _asking = true;
        _askedAt = now;
        _call("player.get", PluginValue.Map(("field", PluginValue.From("spell_bars"))), r =>
        {
            _asking = false;
            if (r.IsOk && ReadBars(r.Value) is { } bars) SpellBars = bars;
        });
    }

    /// <summary>player.get's spell_bars: a list of bars, each a list of spell ids; null for any other shape.</summary>
    public static uint[][]? ReadBars(PluginValue v)
    {
        if (v.Kind != ValueKind.List) return null;
        var bars = new List<uint[]>();
        foreach (PluginValue bar in v.AsList())
        {
            if (bar.Kind != ValueKind.List) return null;
            bars.Add(bar.AsList().Where(s => s.Kind == ValueKind.Integer && s.AsInt64() is > 0 and <= uint.MaxValue)
                .Select(s => (uint)s.AsInt64()).ToArray());
        }
        return bars.ToArray();
    }

    public bool Cast(uint target, uint spell)
    {
        if (spell == 0 || spell > int.MaxValue) return false;
        // Target 0 is the client's own spell bar's: oneself for a spell cast on oneself, else the selection.
        if (target == 0 && _ctx.Spells?.Get(spell) is not { SelfTargeted: true }) target = _ctx.SelectedId;
        return _slots?.QueueCast(target, (int)spell) ?? _ctx.ActCast(target, (int)spell);
    }

    public int CastBusy => _slots?.CastBusy ?? _ctx.CastBusyState;
}
