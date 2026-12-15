// ============================================================================
//  rynth-sidecar - Compare.cs
//    compare digests <recording> <digests.tsv>   each recorded tick's world digest against the
//                                                 mirror's for the same frame
//    compare dumps <a.json> <b.json>              two world dumps, section by section and object
//                                                 by object
//  Exit 0 when they agree, 1 when they don't.
// ============================================================================

using System.Text.Json;

namespace RynthSidecar;

public static class Compare
{
    public static int Digests(string recording, string digestsPath)
    {
        var (_, frames) = RecordingReader.Read(recording);
        var mirror = new Dictionary<long, string>();
        foreach (string line in File.ReadLines(digestsPath))
        {
            string[] parts = line.Split('\t');
            if (parts.Length == 2 && long.TryParse(parts[0], out long n)) mirror[n] = parts[1];
        }
        long compared = 0, same = 0, missing = 0;
        var firstDiffs = new List<string>();
        foreach (RecordedFrame f in frames)
        {
            if (f.Digest == null) continue;
            if (!mirror.TryGetValue(f.N, out string? d)) { missing++; continue; }
            compared++;
            if (d == f.Digest) same++;
            else if (firstDiffs.Count < 10) firstDiffs.Add($"  frame {f.N}: recorded {f.Digest}, mirror {d}");
        }
        var forgets = frames.SelectMany(f => f.Requests.Where(r => r.Op == "Forget").Select(r => $"frame {f.N} {r.ArgsJson}")).ToList();
        Console.WriteLine($"frames recorded {frames.Count}; with a digest {frames.Count(f => f.Digest != null)}; mirror digests {mirror.Count}");
        Console.WriteLine($"compared {compared}: identical {same}, different {compared - same}; recorded digests the mirror has no frame for: {missing}");
        foreach (string s in firstDiffs) Console.WriteLine(s);
        Console.WriteLine($"objects the recorded run's plugins dropped from the world model (Forget): {forgets.Count}");
        foreach (string s in forgets.Take(20)) Console.WriteLine("  " + s);
        return compared > 0 && same == compared && missing == 0 ? 0 : 1;
    }

    public static int Dumps(string aPath, string bPath)
    {
        using JsonDocument a = JsonDocument.Parse(File.ReadAllBytes(aPath));
        using JsonDocument b = JsonDocument.Parse(File.ReadAllBytes(bPath));
        int differences = 0;
        void Diff(string what) { differences++; if (differences <= 40) Console.WriteLine("  " + what); }

        foreach (string key in new[] { "playerId", "described", "runRate", "openContainer" })
            if (Text(a.RootElement, key) != Text(b.RootElement, key)) Diff($"{key}: {Text(a.RootElement, key)} / {Text(b.RootElement, key)}");

        JsonElement pa = a.RootElement.GetProperty("player"), pb = b.RootElement.GetProperty("player");
        foreach (JsonProperty p in pa.EnumerateObject())
            if (p.Value.GetRawText() != pb.GetProperty(p.Name).GetRawText()) Diff($"player.{p.Name} differs");

        var oa = a.RootElement.GetProperty("objects").EnumerateArray().ToDictionary(o => o.GetProperty("id").GetUInt32());
        var ob = b.RootElement.GetProperty("objects").EnumerateArray().ToDictionary(o => o.GetProperty("id").GetUInt32());
        foreach (uint id in oa.Keys.Except(ob.Keys).Order()) Diff($"object 0x{id:X8} ({Name(oa[id])}) only in the first");
        foreach (uint id in ob.Keys.Except(oa.Keys).Order()) Diff($"object 0x{id:X8} ({Name(ob[id])}) only in the second");
        foreach (uint id in oa.Keys.Intersect(ob.Keys).Order())
        {
            JsonElement x = oa[id], y = ob[id];
            if (x.GetRawText() == y.GetRawText()) continue;
            var fields = x.EnumerateObject().Where(p => p.Value.GetRawText() != y.GetProperty(p.Name).GetRawText()).Select(p => p.Name);
            Diff($"object 0x{id:X8} ({Name(x)}): {string.Join(", ", fields)}");
        }

        int enchantments = pa.GetProperty("enchantments").GetArrayLength();
        int pack = pa.GetProperty("mainPack").GetArrayLength() + pa.GetProperty("sidePacks").GetArrayLength();
        Console.WriteLine($"first: {oa.Count} objects, {enchantments} enchantments, {pack} pack entries, {pa.GetProperty("equipped").EnumerateObject().Count()} worn; " +
                          $"second: {ob.Count} objects");
        Console.WriteLine(differences == 0 ? "identical" : $"{differences} differences");
        return differences == 0 ? 0 : 1;
    }

    private static string Text(JsonElement e, string key) => e.TryGetProperty(key, out JsonElement v) ? v.GetRawText() : "(none)";
    private static string Name(JsonElement o) => o.GetProperty("desc").TryGetProperty("Name", out JsonElement n) ? n.GetString() ?? "" : "";
}
