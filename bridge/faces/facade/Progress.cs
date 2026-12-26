// The player's progress as the Skills and Progression faces read it (the engine reads it from the client's
// qualities): skills, attributes, vitals, experience, credits, luminance, vitae and the buffs on them, from
// the host's character sheet. The faces' raise and train buttons spend experience and skill credits through
// the host (FacesHost.Training), under the rules the plugins' own raises keep.

using System;
using System.Collections.Generic;
using RynthCore.Faces;

namespace RynthCore.Faces
{
    /// <summary>The player's progress as the host knows it, for the faces.</summary>
    public sealed class ProgressFacts
    {
        public uint PlayerId;
        public int Level, SkillCredits;
        public long TotalXp, UnassignedXp, Luminance, MaxLuminance;
        public float Vitae = 1f;
        /// <summary>By skill id: training (1 untrained, 2 trained, 3 specialized), ranks, init, xp spent, base, buffed.</summary>
        public readonly Dictionary<uint, (uint Class, uint Ranks, uint Init, uint Xp, int Base, int Buffed)> Skills = new();
        /// <summary>Attributes 1..6 and vitals 1..3 (health, stamina, mana): ranks, init, xp spent, base, buffed.</summary>
        public readonly Dictionary<uint, (uint Ranks, uint Init, uint Xp, uint Base, uint Buffed)> Attributes = new(), Vitals = new();
        /// <summary>Enchantments that change a skill, attribute or vital: spell, expiry (server seconds), stat mod
        /// type, key and value, category.</summary>
        public readonly List<(uint Spell, double Expiry, uint Type, uint Key, float Value, uint Category)> Buffs = new();
    }

    /// <summary>Spending the player's experience and skill credits, as the host carries it.</summary>
    public interface IPlayerTraining
    {
        /// <summary>The host can raise attributes, vitals and trained skills.</summary>
        bool CanRaise { get; }
        /// <summary>The host can train a skill with skill credits.</summary>
        bool CanTrain { get; }
        /// <summary>
        /// Raises an attribute (kind 1, 1..6), a vital's maximum (2: 1 health, 3 stamina, 5 mana) or a trained skill
        /// (3, its id) by <paramref name="ranks"/>, for exactly <paramref name="xp"/>; false, with why, when it wasn't sent.
        /// </summary>
        bool Raise(uint kind, uint stype, uint ranks, long xp, out string why);
        /// <summary>Trains an untrained skill for exactly <paramref name="credits"/>; false, with why, when it wasn't sent.</summary>
        bool Train(uint skill, int credits, out string why);
    }

    public static partial class FacesHost
    {
        /// <summary>The host's side of spending experience, for the Skills face's buttons; null: none.</summary>
        public static IPlayerTraining? Training { get; set; }

        private static RynthCore.Engine.Compatibility.PlayerProgress? _progress;
        private static string _progressKey = "";
        private static int _progressVersion;

        /// <summary>The faces' copy of the player's progress, made again when the host's facts changed.</summary>
        internal static RynthCore.Engine.Compatibility.PlayerProgress? Progress()
        {
            ProgressFacts? f = Objects?.Progress();
            if (f == null) return _progress = null;
            string key = Key(f);
            if (_progress != null && key == _progressKey) return _progress;
            var p = new RynthCore.Engine.Compatibility.PlayerProgress { Version = ++_progressVersion, PlayerId = f.PlayerId };
            p.SkillTableRead = f.Skills.Count > 0;
            foreach (var (id, s) in f.Skills)
            {
                if (id > RynthCore.Engine.Compatibility.PlayerProgress.MaxSkill) continue;
                p.SkillInTable[id] = true;
                p.SkillClass[id] = s.Class;
                p.SkillRanks[id] = s.Ranks;
                p.SkillInit[id] = s.Init;
                p.SkillXpSpent[id] = s.Xp;
                p.SkillLevelKnown[id] = true;
                p.SkillBase[id] = s.Base;
                p.SkillBuffed[id] = s.Buffed;
            }
            p.AttributeCacheRead = f.Attributes.Count > 0;
            foreach (var (id, a) in f.Attributes)
                if (id is >= 1 and <= 6)
                    (p.AttrRanks[id], p.AttrInit[id], p.AttrXpSpent[id], p.AttrBase[id], p.AttrBuffed[id]) = a;
            foreach (var (id, v) in f.Vitals)
                if (id is >= 1 and <= 3)
                    (p.VitalRanks[id], p.VitalInit[id], p.VitalXpSpent[id], p.VitalBase[id], p.VitalBuffed[id]) = v;
            p.Level = f.Level;
            p.SkillCredits = f.SkillCredits;
            p.TotalXp = f.TotalXp;
            p.UnassignedXp = f.UnassignedXp;
            p.Luminance = f.Luminance;
            p.MaxLuminance = f.MaxLuminance;
            p.Vitae = f.Vitae;
            int n = Math.Min(f.Buffs.Count, RynthCore.Engine.Compatibility.PlayerProgress.MaxBuffs);
            for (int i = 0; i < n; i++)
                (p.BuffSpell[i], p.BuffExpiry[i], p.BuffType[i], p.BuffKey[i], p.BuffVal[i], p.BuffCategory[i]) = f.Buffs[i];
            p.BuffCount = n;
            _progressKey = key;
            return _progress = p;
        }

        private static string Key(ProgressFacts f)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(f.PlayerId).Append('|').Append(f.Level).Append('|').Append(f.SkillCredits).Append('|').Append(f.TotalXp)
              .Append('|').Append(f.UnassignedXp).Append('|').Append(f.Luminance).Append('|').Append(f.MaxLuminance).Append('|').Append(f.Vitae);
            foreach (var (id, s) in f.Skills) sb.Append('|').Append(id).Append(':').Append(s);
            foreach (var (id, a) in f.Attributes) sb.Append("|a").Append(id).Append(':').Append(a);
            foreach (var (id, v) in f.Vitals) sb.Append("|v").Append(id).Append(':').Append(v);
            foreach (var b in f.Buffs) sb.Append("|b").Append(b);
            return sb.ToString();
        }
    }
}

namespace RynthCore.Engine.Compatibility
{
    internal static partial class PlayerProgressHooks
    {
        internal const uint ModAttribute = 0x1, ModSecondAttribute = 0x2, ModSkill = 0x10;
        internal const uint ModMultiplicative = 0x4000;

        /// <summary>The player's progress, from the host's character sheet (made again only when it changed).</summary>
        public static PlayerProgress? Current => FacesHost.Progress();

        /// <summary>The engine reads the client on a timer while a face wants it; here the host's sheet is read
        /// when the face asks.</summary>
        public static void Want() { }
        public static void RefreshSoon() { }
    }

    /// <summary>
    /// The Skills face's raise and train, through the host (the engine sends the client's own training game actions).
    /// The face asks for an amount of XP it priced from its own numbers; the host is asked for the ranks that XP buys,
    /// at exactly that price, and refuses as it refuses the plugins' raises: one at a time, only with the player's
    /// gesture behind it (the click on the face is one), never at a price that changed. The host raises at most
    /// <see cref="MaxRanks"/> at once, so a bigger raise (Max, from low ranks) raises that many, priced from the same
    /// numbers, and the next click raises more. True: sent. With
    /// <c>defer</c> the engine queues the send for the client's own thread, out of the ImGui frame; here the host's
    /// requests are made from the frame's own thread, as the Inventory's item actions are, so it changes nothing.
    /// </summary>
    internal static unsafe partial class PlayerTraining
    {
        /// <summary>The most ranks the host raises at once (the plugins' Raise takes no more).</summary>
        public const int MaxRanks = 100;

        public static bool Available => FacesHost.Training?.CanRaise ?? false;
        public static bool TrainAvailable => FacesHost.Training?.CanTrain ?? false;

        public static bool Raise(TrainKind kind, uint stype, uint xp, bool defer = false)
        {
            if (kind == TrainKind.TrainWithCredits) return TrainSkill(stype, xp, defer);
            IPlayerTraining? host = FacesHost.Training;
            if (host == null || xp == 0) return false;
            (uint ranks, long cost) = RanksFor(kind, stype, xp);
            if (ranks == 0)
            {
                FacesHost.Say($"[faces] Skills: raise {kind} {stype} not sent: no number of ranks costs {xp:N0} XP");
                return false;
            }
            if (host.Raise((uint)kind, stype, ranks, cost, out string why)) return true;
            FacesHost.Say($"[faces] Skills: raise {kind} {stype} +{ranks} not sent: {why}");
            return false;
        }

        public static bool TrainSkill(uint stype, uint credits, bool defer = false)
        {
            IPlayerTraining? host = FacesHost.Training;
            if (host == null || credits == 0 || credits > int.MaxValue) return false;
            if (host.Train(stype, (int)credits, out string why)) return true;
            FacesHost.Say($"[faces] Skills: train skill {stype} not sent: {why}");
            return false;
        }

        /// <summary>
        /// The ranks <paramref name="xp"/> buys, from the numbers the face priced it with (the host's character sheet
        /// and the portal XpTable), at most <see cref="MaxRanks"/>, and their price; 0 ranks when no number of ranks
        /// costs exactly that.
        /// </summary>
        private static (uint Ranks, long Cost) RanksFor(TrainKind kind, uint stype, uint xp)
        {
            PlayerProgress? p = FacesHost.Progress();
            RynthCore.Engine.ImGuiBackend.Panels.SkillDatTables? t = RynthCore.Engine.ImGuiBackend.Panels.SkillDat.Tables;
            if (p == null || t == null) return (0, 0);
            (uint[]? table, uint ranks, uint spent) = kind switch
            {
                TrainKind.Attribute when stype is >= 1 and <= 6 => (t.AttributeXp, p.AttrRanks[stype], p.AttrXpSpent[stype]),
                TrainKind.Vital when stype is 1 or 3 or 5 => (t.VitalXp, p.VitalRanks[(stype + 1) / 2], p.VitalXpSpent[(stype + 1) / 2]),
                TrainKind.Skill when stype is >= 1 and <= PlayerProgress.MaxSkill => (
                    p.SkillClass[stype] >= 3 ? t.SpecializedXp : p.SkillClass[stype] == 2 ? t.TrainedXp : null,
                    p.SkillRanks[stype], p.SkillXpSpent[stype]),
                _ => ((uint[]?)null, 0u, 0u),
            };
            if (table == null) return (0, 0);
            for (int n = 1; ; n++)
            {
                long cost = TrainingCosts.CostOf(table, ranks, spent, n);
                if (cost < 0 || cost > xp) return (0, 0);
                if (cost == xp)
                    return n <= MaxRanks ? ((uint)n, cost) : ((uint)MaxRanks, TrainingCosts.CostOf(table, ranks, spent, MaxRanks));
            }
        }
    }

    /// <summary>One community server's mastery feed: not here.</summary>
    internal static partial class MasteryFeed
    {
        public static MasterySnapshot? Snapshot => null;
        public static bool Unsupported => true;
        public static bool NoChatHook => true;
        public static void PanelOpened() { }
    }

    internal static partial class ServerInfo
    {
        public static bool IsAelrynth => false;
    }

    internal static partial class PlayerLifecycleLog
    {
        /// <summary>The player is between worlds (portal space).</summary>
        public static bool InWorldTransition => FacesHost.Objects?.Portaling ?? false;
    }

    internal static partial class WorldTransitionState
    {
        /// <summary>As the engine: while a transition holds, a wait still running lasts at least its window from now.</summary>
        public static long HoldDeadline(long untilMs, long nowMs, bool inTransition, long windowMs) =>
            inTransition && untilMs > nowMs ? Math.Max(untilMs, nowMs + windowMs) : untilMs;
    }

    internal static partial class ClientObjectHooks
    {
        public static bool TryGetObjectIntProperty(uint objectId, uint stype, out int value)
        {
            value = 0;
            return FacesHost.Objects?.TryGetInt(objectId, stype, out value) ?? false;
        }

        public static bool TryGetObjectDoubleProperty(uint objectId, uint stype, out double value)
        {
            value = 0;
            return FacesHost.Items?.TryGetDouble(objectId, stype, out value) ?? false;
        }

        public static bool TryGetObjectStringProperty(uint objectId, uint stype, out string value)
        {
            value = string.Empty;
            return FacesHost.Items?.TryGetString(objectId, stype, out value) ?? false;
        }

        public static bool TryGetObjectDataIdProperty(uint objectId, uint stype, out uint value)
        {
            value = 0;
            return FacesHost.Objects?.TryGetDataId(objectId, stype, out value) ?? false;
        }
    }
}
