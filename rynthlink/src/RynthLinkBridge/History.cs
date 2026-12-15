// What the bridge keeps of the session for RynthLink's replay: whenever Rynth is reached with the character in the
// world (its first connection, or one after rynth-host restarted), the history goes to it between REPLAY_BEGIN and
// REPLAY_END, so it rebuilds the world rather than asking for a relog.

using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace RynthLinkBridge;

internal sealed class History
{
    /// <summary>The character list (0xF658): a session's start. What came before it is no state of this one.</summary>
    public const uint CharacterList = 0xF658;

    /// <summary>An object's position (0xF748): only an object's latest one is state.</summary>
    public const uint UpdatePosition = 0xF748;

    private readonly long _limit;
    private readonly List<byte[]?> _messages = new();
    private readonly Dictionary<uint, int> _positions = new();
    private long _bytes;
    private int _live;

    public History(long limitBytes) => _limit = limitBytes;

    /// <summary>The history outgrew its bound since the session started: none is kept, and none can be replayed.</summary>
    public bool Lost { get; private set; }

    /// <summary>The bytes kept.</summary>
    public long Bytes => _bytes;

    /// <summary>
    /// Keep a received message (whole, as RynthLink's SERVER_MESSAGE carries it). The character list starts the
    /// history over; an object's position replaces its earlier one. Answers whether this message lost the history.
    /// </summary>
    public bool Add(ReadOnlySpan<byte> m)
    {
        uint type = m.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(m) : 0;
        if (type == CharacterList) Clear();
        if (Lost) return false;
        if (type == UpdatePosition && m.Length >= 8)
        {
            uint obj = BinaryPrimitives.ReadUInt32LittleEndian(m.Slice(4));
            if (_positions.TryGetValue(obj, out int at)) Drop(at);
            _positions[obj] = _messages.Count;
        }
        _messages.Add(m.ToArray());
        _bytes += m.Length;
        _live++;
        if (_bytes <= _limit)
        {
            if (_messages.Count > 1024 && _live < _messages.Count / 2) Compact();
            return false;
        }
        Clear();
        Lost = true;
        return true;
    }

    /// <summary>The messages kept, in the order they came.</summary>
    public IEnumerable<byte[]> Messages
    {
        get
        {
            foreach (byte[]? m in _messages)
                if (m != null) yield return m;
        }
    }

    /// <summary>How many messages are kept.</summary>
    public int Count => _live;

    private void Drop(int at)
    {
        _bytes -= _messages[at]!.Length;
        _messages[at] = null;
        _live--;
    }

    /// <summary>The dropped slots taken out, the positions' places renumbered.</summary>
    private void Compact()
    {
        var moved = new Dictionary<int, int>();
        int to = 0;
        for (int from = 0; from < _messages.Count; from++)
        {
            if (_messages[from] == null) continue;
            moved[from] = to;
            _messages[to++] = _messages[from];
        }
        _messages.RemoveRange(to, _messages.Count - to);
        foreach (uint obj in new List<uint>(_positions.Keys)) _positions[obj] = moved[_positions[obj]];
    }

    private void Clear()
    {
        _messages.Clear();
        _positions.Clear();
        _bytes = 0;
        _live = 0;
        Lost = false;
    }
}
