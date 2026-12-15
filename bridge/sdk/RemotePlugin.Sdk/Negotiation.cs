using System;
using System.Collections.Generic;
using System.Linq;

namespace RemotePlugin.Sdk;

public enum PluginMode
{
    /// <summary>The host waits for each entry and answers calls from that frame's state.</summary>
    InFrame,
    /// <summary>The plugin keeps its own copy of the game from the message stream and each frame's facts.</summary>
    Mirror,
}

public enum Pace
{
    /// <summary>The host never waits for the plugin.</summary>
    Free,
    /// <summary>The host waits after each mirror frame for <c>frame-done</c>, within the entry budget.</summary>
    Lockstep,
}

/// <summary>What the plugin says in its hello.</summary>
public sealed class HelloOptions
{
    /// <summary>The plugin's manifest as JSON: at least <c>id</c>, <c>name</c>, <c>version</c> and <c>api</c>.</summary>
    public PluginValue Manifest { get; set; } = PluginValue.EmptyMap;
    public PluginMode Mode { get; set; } = PluginMode.InFrame;
    public Pace Pace { get; set; } = Pace.Free;
    /// <summary>Mirror mode: the feeds asked for, such as <see cref="Messages.FeedMessagesRaw"/> and <see cref="Messages.FeedFrameFacts"/>.</summary>
    public IReadOnlyList<string> Feeds { get; set; } = Array.Empty<string>();
    /// <summary>The SDK's name sent in <c>sdk</c>; this SDK's own when null.</summary>
    public string? Sdk { get; set; }
}

public enum CapabilityLevelKind
{
    /// <summary>The host does it, and the player sees it where there is something to see.</summary>
    Full,
    /// <summary>The host keeps what the plugin sets and answers reads of it, but draws nothing.</summary>
    Kept,
    /// <summary>Full, except the named parts, which are kept and not drawn.</summary>
    KeptParts,
}

/// <summary>How far a host backs one capability.</summary>
public sealed class CapabilityLevel
{
    public CapabilityLevelKind Kind { get; }
    /// <summary>For <see cref="CapabilityLevelKind.KeptParts"/>, the parts kept and not drawn; empty otherwise.</summary>
    public IReadOnlyList<string> KeptParts { get; }

    public CapabilityLevel(CapabilityLevelKind kind, IReadOnlyList<string>? keptParts = null)
    {
        Kind = kind;
        KeptParts = keptParts ?? Array.Empty<string>();
    }

    /// <summary>Whether <paramref name="part"/> (a node kind or a mark kind) is drawn.</summary>
    public bool Draws(string part) => Kind switch
    {
        CapabilityLevelKind.Full => true,
        CapabilityLevelKind.Kept => false,
        _ => !KeptParts.Contains(part, StringComparer.Ordinal),
    };

    public static CapabilityLevel Parse(string capability, PluginValue value)
    {
        if (value.Kind == ValueKind.String)
        {
            return value.AsString() switch
            {
                "full" => new CapabilityLevel(CapabilityLevelKind.Full),
                "kept" => new CapabilityLevel(CapabilityLevelKind.Kept),
                var other => throw new ProtocolException($"Capability \"{capability}\" has an unknown level \"{other}\"."),
            };
        }
        if (value.Kind == ValueKind.Map && value.AsMap().Count == 1 && value.TryGet("kept", out var parts) && parts.Kind == ValueKind.List)
        {
            return new CapabilityLevel(CapabilityLevelKind.KeptParts, ReadStrings(parts, "capabilities." + capability + ".kept"));
        }
        throw new ProtocolException($"Capability \"{capability}\"'s level is not \"full\", \"kept\" or {{\"kept\": [...]}}.");
    }

    internal static string[] ReadStrings(PluginValue list, string what)
    {
        if (list.Kind != ValueKind.List)
        {
            throw new ProtocolException($"\"{what}\" is a list of strings.");
        }
        return list.AsList().Select(v => v.Kind == ValueKind.String ? v.AsString() : throw new ProtocolException($"\"{what}\" is a list of strings.")).ToArray();
    }
}

/// <summary>The entry budget and its shares.</summary>
public sealed class HostLimits
{
    /// <summary>An entry's budget in milliseconds.</summary>
    public double EntryMs { get; init; }
    /// <summary><c>init</c>'s budget, in entries.</summary>
    public double LoadEntries { get; init; }
    /// <summary>The frame's share, in entries.</summary>
    public double FrameEntries { get; init; }
    /// <summary>
    /// Mirror mode: the most bytes of frames and answers the host holds for a plugin that has not
    /// read them; past it the host disconnects the plugin. Null when the host doesn't say.
    /// </summary>
    public long? BacklogBytes { get; init; }
}

/// <summary>The host's <c>welcome</c>: what it is and what it backs.</summary>
public sealed class Welcome
{
    public int Protocol { get; init; }
    public string Api { get; init; } = "";
    public string Game { get; init; } = "";
    public string HostName { get; init; } = "";
    public string HostVersion { get; init; } = "";
    public string? PluginId { get; init; }
    public IReadOnlyDictionary<string, CapabilityLevel> Capabilities { get; init; } = new Dictionary<string, CapabilityLevel>();
    /// <summary>True when the host answers every operation (<c>"ops": "all"</c>).</summary>
    public bool AllOps { get; init; }
    /// <summary>The operations the host answers, when not <see cref="AllOps"/>.</summary>
    public IReadOnlySet<string> Ops { get; init; } = new HashSet<string>();
    public IReadOnlySet<string> Unavailable { get; init; } = new HashSet<string>();
    /// <summary>Each extension namespace the host speaks, with its version.</summary>
    public IReadOnlyDictionary<string, long> Extensions { get; init; } = new Dictionary<string, long>();
    public IReadOnlyList<string> Feeds { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Facts { get; init; } = Array.Empty<string>();
    public HostLimits Limits { get; init; } = new();
    public PluginMode Mode { get; init; }
    public Pace Pace { get; init; }
    /// <summary><c>none</c>, <c>pregame</c> or <c>world</c>.</summary>
    public string Session { get; init; } = "none";
    /// <summary>The whole message, for fields this SDK doesn't read.</summary>
    public PluginValue Raw { get; init; } = PluginValue.EmptyMap;

    /// <summary>The capability's level, or null when the host doesn't offer it.</summary>
    public CapabilityLevel? Capability(string name) => Capabilities.TryGetValue(name, out var level) ? level : null;

    public bool HasFull(string capability) => Capability(capability)?.Kind == CapabilityLevelKind.Full;

    /// <summary>Whether a call of <paramref name="op"/> is worth sending: the host answers it and doesn't refuse it outright.</summary>
    public bool Answers(string op) => (AllOps || Ops.Contains(op)) && !Unavailable.Contains(op);

    public bool SpeaksExtension(string ns) => Extensions.ContainsKey(ns);

    public static Welcome Parse(PluginValue m)
    {
        if (Messages.TypeOf(m) != Messages.Welcome)
        {
            throw new ProtocolException($"Expected a welcome, found \"{Messages.TypeOf(m)}\".");
        }
        long protocol = Messages.RequireInt(m, "protocol");
        if (protocol is < 1 or > int.MaxValue || !Messages.ProtocolVersions.Contains((int)protocol))
        {
            throw new ProtocolException($"The host chose protocol {protocol}, which this SDK doesn't speak.");
        }

        var caps = new Dictionary<string, CapabilityLevel>(StringComparer.Ordinal);
        if (m.TryGet("capabilities", out var c))
        {
            if (c.Kind != ValueKind.Map)
            {
                throw new ProtocolException("\"capabilities\" is an object.");
            }
            foreach (var e in c.AsMap())
            {
                caps[e.Key] = CapabilityLevel.Parse(e.Key, e.Value);
            }
        }

        bool allOps = false;
        var ops = new HashSet<string>(StringComparer.Ordinal);
        if (m.TryGet("ops", out var o))
        {
            if (o.Kind == ValueKind.String && o.AsString() == "all")
            {
                allOps = true;
            }
            else
            {
                ops.UnionWith(CapabilityLevel.ReadStrings(o, "ops"));
            }
        }

        var extensions = new Dictionary<string, long>(StringComparer.Ordinal);
        if (m.TryGet("extensions", out var x))
        {
            if (x.Kind != ValueKind.Map)
            {
                throw new ProtocolException("\"extensions\" is an object.");
            }
            foreach (var e in x.AsMap())
            {
                extensions[e.Key] = e.Value.Kind == ValueKind.Integer ? e.Value.AsInt64() : throw new ProtocolException($"Extension \"{e.Key}\"'s version is a whole number.");
            }
        }

        var limits = m["limits"];
        var host = m["host"];
        return new Welcome
        {
            Protocol = (int)protocol,
            Api = m.GetString("api") ?? "",
            Game = m.GetString("game") ?? "",
            HostName = host.GetString("name") ?? "",
            HostVersion = host.GetString("version") ?? "",
            PluginId = m["plugin"].GetString("id"),
            Capabilities = caps,
            AllOps = allOps,
            Ops = ops,
            Unavailable = new HashSet<string>(m.TryGet("unavailable", out var u) ? CapabilityLevel.ReadStrings(u, "unavailable") : Array.Empty<string>(), StringComparer.Ordinal),
            Extensions = extensions,
            Feeds = m.TryGet("feeds", out var f) ? CapabilityLevel.ReadStrings(f, "feeds") : Array.Empty<string>(),
            Facts = m.TryGet("facts", out var fa) ? CapabilityLevel.ReadStrings(fa, "facts") : Array.Empty<string>(),
            Limits = new HostLimits
            {
                EntryMs = Number(limits, "entry_ms"),
                LoadEntries = Number(limits, "load_entries"),
                FrameEntries = Number(limits, "frame_entries"),
                BacklogBytes = limits.TryGet("backlog_bytes", out var b) && b.Kind == ValueKind.Integer ? b.AsInt64() : null,
            },
            Mode = m.GetString("mode") == Messages.ModeMirror ? PluginMode.Mirror : PluginMode.InFrame,
            Pace = m.GetString("pace") == Messages.PaceLockstep ? Pace.Lockstep : Pace.Free,
            Session = m.GetString("session") ?? "none",
            Raw = m,
        };
    }

    private static double Number(PluginValue map, string key) =>
        map.TryGet(key, out var v) && v.Kind is ValueKind.Integer or ValueKind.Number ? v.AsDouble() : 0;
}
