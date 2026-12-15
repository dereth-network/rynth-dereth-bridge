using System;
using System.Buffers.Binary;
using System.Linq;
using RynthLinkBridge;
using Xunit;

namespace RynthLinkBridge.Tests;

public class HistoryTests
{
    /// <summary>A message of <paramref name="type"/> about object <paramref name="obj"/>, <paramref name="size"/> bytes, marked <paramref name="mark"/>.</summary>
    private static byte[] Msg(uint type, uint obj, int size = 16, byte mark = 0)
    {
        var m = new byte[size];
        BinaryPrimitives.WriteUInt32LittleEndian(m, type);
        BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(4), obj);
        m[size - 1] = mark;
        return m;
    }

    [Fact]
    public void The_session_is_kept_from_the_character_list_with_only_each_objects_latest_position()
    {
        var h = new History(1 << 20);
        h.Add(Msg(0xF7E5, 1));                     // before the character list: another session's
        h.Add(Msg(History.CharacterList, 0));
        h.Add(Msg(0xF746, 0x50000001));            // in the world
        h.Add(Msg(0xF745, 7));                     // an object created
        h.Add(Msg(History.UpdatePosition, 7, mark: 1));
        h.Add(Msg(History.UpdatePosition, 8, mark: 1));
        h.Add(Msg(History.UpdatePosition, 7, mark: 2));
        var kept = h.Messages.Select(m => (BinaryPrimitives.ReadUInt32LittleEndian(m), BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(4)), m[^1])).ToArray();
        Assert.Equal(new (uint, uint, byte)[]
        {
            (History.CharacterList, 0, 0), (0xF746, 0x50000001, 0), (0xF745, 7, 0),
            (History.UpdatePosition, 8, 1), (History.UpdatePosition, 7, 2),
        }, kept);
        Assert.Equal(5, h.Count);
        Assert.Equal(5 * 16, h.Bytes);
    }

    [Fact]
    public void Positions_over_a_long_session_stay_within_the_bound_and_in_order()
    {
        var h = new History(64 * 1024);
        h.Add(Msg(History.CharacterList, 0));
        for (uint i = 0; i < 50_000; i++) h.Add(Msg(History.UpdatePosition, i % 10, mark: (byte)(i / 10 % 256)));
        Assert.False(h.Lost);
        Assert.Equal(11, h.Count);
        // The ten objects' latest positions, in the order they came: objects 0 to 9 of the last round.
        uint[] objs = h.Messages.Skip(1).Select(m => BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(4))).ToArray();
        Assert.Equal(Enumerable.Range(0, 10).Select(i => (uint)i), objs);
        Assert.All(h.Messages.Skip(1), m => Assert.Equal((byte)(49_999 / 10 % 256), m[^1]));
    }

    [Fact]
    public void Past_its_bound_the_history_is_lost_until_the_next_character_list()
    {
        var h = new History(100);
        h.Add(Msg(History.CharacterList, 0));
        Assert.False(h.Add(Msg(0xF745, 1, size: 60)));
        Assert.True(h.Add(Msg(0xF745, 2, size: 60)), "the message that passed the bound says so");
        Assert.True(h.Lost);
        Assert.Equal(0, h.Count);
        Assert.False(h.Add(Msg(0xF745, 3)), "lost once, not again");
        Assert.Equal(0, h.Count);
        h.Add(Msg(History.CharacterList, 0));
        Assert.False(h.Lost);
        Assert.Equal(1, h.Count);
    }
}
