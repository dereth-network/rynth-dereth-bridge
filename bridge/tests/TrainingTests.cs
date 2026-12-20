// Spending experience in the sidecar: RynthCore's host prices and checks a raise itself and sends the experience it
// costs; the sidecar reads that back as the ranks the caller asked for, and its trainer makes them the contract's
// one-rank raises in turn, each only with a player's gesture behind it.

using System.Buffers.Binary;
using RemotePlugin.Sdk;
using Xunit;

namespace RynthSidecar.Tests;

public class TrainingTests
{
    /// <summary>A made-up XP table: rank n of every kind is n * step XP in all (300 ranks), 10 levels.</summary>
    internal sealed record XpArrays(uint[] AttributeXp, uint[] VitalXp, uint[] TrainedXp, uint[] SpecializedXp, ulong[] LevelXp);

    internal static XpArrays Arrays(uint step = 1000)
    {
        uint[] Ranks() => Enumerable.Range(0, 301).Select(n => (uint)n * step).ToArray();
        return new XpArrays(Ranks(), Ranks(), Ranks(), Ranks(), Enumerable.Range(0, 11).Select(n => (ulong)n * 100_000).ToArray());
    }

    /// <summary>
    /// RynthCore's host prices raises and trains from <paramref name="xp"/> (and <paramref name="extra"/>, a skill of
    /// the dat's), as it would from client_portal.dat's XpTable and SkillTable.
    /// </summary>
    internal static void Price(RynthCore.Headless.Host.HostContext ctx, XpArrays xp, RynthCore.Headless.Dat.SkillBaseInfo? extra = null)
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
                                                   | System.Reflection.BindingFlags.Public;
        Type tableType = typeof(RynthCore.Headless.Dat.SkillTable);
        object table = Activator.CreateInstance(tableType, nonPublic: true)!;
        Type xpType = Type.GetType("RynthCore.Engine.Compatibility.XpTableData, RynthCore.HostUi", throwOnError: true)!;
        object data = Activator.CreateInstance(xpType, nonPublic: true)!;
        xpType.GetField("AttributeXp")!.SetValue(data, xp.AttributeXp);
        xpType.GetField("VitalXp")!.SetValue(data, xp.VitalXp);
        xpType.GetField("TrainedXp")!.SetValue(data, xp.TrainedXp);
        xpType.GetField("SpecializedXp")!.SetValue(data, xp.SpecializedXp);
        xpType.GetField("LevelXp")!.SetValue(data, xp.LevelXp);
        tableType.GetProperty("Xp", Any)!.GetSetMethod(true)!.Invoke(table, new[] { data });
        if (extra != null)
            ((Dictionary<uint, RynthCore.Headless.Dat.SkillBaseInfo>)tableType.GetField("_skills", Any)!.GetValue(table)!)[extra.Id] = extra;
        typeof(RynthCore.Headless.Host.HostContext).GetProperty("SkillFormulas", Any)!.GetSetMethod(true)!.Invoke(ctx, new[] { table });
    }

    [Fact]
    public void A_raise_the_host_sends_is_read_back_with_the_ranks_the_caller_asked_for()
    {
        var payload = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, 34);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), 123_456);
        Requests.PendingRanks = 3;
        WorldRequest r = Requests.Read(Requests.RaiseSkill, payload, out _)!;
        Assert.Equal(("Raise", 3u, 34u, 123_456u, 3u), (r.Op, r.U32("kind"), r.U32("stype"), r.U32("xp"), r.U32("ranks")));
        // The ranks are the raise's own: the next one, asked without them, is one rank.
        r = Requests.Read(Requests.RaiseAttribute, payload, out _)!;
        Assert.Equal((1u, 1u), (r.U32("kind"), r.U32("ranks")));
        BinaryPrimitives.WriteUInt32LittleEndian(payload, 3);
        r = Requests.Read(Requests.RaiseVital, payload, out _)!;
        Assert.Equal((2u, 3u), (r.U32("kind"), r.U32("stype")));
        r = Requests.Read(Requests.TrainSkill, payload, out _)!;
        Assert.Equal(("TrainSkill", 3u), (r.Op, r.U32("skill")));
    }

    [Fact]
    public void The_sidecars_trainer_raises_one_rank_at_a_time_and_only_with_a_players_gesture()
    {
        var acts = new List<(string Action, long Id, Action<bool, string> Done)>();
        bool activated = false;
        var trainer = new Trainer((a, args, done) => acts.Add((a, args["id"].AsInt64(), done)), () => activated);
        Assert.False(trainer.Raise(2, 3, 2));
        activated = true;
        Assert.True(trainer.Raise(2, 3, 2));
        Assert.True(trainer.InFlight);
        Assert.False(trainer.Raise(1, 1, 1));
        Assert.Equal(("character.raise_vital", 3L), (Assert.Single(acts).Action, acts[0].Id));
        acts[0].Done(true, "");
        Assert.Equal(2, acts.Count);
        acts[1].Done(true, "");
        Assert.False(trainer.InFlight);
        Assert.True(trainer.Raise(3, 34, 3));
        acts[2].Done(false, "denied_by_world");
        Assert.Equal(3, acts.Count);
        Assert.False(trainer.InFlight);
        // Training a skill: character.train_skill, under the same rule.
        Assert.True(trainer.CanTrain);
        Assert.True(trainer.Train(34));
        Assert.Equal(("character.train_skill", 34L), (acts[3].Action, acts[3].Id));
        Assert.False(trainer.Train(35));
        acts[3].Done(true, "");
        activated = false;
        Assert.False(trainer.Train(35));
    }
}
