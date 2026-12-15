// Spending experience as the engine's v79 slots do it, in the sidecar: the numbers and prices from the player's own
// description and the portal XpTable (a made-up one here, so no dats are needed), a raise only for the XP the caller
// confirmed, through the world source's trainer, and the sidecar's trainer as the contract's one-rank raises in turn,
// each only with a player's gesture behind it.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using RemotePlugin.Sdk;
using RynthCore.Headless.Dat;
using RynthCore.Headless.Host;
using RynthCore.Headless.Session;
using RynthCore.PluginSdk;
using Xunit;

namespace RynthSidecar.Tests;

public unsafe class TrainingTests
{
    /// <summary>An XpTable whose rank n of every kind is n * step XP in all (300 ranks), 10 levels.</summary>
    internal static XpTable Table(uint step = 1000)
    {
        const int ranks = 300;
        var b = new List<byte>();
        void U32(uint v) { var x = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(x, v); b.AddRange(x); }
        U32(XpTable.FileId);
        for (int k = 0; k < 4; k++) U32(ranks);
        U32(10);
        for (int k = 0; k < 4; k++)
            for (uint n = 0; n <= ranks; n++) U32(n * step);
        for (int n = 0; n <= 10; n++) { var x = new byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(x, (ulong)n * 100_000); b.AddRange(x); }
        return XpTable.Parse(b.ToArray())!;
    }

    /// <summary>A trainer as a test plays it: what was asked, and whether one is in flight.</summary>
    private sealed class FakeTrainer : ITrainer
    {
        public readonly List<(uint Kind, uint Stype, uint Ranks)> Raised = new();
        public bool InFlight { get; set; }
        public bool Refuse;
        public bool CanTrain => false;
        public bool Train(uint skill) => false;
        public bool Raise(uint kind, uint stype, uint ranks)
        {
            if (Refuse) return false;
            Raised.Add((kind, stype, ranks));
            return true;
        }
    }

    private static (Fixture Fx, HostContext Ctx) Host()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null) { Xp = Table(), Skills = null };
        return (fx, ctx);
    }

    [Fact]
    public void The_training_numbers_price_each_rank_from_the_xp_table_and_say_what_the_unassigned_xp_buys()
    {
        var (fx, ctx) = Host();
        var me = fx.World.Player;
        var entries = new TrainingEntryNative[16];
        int n = ctx.TrainingInfo(out TrainingInfoNative info, entries);
        Assert.Equal(9, n);   // six attributes and three vitals; no skill table here
        Assert.True(info.InWorld);
        Assert.Equal(0u, info.Flags & TrainingInfoFlags.RaiseBound);   // no trainer yet
        Assert.NotEqual(0u, info.Flags & TrainingInfoFlags.HaveNumbers);
        Assert.True(info.UnassignedXp >= 0);
        var focus = entries[4];
        var known = me.AttributeTable[5];
        Assert.Equal((TrainingKind.Attribute, 5u, known.Ranks, known.Xp), (focus.Kind, focus.Stype, focus.Ranks, focus.XpSpent));
        Assert.Equal((known.Ranks + 1L) * 1000 - known.Xp, focus.CostOne);
        Assert.Equal((known.Ranks + 10L) * 1000 - known.Xp, focus.CostTen);
        Assert.Equal(300 - (int)known.Ranks, focus.RanksLeft);
        long affordable = focus.Affordable;
        Assert.True((known.Ranks + affordable) * 1000 - known.Xp <= info.UnassignedXp);
        Assert.Equal(new uint[] { 1, 3, 5 }, entries.Skip(6).Take(3).Select(e => e.Stype));
        fx.Fed.Trainer = new FakeTrainer();
        ctx.TrainingInfo(out info, Span<TrainingEntryNative>.Empty);
        Assert.NotEqual(0u, info.Flags & TrainingInfoFlags.RaiseBound);
        Assert.Equal(0u, info.Flags & TrainingInfoFlags.TrainBound);
    }

    [Fact]
    public void A_raise_goes_to_the_trainer_only_for_the_xp_the_caller_confirmed_and_one_at_a_time()
    {
        var (fx, ctx) = Host();
        var entries = new TrainingEntryNative[16];
        ctx.TrainingInfo(out _, entries);
        long cost = entries[0].CostOne;
        Assert.Equal(RaiseResult.Unavailable, ctx.Raise(1, 1, 1, cost, out _));
        var trainer = new FakeTrainer();
        fx.Fed.Trainer = trainer;
        Assert.Equal(RaiseResult.BadArguments, ctx.Raise(2, 2, 1, 0, out _));   // vitals are 1, 3, 5
        Assert.Equal(RaiseResult.BadArguments, ctx.Raise(1, 1, 101, 0, out _));
        Assert.Equal(RaiseResult.CostChanged, ctx.Raise(1, 1, 1, cost + 1, out _));
        // One rank more than the unassigned XP buys, on a dearer table.
        ctx.Xp = Table(10_000_000);
        ctx.TrainingInfo(out _, entries);
        Assert.InRange(entries[0].Affordable, 0, 98);
        Assert.Equal(RaiseResult.NotEnough, ctx.Raise(1, 1, (uint)entries[0].Affordable + 1, 0, out _));
        ctx.Xp = Table();
        uint untrained = Enumerable.Range(1, 60).Select(i => (uint)i)
            .First(i => !fx.World.Player.SkillTable.TryGetValue(i, out var sk) || sk.Training < 2);
        Assert.Equal(RaiseResult.NotRaisable, ctx.Raise(3, untrained, 1, 0, out _));   // a skill the character hasn't trained
        trainer.Refuse = true;
        Assert.Equal(RaiseResult.SendFailed, ctx.Raise(1, 1, 1, cost, out _));
        trainer.Refuse = false;
        Assert.Equal(RaiseResult.Sent, ctx.Raise(1, 1, 1, cost, out long sent));
        Assert.Equal(cost, sent);
        Assert.Equal((1u, 1u, 1u), Assert.Single(trainer.Raised));
        // Until the numbers move (or 5 s), and while the trainer has one in flight: busy.
        Assert.Equal(RaiseResult.Busy, ctx.Raise(1, 2, 1, 0, out _));
        fx.Now += 5000;
        trainer.InFlight = true;
        Assert.Equal(RaiseResult.Busy, ctx.Raise(1, 2, 1, 0, out _));
        trainer.InFlight = false;
        Assert.Equal(RaiseResult.Sent, ctx.Raise(1, 2, 1, 0, out _));
        Assert.Equal(RaiseResult.Unavailable, ctx.TrainSkill(untrained, 0));   // no contract operation to train with yet
    }

    /// <summary>
    /// The sidecar's host prices raises and trains from the run's own dats, the folder the faces read, and from no
    /// other: a folder without them leaves it none (where the usual places might have had some), and with DATS set,
    /// the tables are that folder's.
    /// </summary>
    [Fact]
    public void The_hosts_xp_and_skill_tables_come_from_the_runs_own_dat_folder()
    {
        var fx = new Fixture().FeedAll();
        fx.Fed.Trainer = new FakeTrainer();
        string empty = Directory.CreateTempSubdirectory("no-dats-").FullName;
        var notes = new List<string>();
        using (var rig = new HostRig(new SidecarConfig { Account = "rynthbot" }, fx.Fed, null, null, () => fx.Now, datFolder: empty))
        {
            Assert.Null(rig.Context.Xp);
            Assert.Null(rig.Context.Skills);
            Assert.Equal(RaiseResult.NotReady, rig.Context.Raise(1, 1, 1, 0, out _));
            HostRig.PriceFrom(rig.Context, empty, notes.Add);
            Assert.Contains(notes, n => n.StartsWith($"[host] no XP or skill table from {empty}"));
        }
        string? dats = Environment.GetEnvironmentVariable("DATS");
        if (dats == null || !File.Exists(Path.Combine(dats, "client_portal.dat"))) return;
        var withDats = new Fixture().FeedAll();
        using var priced = new HostRig(new SidecarConfig { Account = "rynthbot" }, withDats.Fed, null, null, () => withDats.Now, datFolder: dats);
        Assert.Equal(XpTable.Load(dats, out _)!.TrainedXp, priced.Context.Xp!.TrainedXp);
        Assert.Equal(SkillTable.Load(dats, out _)!.Skills.Keys.Order(), priced.Context.Skills!.Skills.Keys.Order());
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
