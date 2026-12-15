using System;
using System.Collections.Generic;
using System.Linq;

namespace RemotePlugin.Sdk.Events;

/// <summary>An event's data is not the shape the schema declares: <see cref="Path"/> names the field.</summary>
public sealed class EventShapeException : FormatException
{
    public EventShapeException(string path, string why)
        : base($"{path} {why}")
    {
        Path = path;
    }

    /// <summary>The field, from the event's name: <c>chat.line.kind</c>.</summary>
    public string Path { get; }
}

/// <summary>
/// One event's data, typed as the frames' JSON Schema declares it (<c>Events.g.cs</c> holds a record
/// for each). A field the schema does not know is left out, so a newer host's additions are harmless.
/// </summary>
public abstract partial record EventData
{
    /// <summary>The event's name, as the host named it (<c>messages.Item_SetAppraiseInfo</c>, say).</summary>
    public string Event { get; init; } = "";
}

/// <summary>An event this SDK has no record for: an extension's, or a newer host's.</summary>
public sealed record UnknownEvent : EventData
{
    public required PluginValue Data { get; init; }
}

/// <summary>The readers the generated records are built with.</summary>
internal static class Read
{
    private static string Kind(PluginValue v) => v.Kind switch
    {
        ValueKind.Null => "nil",
        ValueKind.Bool => "a boolean",
        ValueKind.Integer => "an integer",
        ValueKind.Number => "a number",
        ValueKind.String => "text",
        ValueKind.List => "a list",
        ValueKind.Map => "a map",
        _ => "bytes",
    };

    private static EventShapeException Wrong(PluginValue v, string at, string want) =>
        new(at, $"is {Kind(v)}, where the schema says {want}");

    public static long Int(PluginValue v, string at) =>
        v.Kind == ValueKind.Integer || (v.Kind == ValueKind.Number && Math.Floor(v.AsDouble()) == v.AsDouble())
            ? v.AsInt64()
            : throw Wrong(v, at, "an integer");

    public static double Num(PluginValue v, string at) =>
        v.Kind is ValueKind.Integer or ValueKind.Number ? v.AsDouble() : throw Wrong(v, at, "a number");

    public static string Str(PluginValue v, string at) =>
        v.Kind == ValueKind.String ? v.AsString() : throw Wrong(v, at, "text");

    public static bool Bool(PluginValue v, string at) =>
        v.Kind == ValueKind.Bool ? v.AsBool() : throw Wrong(v, at, "a boolean");

    public static ReadOnlyMemory<byte> Bytes(PluginValue v, string at) =>
        v.Kind == ValueKind.Bytes ? v.AsBytes() : throw Wrong(v, at, "bytes");

    public static PluginValue Any(PluginValue v, string at) => v;

    public static PluginValue Map(PluginValue v, string at) =>
        v.Kind == ValueKind.Map ? v : throw Wrong(v, at, "a map");

    public static IReadOnlyList<T> List<T>(PluginValue v, string at, Func<PluginValue, string, T> item) =>
        v.Kind == ValueKind.List
            ? v.AsList().Select((x, i) => item(x, $"{at}[{i + 1}]")).ToArray()
            : throw Wrong(v, at, "a list");

    public static IReadOnlyDictionary<string, T> Dict<T>(PluginValue v, string at, Func<PluginValue, string, T> item) =>
        v.Kind == ValueKind.Map
            ? v.AsMap().ToDictionary(e => e.Key, e => item(e.Value, $"{at}.{e.Key}"))
            : throw Wrong(v, at, "a map");

    /// <summary>A field that is always there and never nil.</summary>
    public static T Req<T>(PluginValue map, string key, string at, Func<PluginValue, string, T> read)
    {
        string path = $"{at}.{key}";
        if (!map.TryGet(key, out PluginValue v) || v.IsNull)
        {
            throw new EventShapeException(path, "is missing, and the schema says it is always there");
        }
        return read(v, path);
    }

    /// <summary>A field that may be nil or absent, of a reference type.</summary>
    public static T? Opt<T>(PluginValue map, string key, string at, Func<PluginValue, string, T> read)
        where T : class =>
        map.TryGet(key, out PluginValue v) && !v.IsNull ? read(v, $"{at}.{key}") : null;

    /// <summary>A field that may be nil or absent, of a value type.</summary>
    public static T? OptV<T>(PluginValue map, string key, string at, Func<PluginValue, string, T> read)
        where T : struct =>
        map.TryGet(key, out PluginValue v) && !v.IsNull ? read(v, $"{at}.{key}") : null;

    /// <summary>A field of any value: <see cref="PluginValue.Null"/> when absent.</summary>
    public static PluginValue AnyField(PluginValue map, string key) => map[key];
}
