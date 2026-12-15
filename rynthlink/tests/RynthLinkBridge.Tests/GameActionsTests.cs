using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using RemotePlugin.Sdk;
using RynthLinkBridge;
using Xunit;

namespace RynthLinkBridge.Tests;

public class GameActionsTests
{
    private static byte[] U32s(params uint[] v)
    {
        var b = new byte[v.Length * 4];
        for (int i = 0; i < v.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i * 4), v[i]);
        return b;
    }

    /// <summary>The server's string: a u16 length, Latin-1, zeros until the length and text fill a multiple of 4.</summary>
    private static byte[] Str(string s)
    {
        var text = Encoding.Latin1.GetBytes(s);
        int used = 2 + text.Length;
        var b = new byte[used + (4 - used % 4) % 4];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)text.Length);
        text.CopyTo(b, 2);
        return b;
    }

    private static byte[] Cat(params byte[][] parts)
    {
        var all = new List<byte>();
        foreach (var p in parts) all.AddRange(p);
        return all.ToArray();
    }

    private static ContractCall Only(DecodedAction d)
    {
        Assert.False(d.Refused, d.Refusal);
        return Assert.Single(d.Calls);
    }

    [Fact]
    public void A_use_is_an_act_use_of_its_object()
    {
        ContractCall c = Only(GameActions.Decode(0x0036, U32s(0x80000123)));
        Assert.Equal("act.request", c.Op);
        Assert.Equal("act.use", c.Name);
        Assert.Equal(0x80000123u, c.Args["args"]["id"].AsUInt32());
    }

    [Fact]
    public void An_untargeted_cast_names_no_target_and_a_targeted_one_names_its_target()
    {
        ContractCall self = Only(GameActions.Decode(0x0048, U32s(557)));
        Assert.Equal("magic.cast", self.Name);
        Assert.Equal(557, self.Args["args"]["spell"].AsInt64());
        Assert.False(self.Args["args"].ContainsKey("target"));

        ContractCall other = Only(GameActions.Decode(0x004A, U32s(0x80000200, 27)));
        Assert.Equal(27, other.Args["args"]["spell"].AsInt64());
        Assert.Equal(0x80000200u, other.Args["args"]["target"].AsUInt32());
    }

    [Fact]
    public void A_melee_attack_keeps_its_height_and_power()
    {
        var p = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(p, 0x80000300);
        BinaryPrimitives.WriteUInt32LittleEndian(p.AsSpan(4), 3);
        BinaryPrimitives.WriteSingleLittleEndian(p.AsSpan(8), 0.75f);
        ContractCall c = Only(GameActions.Decode(0x0008, p));
        Assert.Equal("combat.attack", c.Name);
        Assert.Equal("low", c.Args["args"].GetString("height"));
        Assert.Equal(0.75, c.Args["args"]["power"].AsDouble(), 4);
    }

    [Fact]
    public void A_put_in_container_counts_its_slot_from_one()
    {
        var p = Cat(U32s(0x80000400, 0x50000001), new byte[4]);
        BinaryPrimitives.WriteInt32LittleEndian(p.AsSpan(8), 0);
        ContractCall c = Only(GameActions.Decode(0x0019, p));
        Assert.Equal("items.move", c.Name);
        Assert.Equal(1, c.Args["args"]["slot"].AsInt64());
    }

    [Fact]
    public void Talk_and_tell_read_the_servers_padded_strings()
    {
        ContractCall talk = Only(GameActions.Decode(0x0015, Str("@myquests")));
        Assert.Equal("chat.send", talk.Op);
        Assert.Equal("@myquests", talk.Args.GetString("text"));

        ContractCall tell = Only(GameActions.Decode(0x005D, Cat(Str("hello there"), Str("Bob"))));
        Assert.Equal("/tell Bob, hello there", tell.Args.GetString("text"));
    }

    [Fact]
    public void Peace_is_peace_and_any_other_mode_is_combat()
    {
        Assert.Equal("peace", Only(GameActions.Decode(0x0053, U32s(1))).Args["args"].GetString("mode"));
        Assert.Equal("combat", Only(GameActions.Decode(0x0053, U32s(8))).Args["args"].GetString("mode"));
    }

    [Fact]
    public void A_salvage_names_every_item_and_its_tool()
    {
        ContractCall c = Only(GameActions.Decode(0x027D, U32s(0x80000500, 2, 0x80000501, 0x80000502)));
        Assert.Equal("items.salvage", c.Name);
        Assert.Equal(2, c.Args["args"]["ids"].AsList().Count);
        Assert.Equal(0x80000500u, c.Args["args"]["tool"].AsUInt32());
    }

    [Fact]
    public void A_buy_lists_each_row_with_its_count()
    {
        ContractCall c = Only(GameActions.Decode(0x005F, U32s(0x80000600, 2, 5, 0x80000601, 1, 0x80000602, 0)));
        IReadOnlyList<PluginValue> rows = c.Args["args"]["items"].AsList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(5, rows[0]["count"].AsInt64());
        Assert.Equal(0x80000602u, rows[1]["id"].AsUInt32());
    }

    [Fact]
    public void A_health_query_needs_no_call()
    {
        DecodedAction d = GameActions.Decode(0x01BF, U32s(0x80000700));
        Assert.False(d.Refused);
        Assert.Empty(d.Calls);
    }

    [Fact]
    public void A_type_Dereth_has_no_action_for_is_refused()
    {
        DecodedAction d = GameActions.Decode(0xF61C, new byte[40]);
        Assert.True(d.Refused);
        Assert.Empty(d.Calls);
    }

    [Fact]
    public void A_payload_too_short_is_refused_not_thrown()
    {
        DecodedAction d = GameActions.Decode(0x004A, U32s(0x80000200));
        Assert.True(d.Refused);
    }

    [Fact]
    public void Casts_and_attacks_are_matched_by_kind()
    {
        Assert.Equal(GameActions.Kind(0x004A), GameActions.Kind(0x0048));
        Assert.Equal(GameActions.Kind(0x0008), GameActions.Kind(0x000A));
        Assert.NotEqual(GameActions.Kind(0x0036), GameActions.Kind(0x0035));
        // A corpse is closed by using it, as the game's close button does; a close the client sends itself is no use.
        Assert.Equal(GameActions.Kind(0x0036), GameActions.Sends(0x0195));
        Assert.NotEqual(GameActions.Kind(0x0036), GameActions.Kind(0x0195));
        Assert.Equal(GameActions.Kind(0x004A), GameActions.Sends(0x0048));
    }

    [Fact]
    public void Only_game_events_lack_a_top_level_opcode()
    {
        Assert.True(Bridge.IsTopLevel(0xF7B0));
        Assert.True(Bridge.IsTopLevel(0x02CD));
        Assert.True(Bridge.IsTopLevel(0x02BB));
        Assert.False(Bridge.IsTopLevel(0x0013));
    }
}
