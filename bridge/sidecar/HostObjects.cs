// The client's objects and the player's selection, as the faces ask for them, from the plugin host's world
// model: the same answers the plugin API gives (the headless host's object rules). The player's items and the
// item actions too, sent as the host's own action requests, and the Skills face's raises and trains, as the
// plugin API's Raise and TrainSkill make them.

using RynthCore.Faces;
using RynthCore.Headless.Host;
using RynthCore.Headless.World;

namespace RynthSidecar;

/// <summary>The faces' view of the client's objects, over one character's host context.</summary>
public sealed class HostObjects : IClientObjects, IClientItems, IPlayerTraining
{
    private readonly HostContext _ctx;
    private readonly HostSlots? _slots;

    public HostObjects(HostContext ctx, HostSlots? slots = null)
    {
        _ctx = ctx;
        _slots = slots;
    }

    public uint SelectedId => _ctx.SelectedId;

    public uint PlayerId => _ctx.World.Player.Id;

    public uint[] LiveIds => _ctx.World.Objects.Keys.ToArray();

    public bool TryGetPosition(uint id, out uint cell, out float x, out float y, out float z)
    {
        var at = Find(id)?.Position;
        (cell, x, y, z) = at is { } p ? (p.Cell, p.X, p.Y, p.Z) : (0u, 0f, 0f, 0f);
        return at != null;
    }

    /// <summary>A select request through the session (to the host the sidecar mirrors), as a plugin's would be.</summary>
    public bool Select(uint id) => Find(id) != null && _ctx.ActSetSelected(id);

    public string CharacterName => _ctx.World.PlayerObject?.Name ?? "";

    private bool _wasInWorld;

    public bool InWorld
    {
        get
        {
            bool now = _ctx.Session.State == RynthCore.Headless.Session.SessionState.InWorld && _ctx.World.Player.Id != 0;
            _wasInWorld |= now;
            return now;
        }
    }

    public bool LoggedOut => !InWorld && _wasInWorld;

    public bool Portaling => _ctx.Portaling;

    public bool TryGetCompass(out float heading)
    {
        var at = _ctx.World.PlayerObject?.Position;
        heading = at is { } p ? RynthCore.Headless.Host.Objects.ObjectProps.Heading(p.Qw, p.Qz) : 0;
        return at != null;
    }

    /// <summary>As the plugin API answers GetPlayerVitals: current and buffed maximum.</summary>
    public bool TryGetVitals(out uint health, out uint maxHealth, out uint stamina, out uint maxStamina, out uint mana, out uint maxMana)
    {
        health = maxHealth = stamina = maxStamina = mana = maxMana = 0;
        var sheet = _ctx.Sheet();
        if (!sheet.HasVital(1)) return false;
        (health, maxHealth) = (sheet.VitalCurrent(1), sheet.VitalBuffedMax(1));
        (stamina, maxStamina) = (sheet.VitalCurrent(2), sheet.VitalBuffedMax(2));
        (mana, maxMana) = (sheet.VitalCurrent(3), sheet.VitalBuffedMax(3));
        return true;
    }

    public double ServerTime => _ctx.ServerTimeNow;

    public bool TryGetInt(uint id, uint property, out int value)
    {
        value = 0;
        WorldObject? o = Find(id);
        return o != null && RynthCore.Headless.Host.Objects.ObjectProps.TryGetInt(o, property, out value);
    }

    public bool TryGetDataId(uint id, uint property, out uint value)
    {
        value = 0;
        WorldObject? o = Find(id);
        return o != null && RynthCore.Headless.Host.Objects.ObjectProps.TryGetDataId(o, property, out value);
    }

    /// <summary>The character sheet as the Skills faces read it (the plugin API's own figures).</summary>
    public ProgressFacts? Progress()
    {
        if (!_ctx.PlayerKnown) return null;
        var sheet = _ctx.Sheet();
        var player = _ctx.World.Player;
        WorldObject? me = _ctx.World.PlayerObject;
        var f = new ProgressFacts { PlayerId = player.Id, Vitae = sheet.Vitae };
        foreach (var (id, s) in player.SkillTable)
            f.Skills[id] = (s.Training, s.Ranks, s.Init, s.Xp, sheet.SkillBase(s), sheet.SkillBuffed(s));
        foreach (var (id, a) in player.AttributeTable)
            f.Attributes[id] = (a.Ranks, a.Init, a.Xp, a.Base, sheet.AttributeBuffed(id));
        for (uint v = 1; v <= 3; v++)
            if (sheet.HasVital(v) && player.Vitals.TryGetValue(v, out var vi))
                f.Vitals[v] = (vi.Ranks, vi.Init, vi.Xp, sheet.VitalBaseMax(v), sheet.VitalBuffedMax(v));
        if (me != null)
        {
            if (RynthCore.Headless.Host.Objects.ObjectProps.TryGetInt(me, 25, out int level)) f.Level = level;
            if (RynthCore.Headless.Host.Objects.ObjectProps.TryGetInt(me, 24, out int credits)) f.SkillCredits = credits;
            if (RynthCore.Headless.Host.Objects.ObjectProps.TryGetInt64(me, 1, out long total)) f.TotalXp = total;
            if (RynthCore.Headless.Host.Objects.ObjectProps.TryGetInt64(me, 2, out long unassigned)) f.UnassignedXp = unassigned;
            if (RynthCore.Headless.Host.Objects.ObjectProps.TryGetInt64(me, 6, out long lum)) f.Luminance = lum;
            if (RynthCore.Headless.Host.Objects.ObjectProps.TryGetInt64(me, 7, out long maxLum)) f.MaxLuminance = maxLum;
        }
        foreach (var e in player.ActiveEnchantments)
            if ((e.StatModType & 0x13) != 0)
                f.Buffs.Add((e.SpellId, _ctx.EnchantmentExpiry(e), e.StatModType, e.StatModKey, e.StatModValue, e.Category));
        return f;
    }

    public int CopyPlayerStatMods(uint[] spellIds, double[] expiryTimes, uint[] modTypes, uint[] modKeys, float[] modVals, uint[] categories)
    {
        if (!_ctx.PlayerKnown) return -1;
        var all = _ctx.World.Player.ActiveEnchantments;
        int n = new[] { all.Count, spellIds.Length, expiryTimes.Length, modTypes.Length, modKeys.Length, modVals.Length, categories.Length }.Min();
        for (int i = 0; i < n; i++)
        {
            var e = all[i];
            spellIds[i] = e.SpellId;
            expiryTimes[i] = _ctx.EnchantmentExpiry(e);
            modTypes[i] = e.StatModType;
            modKeys[i] = e.StatModKey;
            modVals[i] = e.StatModValue;
            categories[i] = e.Category;
        }
        return n;
    }

    private WorldObject? Find(uint id) => id != 0 && _ctx.World.Objects.TryGetValue(id, out WorldObject? o) ? o : null;

    public bool TryGetName(uint id, out string name)
    {
        name = Find(id)?.Name ?? "";
        return name.Length > 0;
    }

    public bool TryGetWcid(uint id, out uint wcid)
    {
        wcid = Find(id)?.WeenieClassId ?? 0;
        return wcid != 0;
    }

    public bool TryGetItemType(uint id, out uint itemType)
    {
        WorldObject? o = Find(id);
        itemType = o?.ItemType ?? 0;
        return o != null;
    }

    public bool TryGetDescription(uint id, out uint flags, out uint containerId, out uint wielderId)
    {
        WorldObject? o = Find(id);
        flags = o?.Desc.DescriptionFlags ?? 0;
        containerId = o?.ContainerId ?? 0;
        wielderId = o?.WielderId ?? 0;
        return o != null;
    }

    public bool TryGetAttackable(uint id, out bool attackable)
    {
        WorldObject? o = Find(id);
        attackable = o != null && RynthCore.Headless.Host.Objects.ObjectProps.IsAttackable(o, _ctx.World.PlayerObject);
        return o != null;
    }

    public bool TryGetInstanceId(uint id, uint property, out uint value)
    {
        value = 0;
        WorldObject? o = Find(id);
        return o != null && RynthCore.Headless.Host.Objects.ObjectProps.TryGetInstanceId(o, property, out value);
    }

    // ── the player's items ─────────────────────────────────────────────────

    public bool TryReadItem(uint id, out ItemFacts item)
    {
        item = default;
        WorldObject? o = Find(id);
        if (o == null) return false;
        var d = o.Desc;
        item = new ItemFacts
        {
            Wcid = o.WeenieClassId, Icon = o.Icon, Container = o.ContainerId, Wielder = o.WielderId,
            ValidLocations = d.ValidLocations ?? 0, Location = o.WieldedLocation, Type = o.ItemType,
            Value = (uint)(d.Value ?? 0), Useability = d.Usable ?? 0, StackSize = d.StackSize ?? 0,
            MaxStackSize = d.MaxStackSize ?? 0, Bitfield = d.DescriptionFlags, SpellId = d.Spell ?? 0,
            ItemsCapacity = d.ItemsCapacity ?? 0, Burden = d.Burden ?? 0,
            MaterialType = RynthCore.Headless.Host.Objects.ObjectProps.TryGetInt(o, 131, out int material) ? material : 0,
            Structure = d.Structure ?? 0, MaxStructure = d.MaxStructure ?? 0, Workmanship = d.Workmanship ?? 0,
        };
        return true;
    }

    public int OwnedIds(uint container, Span<uint> dest)
    {
        if (container == 0) return 0;
        int n = 0;
        foreach (WorldObject o in _ctx.World.Objects.Values)
            if ((o.ContainerId == container || o.WielderId == container) && n < dest.Length) dest[n++] = o.Id;
        return n;
    }

    public bool TryGetOwnership(uint id, out uint container, out uint wielder, out uint location)
    {
        WorldObject? o = Find(id);
        (container, wielder, location) = o != null ? (o.ContainerId, o.WielderId, o.WieldedLocation) : (0u, 0u, 0u);
        return o != null;
    }

    /// <summary>As the plugin API answers GetObjectAttribute: the player's own, base or buffed.</summary>
    public bool TryGetAttribute(uint id, uint attribute, bool raw, out uint value)
    {
        value = 0;
        if (attribute is < 1 or > 6 || id == 0 || id != _ctx.World.Player.Id || !_ctx.PlayerKnown) return false;
        var sheet = _ctx.Sheet();
        if (!sheet.HasAttribute(attribute)) return false;
        value = raw ? sheet.AttributeBase(attribute) : sheet.AttributeBuffed(attribute);
        return value != 0;
    }

    /// <summary>The host's full-pack rule: one of the player's containers holding its capacity of items.</summary>
    public bool IsContainerFull(uint container)
    {
        uint me = _ctx.World.Player.Id;
        WorldObject? c = Find(container);
        if (c == null || (container != me && c.ContainerId != me)) return false;
        int capacity = c.Desc.ItemsCapacity ?? 0;
        return capacity > 0 && _ctx.World.Contents(container).Count(o => !o.IsContainer) >= capacity;
    }

    public bool HasAppraisal(uint id) => _ctx.HasAppraisalData(id);

    public int SpellIds(uint id, uint[] into)
    {
        uint[]? spells = _ctx.IdentifySpells(id);
        if (spells == null || spells.Length == 0) return -1;
        Array.Copy(spells, into, Math.Min(spells.Length, into.Length));
        return spells.Length;
    }

    public bool TryGetBool(uint id, uint property, out bool value)
    {
        value = false;
        WorldObject? o = Find(id);
        return o != null && RynthCore.Headless.Host.Objects.ObjectProps.TryGetBool(o, property, out value);
    }

    public bool TryGetDouble(uint id, uint property, out double value)
    {
        value = 0;
        WorldObject? o = Find(id);
        return o != null && RynthCore.Headless.Host.Objects.ObjectProps.TryGetFloat(o, property, out value);
    }

    public bool TryGetString(uint id, uint property, out string value)
    {
        value = string.Empty;
        WorldObject? o = Find(id);
        return o != null && RynthCore.Headless.Host.Objects.ObjectProps.TryGetString(o, property, out value);
    }

    /// <summary>The player's own lists, from its description (the host keeps no other container's order).</summary>
    public bool TryGetOrder(uint container, bool packs, out uint[] ids)
    {
        ids = Array.Empty<uint>();
        var player = _ctx.World.Player;
        if (container == 0 || container != player.Id || !player.DescriptionReceived) return false;
        ids = (packs ? player.SidePackOrder : player.MainPackOrder).ToArray();
        return true;
    }

    public string ServerName => (_ctx.Session as FedSession)?.WorldName ?? "";

    public bool Use(uint id) => _ctx.ActUse(id);
    public bool Wield(uint id, uint equipMask) => _ctx.ActWield(id, equipMask);
    public bool Move(uint id, uint container, int slot, int amount) => _ctx.ActMoveItemInternal(id, container, slot, amount);
    public bool Split(uint id, uint container, int slot, int amount) => _ctx.ActSplitStack(id, container, slot, amount);
    public bool Give(uint id, uint target, int amount) => _ctx.ActGive(id, target, amount);

    public bool Drop(uint id)
    {
        if (!InWorld || Find(id) == null) return false;
        _ctx.Session.Drop(id);
        return true;
    }

    /// <summary>An identify (game action 0xC8), as the plugin API's RequestId sends it.</summary>
    public bool Identify(uint id)
    {
        if (!InWorld || id == 0) return false;
        _ctx.Session.Identify(id);
        return true;
    }

    public (int Seq, uint Error) LastUseDone => _ctx.LastUseDone;
    public (int Seq, uint Error, uint EventType, uint ObjectId) LastWeenieError => _ctx.LastWeenieError;

    // ── spending experience ────────────────────────────────────────────────

    /// <summary>The raises and trains go through the host's own entries (the sidecar's trainer sends them).</summary>
    public bool CanRaise => _slots != null;

    public bool CanTrain => _slots != null;

    /// <summary>The plugin API's Raise: checked against the host's own numbers, then the sidecar's trainer.</summary>
    public bool Raise(uint kind, uint stype, uint ranks, long xp, out string why)
    {
        var r = (RynthCore.PluginSdk.RaiseResult)(_slots?.Raise(kind, stype, ranks, xp) ?? (int)RynthCore.PluginSdk.RaiseResult.Unavailable);
        why = r.ToString();
        return r == RynthCore.PluginSdk.RaiseResult.Sent;
    }

    /// <summary>The plugin API's TrainSkill.</summary>
    public bool Train(uint skill, int credits, out string why)
    {
        var r = (RynthCore.PluginSdk.RaiseResult)(_slots?.TrainSkill(skill, credits) ?? (int)RynthCore.PluginSdk.RaiseResult.Unavailable);
        why = r.ToString();
        return r == RynthCore.PluginSdk.RaiseResult.Sent;
    }
}
