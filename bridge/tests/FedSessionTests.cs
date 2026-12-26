// The fed session on its own: the login's messages and facts give the world model the UDP session
// would have, frame for frame, holding what the messages say; the session state follows the messages; the
// selection and the chat window are the client's; the player's place comes from the facts, or from what the
// client reported. The host's cast gate is busy while the client says its body still plays a motion.

using RynthCore.Headless.Host;
using RynthCore.Headless.Messages;
using RynthCore.Headless.Net;
using RynthCore.Headless.Session;
using RynthCore.Headless.World;
using RynthCore.PluginSdk.Net;
using Xunit;

namespace RynthSidecar.Tests;

public class FedSessionTests
{
    /// <summary>
    /// The UDP session hands each message it receives to its world model as it comes; the fed source, given the same
    /// messages with the ones the client sent and each frame's facts, has the same world model after every frame. (The
    /// facts give no place here: the UDP session places its player by what the server says, the fed source by the facts.)
    /// </summary>
    [Fact]
    public void Feeding_the_login_gives_the_world_model_the_udp_session_would_have_at_every_frame()
    {
        var fx = new Fixture();
        var udp = new WorldState(() => fx.Now);
        foreach (RecordedFrame f in fx.Frames)
        {
            fx.Now = f.T;
            foreach (byte[] m in f.Received)
            {
                fx.Fed.Received(m);
                Assert.True(ServerMessage.TryFromWire(m, out ServerMessage msg));
                udp.Apply(msg);
            }
            foreach (byte[] m in f.Sent) fx.Fed.Sent(m);
            fx.Fed.Facts(new FrameFacts(f.T / 1000.0, f.Server, f.Selection, null));
            Assert.True(WorldDump.Digest(udp) == WorldDump.Digest(fx.World), $"frame {f.N}: the world model differs from the session's");
        }
        Assert.Equal(SyntheticLogin.Player, fx.World.Player.Id);
        Assert.True(fx.World.Player.DescriptionReceived);
    }

    /// <summary>
    /// After the login the world model holds what its messages say: the player at its place (the facts'), its numbers,
    /// skills, spells, buffs (the description's and the one cast since) and titles; its pack in the description's order,
    /// the side pack's contents in its listing's, what it wields; and every object as its CreateObject described it.
    /// </summary>
    [Fact]
    public void The_world_model_holds_what_the_logins_messages_say()
    {
        var fx = new Fixture().FeedAll();
        WorldState w = fx.World;
        PlayerState p = w.Player;
        Assert.Equal(SyntheticLogin.Player, p.Id);
        Assert.Equal(SyntheticLogin.Place, w.PlayerObject!.Position);

        Assert.Equal(SyntheticLogin.Attributes.Select(a => new AttributeInfo(a.Ranks, a.Init, a.Xp)),
            Enumerable.Range(1, 6).Select(a => p.AttributeTable[(uint)a]));
        var vitals = SyntheticLogin.Vitals;
        Assert.Equal((vitals[0].Current, vitals[1].Current, vitals[2].Current - SyntheticLogin.BuffMana),
            (p.CurrentVital(Vital.Health), p.CurrentVital(Vital.Stamina), p.CurrentVital(Vital.Mana)));
        Assert.Equal(SyntheticLogin.Skills.Select(s => (s.Id, s.Ranks, s.Training, s.Xp)),
            p.SkillTable.Values.Select(s => (s.Id, s.Ranks, s.Training, s.Xp)));
        Assert.Equal(SyntheticLogin.Spells.Order(), p.SpellBook.Order());
        Assert.Equal(SyntheticLogin.Buffs.Append(SyntheticLogin.Cast).Select(b => (b.Spell, b.StatKey, b.Amount)),
            p.ActiveEnchantments.Select(e => (e.SpellId, e.StatModKey, e.StatModValue)));
        Assert.True(w.PlayerObject.TryGetInt(25, out int level));
        Assert.Equal(SyntheticLogin.Level, level);
        Assert.True(w.PlayerObject.TryGetInt64(2, out long unassigned));
        Assert.Equal(SyntheticLogin.UnassignedXp, unassigned);

        Assert.Equal(SyntheticLogin.MainPack.Select(t => t.Id), p.MainPackOrder);
        Assert.Equal(new[] { SyntheticLogin.Sack.Id, SyntheticLogin.Focus.Id }, p.SidePackOrder);
        Assert.Equal(SyntheticLogin.InSack.Select(t => t.Id), w.ContainerOrder(SyntheticLogin.Sack.Id));
        var (wielded, slot) = Assert.Single(p.EquippedItems);
        Assert.Equal((SyntheticLogin.Wand.Id, SyntheticLogin.Wand.WieldedAt!.Value), (wielded, slot));
        Assert.Equal(SyntheticLogin.Carried.Select(t => t.Id).Order(), fx.Carried.Select(o => o.Id).Order());

        var described = SyntheticLogin.Carried.Prepend(SyntheticLogin.Me).Append(SyntheticLogin.Lifestone)
            .Concat(SyntheticLogin.Creatures).Append(SyntheticLogin.Spear).ToList();
        Assert.Equal(described.Select(t => t.Id).Order(), w.Objects.Keys.Order());
        foreach (SyntheticLogin.Thing t in described)
        {
            WorldObject o = w.Get(t.Id)!;
            Assert.Equal((t.Name, t.Wcid, t.Icon, t.ItemType, t.Flags), (o.Name, o.WeenieClassId, o.Icon, o.ItemType, o.Desc.DescriptionFlags));
            Assert.Equal((t.Container ?? 0, t.Wielder ?? 0, t.At), (o.ContainerId, o.WielderId, o.Position));
            Assert.Equal((t.Stack ?? 1u, t.Value ?? 0), (o.StackSize, o.Value));
        }
    }

    /// <summary>
    /// A world with spell charges (the Launch worlds: Empyrean's, and ac1999's through the relay) writes each spell
    /// book page in the older form, the spell's charge, a dword and the likelihood (12 bytes) where ACE writes one
    /// float (4). The description is read as the client reads it, page by page: the player is described, with its
    /// spells and everything after them, and the plugins log in. Read as ACE's form, the description was dropped, the
    /// plugins never heard the login, and none of Rynth's windows ever drew.
    /// </summary>
    [Fact]
    public void A_description_whose_spell_pages_carry_charges_is_read_and_the_plugins_log_in()
    {
        var fx = new Fixture(chargedSpells: true).FeedAll();
        PlayerState p = fx.World.Player;
        Assert.True(p.DescriptionReceived);
        Assert.Equal(SyntheticLogin.Spells.Order(), p.SpellBook.Order());
        Assert.Equal(SyntheticLogin.Buffs.Append(SyntheticLogin.Cast).Select(b => (b.Spell, b.StatKey, b.Amount)),
            p.ActiveEnchantments.Select(e => (e.SpellId, e.StatModKey, e.StatModValue)));
        Assert.Equal(SyntheticLogin.MainPack.Select(t => t.Id), p.MainPackOrder);
        var (wielded, _) = Assert.Single(p.EquippedItems);
        Assert.Equal(SyntheticLogin.Wand.Id, wielded);
        // The same world model as the login whose pages are ACE's.
        Assert.Equal(WorldDump.Digest(new Fixture().FeedAll().World), WorldDump.Digest(fx.World));

        // The stand-in RynthAi over it hears the login (RynthAi's windows wait for it).
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        using var plugins = BridgeTable.Host(ctx, fx.Fed, out _);
        string dir = Directory.CreateTempSubdirectory("fakeai-").FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fakeai.dll"), Path.Combine(dir, "fakeai.dll"));
        Assert.True(plugins.Load(Path.Combine(dir, "fakeai.dll")));
        new HostBridge(ctx, plugins).Tick();
        Assert.True(Assert.Single(plugins.Plugins).LoginDelivered);
    }

    [Fact]
    public void Game_events_handed_over_without_their_envelope_give_the_same_world_model()
    {
        // A host that gives a game event with its own type first (no 0xF7B0, recipient, sequence), beside one that
        // gives it whole.
        var whole = new Fixture();
        var bare = new Fixture();
        foreach (RecordedFrame f in whole.Frames)
        {
            whole.Feed(f);
            bare.Now = f.T;
            foreach (byte[] m in f.Received)
                bare.Fed.Received(m.Length >= 16 && BitConverter.ToUInt32(m, 0) == 0xF7B0 ? m[12..] : m);
            foreach (byte[] m in f.Sent) bare.Fed.Sent(m);
            bare.Fed.Facts(new FrameFacts(f.T / 1000.0, f.Server, f.Selection, f.Place));
            Assert.True(WorldDump.Digest(whole.World) == WorldDump.Digest(bare.World), $"frame {f.N}: the world model differs");
        }
        Assert.Equal(0, whole.Fed.UnwrappedEvents);
        Assert.Equal(SyntheticLogin.GameEvents(whole.Frames), bare.Fed.UnwrappedEvents);
    }

    [Theory]
    [InlineData(0xF745u)]   // CreateObject
    [InlineData(0x02E9u)]   // a vital's current value
    [InlineData(0x02CDu)]   // a property
    [InlineData(0x02BBu)]   // speech
    [InlineData(0x0197u)]   // a stack's size
    public void A_top_level_message_is_left_as_it_is(uint type)
    {
        var fx = new Fixture();
        byte[] m = new WireWriter(8).U32(type).U32(7).ToArray();
        Assert.Equal(m, fx.Fed.WithEnvelope(m).ToArray());
    }

    [Fact]
    public void The_session_follows_the_messages_from_character_select_into_the_world()
    {
        var fx = new Fixture();
        var states = new List<SessionState>();
        fx.Fed.StateChanged += states.Add;
        fx.FeedAll();
        Assert.Equal(new[] { SessionState.CharacterSelect, SessionState.EnteringWorld, SessionState.InWorld }, states);
        Assert.Equal(SyntheticLogin.Account, fx.Fed.Account);
        Assert.Equal(SyntheticLogin.WorldName, fx.Fed.WorldName);
        Assert.Equal(new[] { (SyntheticLogin.Player, SyntheticLogin.CharacterName) }, fx.Fed.Characters);
        Assert.Equal(fx.Frames[^1].Server, fx.Fed.ServerTimeNow);
    }

    [Fact]
    public void A_selection_the_player_makes_reaches_the_plugins_and_asks_for_nothing()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        fx.Fed.Host = ctx;
        ctx.Events.Drain();
        fx.Requests.Requests.Clear();
        uint creature = fx.Creature.Id;

        fx.Fed.Facts(new FrameFacts(null, null, creature, null));

        Assert.Equal(creature, ctx.SelectedId);
        var change = Assert.Single(ctx.Events.Drain().OfType<PluginEvent.SelectedTargetChange>());
        Assert.Equal(creature, change.Current);
        Assert.Empty(fx.Requests.Requests);
    }

    [Fact]
    public void A_plugins_selection_is_one_request_and_the_client_taking_it_changes_nothing_more()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        fx.Fed.Host = ctx;
        ctx.Events.Drain();
        fx.Requests.Requests.Clear();
        uint creature = fx.Creature.Id, usable = fx.Usable.Id;

        Assert.True(ctx.ActSelectItem(creature));
        var asked = Assert.Single(fx.Requests.Requests);
        Assert.Equal("Select", asked.Op);
        Assert.Equal(creature, asked.U32("obj"));
        Assert.Single(ctx.Events.Drain().OfType<PluginEvent.SelectedTargetChange>());

        // The client takes it a frame later: nothing new.
        fx.Fed.Facts(new FrameFacts(null, null, creature, null));
        Assert.Empty(ctx.Events.Drain());
        Assert.Single(fx.Requests.Requests);

        // Then the player picks something else.
        fx.Fed.Facts(new FrameFacts(null, null, usable, null));
        Assert.Equal(usable, ctx.SelectedId);
        Assert.Single(ctx.Events.Drain().OfType<PluginEvent.SelectedTargetChange>());
        Assert.Single(fx.Requests.Requests);
    }

    [Fact]
    public void The_chat_window_lines_are_the_clients_and_a_line_the_host_prints_itself_is_heard_once()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        using var plugins = BridgeTable.Host(ctx, fx.Fed, out _);
        _ = new HostBridge(ctx, plugins);
        ctx.Events.Drain();
        int errors = ctx.LastWeenieError.Seq;

        // "You're too busy!" (0x1D) carries only a code: RynthCore's host prints retail's line for it itself, and the
        // client's own copy of that line, when it comes, is not heard again.
        fx.Fed.Received(new WireWriter(20).U32(0xF7B0).U32(fx.Me).U32(9998).U32(0x028A).U32(0x1D).ToArray());
        Assert.Equal(new PluginEvent.ChatWindowText("You're too busy!", 5), Assert.Single(ctx.Events.Drain().OfType<PluginEvent.ChatWindowText>()));
        Assert.Equal(errors + 1, ctx.LastWeenieError.Seq);
        Assert.Equal(0x1Du, ctx.LastWeenieError.Error);
        fx.Fed.ChatLine(5, "You're too busy!");
        Assert.Empty(ctx.Events.Drain().OfType<PluginEvent.ChatWindowText>());
        Assert.Equal(1, fx.Fed.DerivedLinesDropped);

        // Any other line the client prints is heard as it printed it; so is the same line again later.
        fx.Fed.ChatLine(7, "You cast Strength Other I on yourself");
        Assert.Equal(new PluginEvent.ChatWindowText("You cast Strength Other I on yourself", 7), Assert.Single(ctx.Events.Drain().OfType<PluginEvent.ChatWindowText>()));
        fx.Now += FedSession.DerivedLineMs + 1;
        fx.Fed.ChatLine(5, "You're too busy!");
        Assert.Single(ctx.Events.Drain().OfType<PluginEvent.ChatWindowText>());
    }

    /// <summary>RynthCore's host prints retail's line for an evade itself (2026.12.24.1), and RynthAi counts them: the
    /// client's own copy isn't heard again.</summary>
    [Theory]
    [InlineData(0x01B3u, "Drudge Prowler evaded your attack.", 0x16)]
    [InlineData(0x01B4u, "You evaded Drudge Prowler!", 0x15)]
    public void An_evade_is_heard_once(uint evade, string line, int chatType)
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        using var plugins = BridgeTable.Host(ctx, fx.Fed, out _);
        _ = new HostBridge(ctx, plugins);
        ctx.Events.Drain();
        fx.Fed.Received(new WireWriter(40).U32(0xF7B0).U32(fx.Me).U32(9998).U32(evade).String16L("Drudge Prowler").ToArray());
        fx.Fed.ChatLine((uint)chatType, line);
        Assert.Equal(new PluginEvent.ChatWindowText(line, chatType), Assert.Single(ctx.Events.Drain().OfType<PluginEvent.ChatWindowText>()));
        // The next evade is another line.
        fx.Fed.ChatLine((uint)chatType, line);
        Assert.Single(ctx.Events.Drain().OfType<PluginEvent.ChatWindowText>());
    }

    [Fact]
    public void Without_place_facts_the_position_the_client_reported_places_the_player()
    {
        var fx = new Fixture();
        foreach (RecordedFrame f in fx.Frames)
        {
            fx.Now = f.T;
            foreach (byte[] m in f.Received) fx.Fed.Received(m);
            foreach (byte[] m in f.Sent) fx.Fed.Sent(m);
            fx.Fed.Facts(new FrameFacts(f.T / 1000.0, f.Server, f.Selection, null));
        }
        var reported = new WorldPosition(0xBB660016, 70.5f, 131.25f, 7.0f, 0.5f, 0, 0, 0.8660254f);
        byte[] payload = GameActions.AutonomousPosition(reported, 1, 2, 3, 4, onGround: true);
        fx.Fed.Sent(LoginMessages.GameAction(77, ActionType.AutonomousPosition, payload));
        Assert.Equal(reported, fx.World.PlayerObject!.Position);
    }

    [Fact]
    public void A_place_given_by_its_heading_turns_the_player_about_z_as_the_walker_does()
    {
        var p = FedSession.PlaceFromHeading(0xBB660016, 1, 2, 3, 90f);
        Assert.Equal(90f, ClientSession.HeadingDegrees(p), 3);
        Assert.Equal(0f, p.Qx);
        Assert.Equal(0f, p.Qy);
    }

    [Fact]
    public void The_cast_gate_is_busy_while_the_clients_body_still_plays_a_motion()
    {
        var fx = new Fixture().FeedAll();
        var ctx = new HostContext(fx.Fed, "rynthbot", null, null);
        BridgeTable.Host(ctx, fx.Fed, out HostSlots slots);
        // A host that doesn't say: only a cast would make the gate busy.
        Assert.Null(fx.Fed.Animating);
        Assert.Equal(0, slots.CastBusy);
        bool readyBefore = slots.PlayerReady;

        fx.Fed.Animating = true;
        Assert.Equal(1, slots.CastBusy);
        Assert.False(slots.PlayerReady);

        fx.Fed.Animating = false;
        Assert.Equal(0, slots.CastBusy);
        Assert.Equal(readyBefore, slots.PlayerReady);
    }
}
