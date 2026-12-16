// The login the tests start from, made in code: the frames a mirror host would hand the sidecar from the connection
// until the character stands in the world, each message written from its fields as the server writes it. It holds
// what the tests read:
//
//   1  the server's name for the world and the account's character list (the session is at character select);
//   2  the client asks to enter the world;
//   3  the server is ready, and the client enters with the character;
//   4  the player's description (its numbers, skills, spells, buffs, pack and what it wields), its title table and
//      its side pack's contents; then the player, and everything it carries;
//   5  the lifestone the player stands by, and the creatures around it (one holding a spear);
//   6  the client's login complete, and a buff the player casts on itself;
//   7  the buff, the end of the cast and the mana it cost;
//   then frames with nothing but their facts.
//
// Every frame's facts carry the game clock, and the player's place once it is in the world.

using RynthCore.Headless.Messages;
using RynthCore.Headless.Net;

namespace RynthSidecar.Tests;

internal static class SyntheticLogin
{
    public const string Account = "tester";
    public const string WorldName = "Testworld";
    public const string CharacterName = "Tester";
    public const uint Player = 0x50000001;

    /// <summary>The session clock at the first frame and between frames (ms); the game clock at the first frame (s).</summary>
    public const long StartMs = 1000, FrameMs = 50;
    public const double ServerTimeAtStart = 300_000_000;

    /// <summary>The frames after the buff with nothing but their facts.</summary>
    private const int QuietFrames = 4;

    /// <summary>The landblock the login is in: the player, the lifestone and the creatures are all on its ground.</summary>
    private const uint Landblock = 0xC6A9;

    /// <summary>Where the player stands, facing east: its place in every frame's facts once it is in the world.</summary>
    public static readonly WorldPosition Place = Outdoor(84, 108, 42, 90);

    // ItemType
    private const uint MeleeWeapon = 0x1, CreatureType = 0x10, Food = 0x20, Money = 0x40, Misc = 0x80, ContainerType = 0x200,
        SpellComponents = 0x1000, Caster = 0x8000, LifeStoneType = 0x10000000, TinkeringTool = 0x20000000;
    // ObjectDescriptionFlag
    private const uint Openable = 0x1, Stuck = 0x4, IsPlayer = 0x8, Attackable = 0x10, IsLifeStone = 0x4000, RequiresPackSlot = 0x800000;
    // Usable
    private const uint UsableNo = 0x1, UsableContained = 0x8, UsableViewed = 0x10, UsableRemote = 0x20;
    // EquipMask
    private const uint MeleeWeaponSlot = 0x100000, HeldSlot = 0x1000000;
    // PhysicsState
    private const uint Ethereal = 0x4, ReportCollisions = 0x8, IgnoreCollisions = 0x10, Gravity = 0x400;
    // RadarBehavior
    private const byte ShowAlways = 4;

    /// <summary>An object of the login's world, as its CreateObject describes it; a field left null is not sent.</summary>
    public sealed class Thing
    {
        public required uint Id;
        public required string Name;
        public required uint Wcid, Icon, ItemType;
        /// <summary>Its ObjectDescriptionFlags.</summary>
        public uint Flags;
        public uint PhysicsState = Ethereal | IgnoreCollisions | Gravity, Setup;
        public WorldPosition? At;
        /// <summary>Whose hand it is in (its physics parent); 0 for none.</summary>
        public uint HeldBy;
        public byte? ItemsCapacity, ContainersCapacity, RadarBehavior;
        public int? Value;
        public uint? Usable, Container, Wielder, ValidLocations, WieldedAt;
        public float? UseRadius;
        public ushort? Stack, MaxStack, Burden;
    }

    /// <summary>The player, as its CreateObject describes it.</summary>
    public static readonly Thing Me = new()
    {
        Id = Player, Name = CharacterName, Wcid = 1, Icon = 0x06001036, ItemType = CreatureType, Flags = IsPlayer | Attackable | Stuck,
        PhysicsState = ReportCollisions | Gravity, Setup = 0x02000001, At = Place,
        ItemsCapacity = 102, ContainersCapacity = 7, Usable = UsableNo, UseRadius = 0.5f, RadarBehavior = ShowAlways,
    };

    private const uint SackId = 0x80000106;

    /// <summary>
    /// The main pack, in its order: two kinds of spell component (stacks with room for more), pyreals, bread and a
    /// salvage tool (an Ust).
    /// </summary>
    public static readonly Thing[] MainPack =
    {
        Item(0x80000101, "Lead Scarab", 691, 0x060013E7, SpellComponents, Player, value: 150, burden: 60, stack: 15, maxStack: 100),
        Item(0x80000102, "Hyssop", 774, 0x0600140A, SpellComponents, Player, value: 200, burden: 20, stack: 20, maxStack: 100),
        Item(0x80000103, "Pyreal", 273, 0x0600229F, Money, Player, value: 5000, burden: 0, stack: 5000, maxStack: 25000),
        Item(0x80000104, "Bread", 259, 0x0600103F, Food, Player, value: 10, burden: 70, stack: 2, maxStack: 100, usable: UsableContained),
        Item(0x80000105, "Ust", 20646, 0x060026BA, TinkeringTool, Player, value: 10, burden: 10, usable: UsableContained),
    };

    /// <summary>The side pack in the main pack.</summary>
    public static readonly Thing Sack = new()
    {
        Id = SackId, Name = "Sack", Wcid = 166, Icon = 0x06001A82, ItemType = ContainerType, Flags = Openable, Setup = 0x02000181,
        Container = Player, ItemsCapacity = 24, ContainersCapacity = 0, Usable = UsableContained | UsableViewed | UsableRemote, Value = 65,
        Burden = 15,
    };

    /// <summary>A focus, which takes a pack slot in the main pack as the side pack does.</summary>
    public static readonly Thing Focus = new()
    {
        Id = 0x8000010A, Name = "Foci of Enchantment", Wcid = 15268, Icon = 0x0600207C, ItemType = Misc, Flags = RequiresPackSlot,
        Setup = 0x02000151, Container = Player, Usable = UsableContained | UsableViewed | UsableRemote, Value = 500, Burden = 400,
    };

    /// <summary>What is in the side pack, in its order.</summary>
    public static readonly Thing[] InSack =
    {
        Item(0x80000107, "Powdered Agate", 782, 0x060013D9, SpellComponents, SackId, value: 5, burden: 4, stack: 3, maxStack: 100),
        Item(0x80000108, "Birch Talisman", 741, 0x06001910, SpellComponents, SackId, value: 5, burden: 4, stack: 1, maxStack: 100),
    };

    /// <summary>The wand the player holds.</summary>
    public static readonly Thing Wand = new()
    {
        Id = 0x80000109, Name = "Training Wand", Wcid = 12748, Icon = 0x06002A3C, ItemType = Caster, Setup = 0x02000ED7, HeldBy = Player,
        Wielder = Player, ValidLocations = HeldSlot, WieldedAt = HeldSlot, Usable = UsableNo, Value = 25, Burden = 50,
    };

    /// <summary>The lifestone a few meters from the player.</summary>
    public static readonly Thing Lifestone = new()
    {
        Id = (0x7u << 28) | (Landblock << 12) | 0x007, Name = "Life Stone", Wcid = 509, Icon = 0x06001355, ItemType = LifeStoneType,
        Flags = Stuck | IsLifeStone, PhysicsState = IgnoreCollisions | Gravity, Setup = 0x020002EE, At = Outdoor(80, 104, 42, 0),
        Usable = UsableRemote, UseRadius = 2, RadarBehavior = ShowAlways,
    };

    private const uint MosswartId = 0x80000201;

    /// <summary>The creatures around the player, the nearest (about 27 m off) first.</summary>
    public static readonly Thing[] Creatures =
    {
        Monster(MosswartId, "Mudlurk Mosswart", 211, 0x06001039, Outdoor(100, 130, 42, 200)),
        Monster(0x80000203, "Blue Phyntos Wasp", 215, 0x0600103A, Outdoor(60, 150, 43, 45)),
        Monster(0x80000204, "Mud Golem", 200, 0x06001224, Outdoor(130, 60, 41, 300)),
    };

    /// <summary>The spear in the mosswart's hand.</summary>
    public static readonly Thing Spear = new()
    {
        Id = 0x80000202, Name = "Spear", Wcid = 348, Icon = 0x0600164E, ItemType = MeleeWeapon, Setup = 0x02000144, HeldBy = MosswartId,
        Wielder = MosswartId, ValidLocations = MeleeWeaponSlot, WieldedAt = MeleeWeaponSlot, Usable = UsableNo, Value = 170, Burden = 700,
    };

    /// <summary>Everything the player carries: the main pack, the side pack, the focus, the side pack's contents, the wand.</summary>
    public static IEnumerable<Thing> Carried => MainPack.Append(Sack).Append(Focus).Concat(InSack).Append(Wand);

    // ── the player's description ────────────────────────────────────────────

    public const int Level = 12, SkillCredits = 12;
    public const long TotalXp = 1_000_000, UnassignedXp = 600_000;

    /// <summary>Strength (1) .. Self (6): ranks, innate, XP spent.</summary>
    public static readonly (uint Ranks, uint Init, uint Xp)[] Attributes =
        { (10, 60, 5000), (10, 60, 5000), (0, 60, 0), (0, 50, 0), (5, 100, 2000), (5, 100, 2000) };

    /// <summary>Health, stamina and mana: ranks, innate, XP spent, current (each at its most).</summary>
    public static readonly (uint Ranks, uint Init, uint Xp, uint Current)[] Vitals =
        { (5, 0, 1000, 40), (0, 0, 0, 70), (0, 0, 0, 105) };

    /// <summary>The mana the buff cast once in the world costs.</summary>
    public const uint BuffMana = 10;

    // SkillAdvancementClass
    private const uint Untrained = 1, Trained = 2, Specialized = 3;

    /// <summary>The skills by id: ranks, training, XP spent. No weapon skill (1 to 13): the first is one never trained.</summary>
    public static readonly (uint Id, ushort Ranks, uint Training, uint Xp)[] Skills =
    {
        (6, 5, Trained, 3000),         // melee defense
        (14, 5, Trained, 3000),        // arcane lore
        (15, 5, Trained, 3000),        // magic defense
        (16, 5, Trained, 3000),        // mana conversion
        (20, 0, Untrained, 0),         // deception
        (22, 0, Trained, 0),           // jump
        (24, 0, Trained, 0),           // run
        (31, 10, Specialized, 9000),   // creature enchantment
        (33, 5, Trained, 3000),        // life magic
        (34, 10, Specialized, 9000),   // war magic
        (43, 0, Untrained, 0),         // void magic
    };

    /// <summary>The spells the character knows.</summary>
    public static readonly uint[] Spells = { 2, 18, 157, 557, 1349, 1421, 1445 };

    /// <summary>Each spell's charge, in a description whose pages carry one.</summary>
    public const float SpellCharge = 0.75f;

    // EnchantmentTypeFlags
    private const uint AttributeStat = 0x1, SkillStat = 0x10, SingleStat = 0x1000, Additive = 0x8000, Beneficial = 0x2000000;

    /// <summary>A buff: its spell and category, and the attribute or skill it raises by how much.</summary>
    public readonly record struct Buff(ushort Spell, ushort Category, uint StatKind, uint StatKey, float Amount);

    /// <summary>The buffs the description lists: strength, focus and creature enchantment.</summary>
    public static readonly Buff[] Buffs =
    {
        new(2, 1, AttributeStat, 1, 10),
        new(1421, 9, AttributeStat, 5, 10),
        new(557, 43, SkillStat, 31, 10),
    };

    /// <summary>The buff the player casts on itself once in the world: willpower (Self).</summary>
    public static readonly Buff Cast = new(1445, 11, AttributeStat, 6, 10);

    /// <summary>The titles the character holds, and the one on display.</summary>
    public static readonly uint[] Titles = { 1, 7 };
    public const uint DisplayTitle = 7;

    // ── the frames ──────────────────────────────────────────────────────────

    /// <param name="chargedSpells">The description's spell book pages in the older form, each with its charge, as a world
    /// with spell charges writes them (the Launch worlds'); else in the form ACE writes.</param>
    public static List<RecordedFrame> Frames(bool chargedSpells = false)
    {
        var b = new Builder();

        RecordedFrame f = b.Next(inWorld: false);
        f.Received.Add(ServerName());
        f.Received.Add(CharacterList());

        f = b.Next(inWorld: false);
        f.Sent.Add(LoginMessages.EnterWorldRequest());

        f = b.Next(inWorld: false);
        f.Received.Add(new WireWriter(4).U32(Opcode.EnterWorldServerReady).ToArray());
        f.Sent.Add(LoginMessages.EnterWorld(Player, Account));

        f = b.Next(inWorld: true);
        f.Received.Add(b.Event(PlayerDescription.EventType, w => Description(w, chargedSpells)));
        f.Received.Add(b.Event(TitleTableEvent, w =>
        {
            w.U32(1).U32(DisplayTitle).U32((uint)Titles.Length);   // the table's version, the title on display, the titles
            foreach (uint t in Titles) w.U32(t);
        }));
        f.Received.Add(b.Event(WorldEvent.ViewContents, w =>
        {
            w.U32(SackId).U32((uint)InSack.Length);
            foreach (Thing t in InSack) w.U32(t.Id).U32(0);   // each item and its kind (0: an ordinary item)
        }));
        f.Received.Add(new WireWriter(8).U32(Opcode.PlayerCreate).U32(Player).ToArray());
        f.Received.Add(CreateObject(Me));
        foreach (Thing t in Carried) f.Received.Add(CreateObject(t));

        f = b.Next(inWorld: true);
        f.Received.Add(CreateObject(Lifestone));
        foreach (Thing t in Creatures.Append(Spear)) f.Received.Add(CreateObject(t));

        f = b.Next(inWorld: true);
        f.Sent.Add(b.Action(ActionType.LoginComplete));
        f.Sent.Add(b.Action(ActionType.CastUntargeted, GameActions.CastUntargeted(Cast.Spell)));

        f = b.Next(inWorld: true);
        f.Received.Add(b.Event(WorldEvent.MagicUpdateEnchantment, w => Enchantment(w, Cast)));
        f.Received.Add(b.Event(WorldEvent.UseDone, w => w.U32(0)));
        // The mana's current value (PrivateUpdateAttribute2ndLevel: a sequence byte, then 6, the mana's current value).
        f.Received.Add(new WireWriter(16).U32(WorldOpcode.PrivateUpdateVitalCurrent).U8(1).U32(6).U32(Vitals[2].Current - BuffMana).ToArray());

        for (int i = 0; i < QuietFrames; i++) b.Next(inWorld: true);
        return b.Frames;
    }

    /// <summary>The game events in the frames (each with its envelope).</summary>
    public static int GameEvents(IEnumerable<RecordedFrame> frames) =>
        frames.Sum(f => f.Received.Count(m => BitConverter.ToUInt32(m, 0) == Opcode.GameEvent));

    /// <summary>The frames in order, each on the session clock and the game clock; the game events and actions numbered.</summary>
    private sealed class Builder
    {
        public readonly List<RecordedFrame> Frames = new();
        private uint _events, _actions;

        public RecordedFrame Next(bool inWorld)
        {
            int n = Frames.Count;
            var f = new RecordedFrame
            {
                N = n + 1, T = StartMs + n * FrameMs, Server = ServerTimeAtStart + n * FrameMs / 1000.0, Place = inWorld ? Place : null,
            };
            Frames.Add(f);
            return f;
        }

        /// <summary>A game event to the player, in its envelope (0xF7B0, the player, the event's sequence, its type).</summary>
        public byte[] Event(uint type, Action<WireWriter> body)
        {
            var w = new WireWriter(64).U32(Opcode.GameEvent).U32(Player).U32(++_events).U32(type);
            body(w);
            return w.ToArray();
        }

        /// <summary>A game action the client sends, numbered.</summary>
        public byte[] Action(uint type, byte[]? payload = null) => LoginMessages.GameAction(++_actions, type, payload ?? Array.Empty<byte>());
    }

    private const uint TitleTableEvent = 0x0029;

    /// <summary>ServerName (0xF7E1): the players online, the most there may be, the world's name.</summary>
    private static byte[] ServerName() => new WireWriter(32).U32(Opcode.ServerName).I32(1).I32(1000).String16L(WorldName).ToArray();

    /// <summary>CharacterList (0xF658): the account's one character, the slots it has and its name.</summary>
    private static byte[] CharacterList() =>
        new WireWriter(64).U32(Opcode.CharacterList).U32(0)
            .U32(1).U32(Player).String16L(CharacterName).U32(0)   // the characters: id, name, seconds until deleted (0: not being deleted)
            .U32(0).U32(11).String16L(Account).U32(1)             // the slots, the account, Turbine chat on
            .ToArray();

    /// <summary>The player's description (game event 0x0013), its fields in the order the server writes them.</summary>
    private static void Description(WireWriter w, bool chargedSpells)
    {
        const uint ints = 0x01, strings = 0x10, int64s = 0x80;   // the property tables sent
        const uint weenieType = 11;                              // the player's weenie type (the world model doesn't read it)
        w.U32(ints | strings | int64s).U32(weenieType);
        uint burden = Carried.Aggregate(0u, (sum, t) => sum + (uint)(t.Burden ?? 0));
        Table(w, 4);
        w.U32(5).I32((int)burden);                // EncumbranceVal
        w.U32(20).I32(MainPack[2].Value ?? 0);    // CoinValue
        w.U32(24).I32(SkillCredits);              // AvailableSkillCredits
        w.U32(25).I32(Level);                     // Level
        Table(w, 2);
        w.U32(1).U64(TotalXp);                    // TotalExperience
        w.U32(2).U64(UnassignedXp);               // AvailableExperience
        Table(w, 1);
        w.U32(1).String16L(CharacterName);        // Name

        const uint attributes = 0x1, skills = 0x2, spells = 0x100, enchantments = 0x200;
        w.U32(attributes | skills | spells | enchantments).U32(1);   // the vectors sent; it has health
        w.U32(0x1FF);                                                // the six attributes and the three vitals
        foreach (var a in Attributes) w.U32(a.Ranks).U32(a.Init).U32(a.Xp);
        foreach (var v in Vitals) w.U32(v.Ranks).U32(v.Init).U32(v.Xp).U32(v.Current);
        Table(w, Skills.Length);
        foreach (var s in Skills)
            w.U32(s.Id).U16(s.Ranks).U16(1).U32(s.Training).U32(s.Xp).U32(0).U32(0).F64(0);   // adjust 1, innate, resistance, last used
        Table(w, Spells.Length);
        // Each spell's page: one float, the casting likelihood plus 2 (ACE's); or, below 2, the page's charge, a dword
        // the client skips and the likelihood (12 bytes), the form a world with spell charges writes.
        foreach (uint s in Spells)
        {
            if (chargedSpells) w.U32(s).F32(SpellCharge).U32(0).F32(0);
            else w.U32(s).F32(2);
        }
        const uint additive = 0x2;   // the enchantment registry: one list, the additive buffs
        w.U32(additive).U32((uint)Buffs.Length);
        foreach (Buff e in Buffs) Enchantment(w, e);

        w.U32(0).I32(0);   // character options: none, so no shortcuts and one spell bar
        w.U32(0);          // the spell bar, empty
        // The main pack (0: an ordinary item, 1: a container, 2: a focus), then what is wielded: where, and its cover
        // priority.
        w.U32((uint)MainPack.Length + 2);
        foreach (Thing t in MainPack) w.U32(t.Id).U32(0);
        w.U32(SackId).U32(1);
        w.U32(Focus.Id).U32(2);
        w.U32(1).U32(Wand.Id).U32(HeldSlot).U32(0);
    }

    /// <summary>A packed hash table's header: its entries, and its buckets (which the reader skips).</summary>
    private static void Table(WireWriter w, int entries) => w.U16((ushort)entries).U16(64);

    /// <summary>One enchantment as the server writes it: cast by the player, for half an hour from the start of the clock.</summary>
    private static void Enchantment(WireWriter w, Buff e)
    {
        const ushort layer = 1, noSpellSet = 0;
        const uint powerLevel = 1;
        const double start = 0, duration = 1800, lastDegraded = 0;
        const float degradeModifier = 0, degradeLimit = -666;
        w.U16(e.Spell).U16(layer).U16(e.Category).U16(noSpellSet).U32(powerLevel).F64(start).F64(duration).U32(Player)
            .F32(degradeModifier).F32(degradeLimit).F64(lastDegraded)
            .U32(Beneficial | Additive | SingleStat | e.StatKind).U32(e.StatKey).F32(e.Amount);
    }

    /// <summary>CreateObject (0xF745): the object's id, its model (none here), its physics and its weenie header.</summary>
    private static byte[] CreateObject(Thing t)
    {
        var w = new WireWriter(128).U32(Opcode.ObjectCreate).U32(t.Id);
        w.U8(0x11).U8(0).U8(0).U8(0);   // the model: its header, then no palettes, textures or parts

        // PhysicsDescriptionFlag
        const uint setupFlag = 0x1, parentFlag = 0x20, positionFlag = 0x8000;
        const uint rightHand = 1;
        w.U32(setupFlag | (t.HeldBy != 0 ? parentFlag : 0) | (t.At != null ? positionFlag : 0)).U32(t.PhysicsState);
        if (t.At is { } p) w.U32(p.Cell).F32(p.X).F32(p.Y).F32(p.Z).F32(p.Qw).F32(p.Qx).F32(p.Qy).F32(p.Qz);
        w.U32(t.Setup);
        if (t.HeldBy != 0) w.U32(t.HeldBy).U32(rightHand);
        // The sequences (position, movement, state, vector, teleport, server control, force position, visual
        // description), all at 0, and the instance's, its first life.
        for (int i = 0; i < 8; i++) w.U16(0);
        w.U16(1).Align4();

        // WeenieHeaderFlag: each field there is, in the order the header writes them.
        uint flags = (t.ItemsCapacity != null ? 0x2u : 0) | (t.ContainersCapacity != null ? 0x4u : 0) | (t.Value != null ? 0x8u : 0)
            | (t.Usable != null ? 0x10u : 0) | (t.UseRadius != null ? 0x20u : 0) | (t.Stack != null ? 0x1000u : 0)
            | (t.MaxStack != null ? 0x2000u : 0) | (t.Container != null ? 0x4000u : 0) | (t.Wielder != null ? 0x8000u : 0)
            | (t.ValidLocations != null ? 0x10000u : 0) | (t.WieldedAt != null ? 0x20000u : 0) | (t.Burden != null ? 0x200000u : 0)
            | (t.RadarBehavior != null ? 0x800000u : 0);
        const uint iconType = 0x06000000;   // an icon's id goes without its type
        w.U32(flags).String16L(t.Name).PackedU32(t.Wcid).PackedU32(t.Icon & ~iconType).U32(t.ItemType).U32(t.Flags).Align4();
        if (t.ItemsCapacity is { } items) w.U8(items);
        if (t.ContainersCapacity is { } containers) w.U8(containers);
        if (t.Value is { } value) w.I32(value);
        if (t.Usable is { } usable) w.U32(usable);
        if (t.UseRadius is { } radius) w.F32(radius);
        if (t.Stack is { } stack) w.U16(stack);
        if (t.MaxStack is { } maxStack) w.U16(maxStack);
        if (t.Container is { } container) w.U32(container);
        if (t.Wielder is { } wielder) w.U32(wielder);
        if (t.ValidLocations is { } valid) w.U32(valid);
        if (t.WieldedAt is { } at) w.U32(at);
        if (t.RadarBehavior is { } radar) w.U8(radar);
        if (t.Burden is { } burden) w.U16(burden);
        return w.Align4().ToArray();
    }

    /// <summary>A place on the landblock's ground: the outdoor cell its x and y fall in (8 by 8 cells of 24 m), turned to a heading.</summary>
    private static WorldPosition Outdoor(float x, float y, float z, float heading)
    {
        uint cell = (uint)(x / 24) * 8 + (uint)(y / 24) + 1;
        return FedSession.PlaceFromHeading((Landblock << 16) | cell, x, y, z, heading);
    }

    /// <summary>An item in a container.</summary>
    private static Thing Item(uint id, string name, uint wcid, uint icon, uint type, uint container, int value, ushort burden,
                              ushort? stack = null, ushort? maxStack = null, uint usable = UsableNo) => new()
    {
        Id = id, Name = name, Wcid = wcid, Icon = icon, ItemType = type, Container = container, Value = value, Burden = burden,
        Stack = stack, MaxStack = maxStack, Usable = usable, Setup = 0x02000181,
    };

    /// <summary>A creature on the ground, there to be fought.</summary>
    private static Thing Monster(uint id, string name, uint wcid, uint icon, WorldPosition at) => new()
    {
        Id = id, Name = name, Wcid = wcid, Icon = icon, ItemType = CreatureType, Flags = Stuck | Attackable,
        PhysicsState = ReportCollisions | Gravity, Setup = 0x02000001, At = at,
        ItemsCapacity = 0, ContainersCapacity = 0, Usable = UsableNo, UseRadius = 1, RadarBehavior = ShowAlways,
    };
}
