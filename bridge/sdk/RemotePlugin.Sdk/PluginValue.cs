using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RemotePlugin.Sdk;

/// <summary>The kind of a <see cref="PluginValue"/>.</summary>
public enum ValueKind
{
    Null,
    Bool,
    /// <summary>A JSON number written without a fraction or exponent that fits in 64 bits.</summary>
    Integer,
    /// <summary>Any other JSON number.</summary>
    Number,
    String,
    List,
    Map,
    /// <summary>Bytes, carried on the wire as a frame attachment named by <c>{"$blob": n}</c>.</summary>
    Bytes,
}

/// <summary>
/// A value of the plugin contract: JSON, plus bytes. Immutable. Maps keep their keys in the order
/// they were read or built.
/// </summary>
public sealed class PluginValue : IEquatable<PluginValue>
{
    private readonly object? _payload;
    private readonly long _integer;
    private readonly double _number;
    private readonly Dictionary<string, int>? _index;

    public static readonly PluginValue Null = new(ValueKind.Null, null);
    public static readonly PluginValue True = new(ValueKind.Bool, true);
    public static readonly PluginValue False = new(ValueKind.Bool, false);
    public static readonly PluginValue EmptyMap = new(Array.Empty<KeyValuePair<string, PluginValue>>());
    public static readonly PluginValue EmptyList = new(ValueKind.List, Array.Empty<PluginValue>());

    public ValueKind Kind { get; }

    private PluginValue(ValueKind kind, object? payload)
    {
        Kind = kind;
        _payload = payload;
    }

    private PluginValue(long value)
    {
        Kind = ValueKind.Integer;
        _integer = value;
        _number = value;
    }

    private PluginValue(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new ArgumentException("A JSON number is finite.", nameof(value));
        }
        Kind = ValueKind.Number;
        _number = value;
    }

    private PluginValue(KeyValuePair<string, PluginValue>[] entries)
    {
        Kind = ValueKind.Map;
        _payload = entries;
        _index = new Dictionary<string, int>(entries.Length, StringComparer.Ordinal);
        for (int i = 0; i < entries.Length; i++)
        {
            _index[entries[i].Key] = i;
        }
    }

    public static PluginValue From(bool value) => value ? True : False;
    public static PluginValue From(long value) => new(value);
    public static PluginValue From(double value) => new(value);
    public static PluginValue From(string value) => new(ValueKind.String, value ?? throw new ArgumentNullException(nameof(value)));
    public static PluginValue FromBytes(ReadOnlyMemory<byte> bytes) => new(ValueKind.Bytes, bytes);
    public static PluginValue List(params PluginValue[] items) => new(ValueKind.List, (PluginValue[])items.Clone());
    public static PluginValue List(IEnumerable<PluginValue> items) => new(ValueKind.List, items.ToArray());

    /// <summary>A map from key and value pairs. A repeated key keeps its first place and its last value.</summary>
    public static PluginValue Map(params (string Key, PluginValue Value)[] entries) =>
        Map(entries.Select(e => new KeyValuePair<string, PluginValue>(e.Key, e.Value)));

    public static PluginValue Map(IEnumerable<KeyValuePair<string, PluginValue>> entries)
    {
        var list = new List<KeyValuePair<string, PluginValue>>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (entry.Key is null || entry.Value is null)
            {
                throw new ArgumentException("A map's keys and values are never null references; use PluginValue.Null.");
            }
            if (seen.TryGetValue(entry.Key, out int at))
            {
                list[at] = entry;
            }
            else
            {
                seen[entry.Key] = list.Count;
                list.Add(entry);
            }
        }
        return new PluginValue(list.ToArray());
    }

    public static implicit operator PluginValue(bool value) => From(value);
    public static implicit operator PluginValue(int value) => From(value);
    public static implicit operator PluginValue(uint value) => From(value);
    public static implicit operator PluginValue(long value) => From(value);
    public static implicit operator PluginValue(double value) => From(value);
    public static implicit operator PluginValue(string value) => From(value);
    public static implicit operator PluginValue(byte[] value) => FromBytes(value);
    public static implicit operator PluginValue(ReadOnlyMemory<byte> value) => FromBytes(value);

    public bool IsNull => Kind == ValueKind.Null;

    public bool AsBool() => Kind == ValueKind.Bool ? (bool)_payload! : throw Mismatch(ValueKind.Bool);

    /// <summary>The value as a 64-bit integer: an integer, or a number with no fraction in range.</summary>
    public long AsInt64()
    {
        if (Kind == ValueKind.Integer)
        {
            return _integer;
        }
        if (Kind == ValueKind.Number && Math.Floor(_number) == _number && _number >= long.MinValue && _number < 9.2233720368547758E18)
        {
            return (long)_number;
        }
        throw Mismatch(ValueKind.Integer);
    }

    public int AsInt32()
    {
        long v = AsInt64();
        return v is >= int.MinValue and <= int.MaxValue ? (int)v : throw new InvalidCastException($"{v} does not fit in 32 bits.");
    }

    public uint AsUInt32()
    {
        long v = AsInt64();
        return v is >= 0 and <= uint.MaxValue ? (uint)v : throw new InvalidCastException($"{v} does not fit in an unsigned 32 bits.");
    }

    public double AsDouble() => Kind is ValueKind.Integer or ValueKind.Number ? _number : throw Mismatch(ValueKind.Number);

    public string AsString() => Kind == ValueKind.String ? (string)_payload! : throw Mismatch(ValueKind.String);

    public ReadOnlyMemory<byte> AsBytes() => Kind == ValueKind.Bytes ? (ReadOnlyMemory<byte>)_payload! : throw Mismatch(ValueKind.Bytes);

    public IReadOnlyList<PluginValue> AsList() => Kind == ValueKind.List ? (PluginValue[])_payload! : throw Mismatch(ValueKind.List);

    /// <summary>A map's entries, in order.</summary>
    public IReadOnlyList<KeyValuePair<string, PluginValue>> AsMap() =>
        Kind == ValueKind.Map ? (KeyValuePair<string, PluginValue>[])_payload! : throw Mismatch(ValueKind.Map);

    /// <summary>A map's value for <paramref name="key"/>; false when absent or when this is not a map.</summary>
    public bool TryGet(string key, out PluginValue value)
    {
        if (_index is not null && _index.TryGetValue(key, out int at))
        {
            value = ((KeyValuePair<string, PluginValue>[])_payload!)[at].Value;
            return true;
        }
        value = Null;
        return false;
    }

    /// <summary>A map's value for <paramref name="key"/>, or <see cref="Null"/> when absent.</summary>
    public PluginValue this[string key] => TryGet(key, out var v) ? v : Null;

    /// <summary>A list's item.</summary>
    public PluginValue this[int index] => AsList()[index];

    public bool ContainsKey(string key) => _index is not null && _index.ContainsKey(key);

    /// <summary>A string value, or null when absent or not a string.</summary>
    public string? GetString(string key) => TryGet(key, out var v) && v.Kind == ValueKind.String ? v.AsString() : null;

    private InvalidCastException Mismatch(ValueKind wanted) => new($"Expected {wanted}, found {Kind}.");

    public bool Equals(PluginValue? other)
    {
        if (other is null)
        {
            return false;
        }
        if (ReferenceEquals(this, other))
        {
            return true;
        }
        bool numeric = Kind is ValueKind.Integer or ValueKind.Number;
        bool otherNumeric = other.Kind is ValueKind.Integer or ValueKind.Number;
        if (numeric && otherNumeric)
        {
            return Kind == ValueKind.Integer && other.Kind == ValueKind.Integer
                ? _integer == other._integer
                : _number.Equals(other._number);
        }
        if (Kind != other.Kind)
        {
            return false;
        }
        switch (Kind)
        {
            case ValueKind.Null:
                return true;
            case ValueKind.Bool:
            case ValueKind.String:
                return Equals(_payload, other._payload);
            case ValueKind.Bytes:
                return AsBytes().Span.SequenceEqual(other.AsBytes().Span);
            case ValueKind.List:
                return AsList().SequenceEqual(other.AsList());
            case ValueKind.Map:
                var mine = AsMap();
                if (mine.Count != other.AsMap().Count)
                {
                    return false;
                }
                foreach (var entry in mine)
                {
                    if (!other.TryGet(entry.Key, out var theirs) || !entry.Value.Equals(theirs))
                    {
                        return false;
                    }
                }
                return true;
            default:
                return false;
        }
    }

    public override bool Equals(object? obj) => Equals(obj as PluginValue);

    public override int GetHashCode() => Kind switch
    {
        ValueKind.Integer or ValueKind.Number => _number.GetHashCode(),
        ValueKind.Bool or ValueKind.String => _payload!.GetHashCode(),
        ValueKind.Bytes => AsBytes().Length,
        ValueKind.List => AsList().Count,
        ValueKind.Map => AsMap().Count,
        _ => 0,
    };

    /// <summary>The value as JSON, with bytes shown as <c>{"$bytes": length}</c>; for logs and tests, not the wire.</summary>
    public override string ToString() => Kind switch
    {
        ValueKind.Null => "null",
        ValueKind.Bool => AsBool() ? "true" : "false",
        ValueKind.Integer => _integer.ToString(CultureInfo.InvariantCulture),
        ValueKind.Number => _number.ToString("R", CultureInfo.InvariantCulture),
        ValueKind.String => JsonCodec.Quote(AsString()),
        ValueKind.Bytes => "{\"$bytes\":" + AsBytes().Length.ToString(CultureInfo.InvariantCulture) + "}",
        ValueKind.List => "[" + string.Join(",", AsList().Select(v => v.ToString())) + "]",
        ValueKind.Map => "{" + string.Join(",", AsMap().Select(e => JsonCodec.Quote(e.Key) + ":" + e.Value)) + "}",
        _ => "?",
    };
}
