// ============================================================================
//  rynth-sidecar - Trainer.cs
//  The plugins' Raise and the Skills face's (as RynthCore's host sends them, HostSlots), through the plugin
//  contract: the contract raises one rank at a time (character.raise_attribute, raise_vital and
//  raise_skill, each priced at that rank's cost), so a raise of n ranks is n of them,
//  each sent once the one before it completed. Like the host's own, they run only with a
//  player's gesture behind them: one is refused at once without a live one. Training a skill
//  with credits is character.train_skill, under the same rule.
//  Everything runs on the link's frame thread.
// ============================================================================

using RemotePlugin.Sdk;
using RynthCore.Headless.Session;

namespace RynthSidecar;

public sealed class Trainer
{
    private readonly Action<string, PluginValue, Action<bool, string>> _act;
    private readonly Func<bool> _activated;
    private string _action = "";
    private uint _id;
    private uint _left;

    /// <summary>Called with one line for each raise that stopped short.</summary>
    public Action<string>? Log { get; set; }

    /// <param name="act">An action through act.request, told whether it completed and why not.</param>
    /// <param name="activated">Whether a player's gesture is live.</param>
    public Trainer(Action<string, PluginValue, Action<bool, string>> act, Func<bool> activated)
    {
        _act = act;
        _activated = activated;
    }

    public bool InFlight => _left > 0;

    /// <summary>A raise or train would be taken now: none under way, and a player's gesture live.</summary>
    public bool Ready => !InFlight && _activated();

    /// <summary>
    /// A request RynthCore's host made that is the trainer's: a raise (its ranks) or a train. Null for any other
    /// request; else whether it was taken.
    /// </summary>
    public bool? Take(WorldRequest r) => r.Op switch
    {
        "Raise" => Raise(r.U32("kind"), r.U32("stype"), r.U32("ranks")),
        "TrainSkill" => Train(r.U32("skill")),
        _ => null,
    };

    public bool CanTrain => true;

    /// <summary>An untrained skill trained (character.train_skill), at the price the host reads; false when one is
    /// in flight or no player's gesture is live.</summary>
    public bool Train(uint skill)
    {
        if (skill == 0 || InFlight || !_activated()) return false;
        (_action, _id, _left) = ("character.train_skill", skill, 1u);
        Next();
        return true;
    }

    public bool Raise(uint kind, uint stype, uint ranks)
    {
        string? action = kind switch
        {
            1 => "character.raise_attribute",
            2 => "character.raise_vital",
            3 => "character.raise_skill",
            _ => null,
        };
        if (action == null || ranks == 0 || InFlight || !_activated()) return false;
        (_action, _id, _left) = (action, stype, ranks);
        Next();
        return true;
    }

    private void Next()
    {
        _act(_action, PluginValue.Map(("id", PluginValue.From((long)_id))), (ok, why) =>
        {
            if (!ok)
            {
                Log?.Invoke($"[trainer] {_action} {_id}: stopped with {_left} rank(s) left: {why}");
                _left = 0;
                return;
            }
            if (--_left > 0) Next();
        });
    }
}
