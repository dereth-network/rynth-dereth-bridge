// ============================================================================
//  rynth-sidecar - WorldDump.cs
//  The world model as canonical JSON, for comparing two of them: every object (its
//  description, place, container, wielder, stack, value, motion state, health, the property
//  tables, the identify spell book), and the player's own state (attributes, vitals,
//  skills, spells, enchantments, main pack and side packs in order, what is worn), with
//  everything in id or key order. Left out: the local clock's timestamps (CreatedMs,
//  UpdatedMs) and the raw player description, whose contents are all here already.
//  The digest is the first 16 hex digits of the dump's SHA-256.
// ============================================================================

using System.Buffers;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using RynthCore.Headless.Messages;
using RynthCore.Headless.World;

namespace RynthSidecar;

public static class WorldDump
{
    private static readonly JsonSerializerOptions DescOptions = new() { IncludeFields = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Dump(WorldState w, bool indented = false, ISet<uint>? skip = null)
    {
        var buf = new ArrayBufferWriter<byte>(64 * 1024);
        using (var j = new Utf8JsonWriter(buf, new JsonWriterOptions { Indented = indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            j.WriteStartObject();
            j.WriteNumber("playerId", w.Player.Id);
            j.WriteBoolean("described", w.Player.DescriptionReceived);
            if (w.PlayerRunRate is float rr) j.WriteNumber("runRate", rr); else j.WriteNull("runRate");
            j.WriteNumber("openContainer", w.OpenContainer);

            j.WriteStartObject("player");
            PlayerState p = w.Player;
            WriteMap(j, "attributes", p.Attributes, (jw, v) => { jw.WriteStartArray(); jw.WriteNumberValue(v.Ranks); jw.WriteNumberValue(v.Init); jw.WriteNumberValue(v.Xp); jw.WriteEndArray(); });
            WriteMap(j, "vitals", p.Vitals, (jw, v) => { jw.WriteStartArray(); jw.WriteNumberValue(v.Ranks); jw.WriteNumberValue(v.Init); jw.WriteNumberValue(v.Xp); jw.WriteNumberValue(v.Current); jw.WriteEndArray(); });
            WriteMap(j, "skills", p.Skills, (jw, s) =>
            {
                jw.WriteStartArray();
                jw.WriteNumberValue(s.Ranks); jw.WriteNumberValue(s.AdjustPP); jw.WriteNumberValue(s.Training); jw.WriteNumberValue(s.Xp);
                jw.WriteNumberValue(s.Init); jw.WriteNumberValue(s.Resistance); jw.WriteNumberValue(s.LastUsed);
                jw.WriteEndArray();
            });
            j.WriteStartArray("spells");
            foreach (uint s in p.Spells.OrderBy(x => x)) j.WriteNumberValue(s);
            j.WriteEndArray();
            j.WriteStartArray("enchantments");
            foreach (Enchantment e in p.Enchantments)
            {
                j.WriteStartArray();
                j.WriteNumberValue(e.SpellId); j.WriteNumberValue(e.Layer); j.WriteNumberValue(e.Category); j.WriteNumberValue(e.PowerLevel);
                j.WriteNumberValue(e.StartTime); j.WriteNumberValue(e.Duration); j.WriteNumberValue(e.CasterId); j.WriteNumberValue(e.DegradeModifier);
                j.WriteNumberValue(e.DegradeLimit); j.WriteNumberValue(e.LastDegraded); j.WriteNumberValue(e.StatModType); j.WriteNumberValue(e.StatModKey);
                j.WriteNumberValue(e.StatModValue); j.WriteNumberValue(e.SpellSetId);
                j.WriteEndArray();
            }
            j.WriteEndArray();
            WriteList(j, "mainPack", p.MainPack);
            WriteList(j, "sidePacks", p.SidePacks);
            WriteMap(j, "equipped", p.Equipped, (jw, v) => jw.WriteNumberValue(v));
            j.WriteEndObject();

            j.WriteStartArray("objects");
            foreach (WorldObject o in w.Objects.Values.OrderBy(o => o.Id))
            {
                if (skip != null && skip.Contains(o.Id)) continue;
                WriteObject(j, o);
            }
            j.WriteEndArray();
            j.WriteEndObject();
        }
        return buf.WrittenSpan.ToArray();
    }

    public static string Digest(WorldState w, ISet<uint>? skip = null) => Digest(Dump(w, false, skip));

    public static string Digest(byte[] dump) => Convert.ToHexString(SHA256.HashData(dump), 0, 8).ToLowerInvariant();

    private static void WriteObject(Utf8JsonWriter j, WorldObject o)
    {
        j.WriteStartObject();
        j.WriteNumber("id", o.Id);
        j.WriteBoolean("described", o.Described);
        j.WritePropertyName("desc");
        JsonSerializer.Serialize(j, o.Desc, DescOptions);
        j.WriteNumber("container", o.ContainerId);
        j.WriteNumber("wielder", o.WielderId);
        j.WriteNumber("wieldedAt", o.WieldedLocation);
        j.WriteNumber("stack", o.StackSize);
        j.WriteNumber("value", o.Value);
        if (o.Position is { } pos) WritePosition(j, "position", pos); else j.WriteNull("position");
        j.WriteStartArray("velocity"); j.WriteNumberValue(o.Vx); j.WriteNumberValue(o.Vy); j.WriteNumberValue(o.Vz); j.WriteEndArray();
        j.WriteNumber("physicsState", o.PhysicsState);
        j.WriteNumber("stance", o.Stance);
        if (o.HealthRatio is float hr) j.WriteNumber("health", hr); else j.WriteNull("health");
        j.WriteStartArray("seq");
        j.WriteNumberValue(o.InstanceSeq); j.WriteNumberValue(o.PositionSeq); j.WriteNumberValue(o.TeleportSeq);
        j.WriteNumberValue(o.ServerControlSeq); j.WriteNumberValue(o.ForcePositionSeq);
        j.WriteEndArray();
        j.WriteBoolean("identified", o.Identified);
        WriteMap(j, "ints", o.Ints, (jw, v) => jw.WriteNumberValue(v));
        WriteMap(j, "int64s", o.Int64s, (jw, v) => jw.WriteNumberValue(v));
        WriteMap(j, "bools", o.Bools, (jw, v) => jw.WriteBooleanValue(v));
        WriteMap(j, "floats", o.Floats, (jw, v) => jw.WriteNumberValue(v));
        WriteMap(j, "strings", o.Strings, (jw, v) => jw.WriteStringValue(v));
        WriteMap(j, "dids", o.DataIds, (jw, v) => jw.WriteNumberValue(v));
        WriteMap(j, "iids", o.InstanceIds, (jw, v) => jw.WriteNumberValue(v));
        WriteList(j, "spellBook", o.SpellBook);
        j.WriteEndObject();
    }

    public static void WritePosition(Utf8JsonWriter j, string name, WorldPosition p)
    {
        j.WriteStartObject(name);
        j.WriteNumber("cell", p.Cell);
        j.WriteNumber("x", p.X); j.WriteNumber("y", p.Y); j.WriteNumber("z", p.Z);
        j.WriteNumber("qw", p.Qw); j.WriteNumber("qx", p.Qx); j.WriteNumber("qy", p.Qy); j.WriteNumber("qz", p.Qz);
        j.WriteEndObject();
    }

    private static void WriteList(Utf8JsonWriter j, string name, IEnumerable<uint> list)
    {
        j.WriteStartArray(name);
        foreach (uint v in list) j.WriteNumberValue(v);
        j.WriteEndArray();
    }

    private static void WriteMap<T>(Utf8JsonWriter j, string name, IReadOnlyDictionary<uint, T> map, Action<Utf8JsonWriter, T> value)
    {
        j.WriteStartObject(name);
        foreach (var kv in map.OrderBy(kv => kv.Key))
        {
            j.WritePropertyName(kv.Key.ToString(System.Globalization.CultureInfo.InvariantCulture));
            value(j, kv.Value);
        }
        j.WriteEndObject();
    }
}
