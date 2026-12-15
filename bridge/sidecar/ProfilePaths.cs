// ============================================================================
//  rynth-sidecar - ProfilePaths.cs
//  RynthAi's settings profiles (RynthSuite\RynthAi\SettingsProfiles\<server>\<character>\<profile>.json)
//  name the files they use by full path: CurrentNavPath, CurrentLootPath, CurrentMetaPath and
//  CurrentBuffProfilePath (LegacyUiSettings; RynthAi loads them at login, and saves a meta's edits
//  back to its path). A profile imported from the player's Rynth names the player's originals in
//  the Rynth install's suite folder, so RynthAi here would read them, and might write them.
//
//  So before the plugins load, every string in those profiles that is a full path into the real
//  suite folder is pointed at the same file in the data folder's suite, wherever that copy exists
//  (the launcher's Import made it). A path with no copy is left as it is, and said. Only the data
//  folder's profiles are written, each through a temporary file; nothing in the real suite is
//  opened for writing.
// ============================================================================

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RynthSidecar;

public static class ProfilePaths
{
    /// <summary>What one pass did: profiles rewritten, paths pointed at copies, paths left naming an original.</summary>
    public readonly record struct Result(int Profiles, int Pointed, IReadOnlyList<string> NoCopy);

    /// <summary>
    /// Points the profiles under <paramref name="dataSuite"/>'s RynthAi\SettingsProfiles away from
    /// <paramref name="realSuites"/> to their copies in <paramref name="dataSuite"/>.
    /// </summary>
    public static Result PointAtCopies(string dataSuite, IEnumerable<string?> realSuites)
    {
        string data = Path.GetFullPath(dataSuite).TrimEnd('\\', '/');
        var reals = realSuites.OfType<string>().Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => Path.GetFullPath(r).TrimEnd('\\', '/'))
            .Where(r => !SameOrUnder(data, r) && !SameOrUnder(r, data))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string profiles = Path.Combine(data, "RynthAi", "SettingsProfiles");
        int rewritten = 0, pointed = 0;
        var noCopy = new List<string>();
        if (reals.Count == 0 || !Directory.Exists(profiles)) return new Result(0, 0, noCopy);
        foreach (string file in Directory.EnumerateFiles(profiles, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetFileName(file);
            if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                && !(name.Contains(".json.", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)))
                continue;
            JsonNode? root;
            try { root = JsonNode.Parse(File.ReadAllText(file), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
            catch (Exception) { continue; }
            if (root == null) continue;
            int here = 0;
            Walk(root, s =>
            {
                string? copy = CopyOf(s, data, reals, out bool intoReal);
                if (copy != null) { here++; return copy; }
                if (intoReal && !noCopy.Contains(s, StringComparer.OrdinalIgnoreCase)) noCopy.Add(s);
                return null;
            });
            if (here == 0) continue;
            string full = Path.GetFullPath(file);
            if (reals.Any(r => SameOrUnder(full, r))) continue; // never a file of the real suite's
            string tmp = full + ".bridge.tmp";
            File.WriteAllText(tmp, root.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            File.Move(tmp, full, overwrite: true);
            rewritten++;
            pointed += here;
        }
        return new Result(rewritten, pointed, noCopy);
    }

    /// <summary>The data folder's copy of <paramref name="value"/>, a full path into one of the real suites, when it exists.</summary>
    internal static string? CopyOf(string value, string data, IReadOnlyList<string> reals, out bool intoReal)
    {
        intoReal = false;
        string s = value.Trim().Trim('"');
        if (s.Length < 4 || !Path.IsPathFullyQualified(s)) return null;
        string full;
        try { full = Path.GetFullPath(s); }
        catch (Exception) { return null; }
        foreach (string real in reals)
        {
            if (!SameOrUnder(full, real) || full.Length == real.Length) continue;
            intoReal = true;
            string copy = Path.Combine(data, full[(real.Length + 1)..]);
            return File.Exists(copy) ? copy : null;
        }
        return null;
    }

    private static bool SameOrUnder(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Every string value under <paramref name="node"/>, replaced by what <paramref name="map"/> answers (null: kept).</summary>
    private static void Walk(JsonNode node, Func<string, string?> map)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (string key in o.Select(p => p.Key).ToList())
                {
                    JsonNode? child = o[key];
                    if (child is JsonValue v && v.TryGetValue(out string? s) && s != null)
                    {
                        if (map(s) is string to) o[key] = to;
                    }
                    else if (child != null) Walk(child, map);
                }
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++)
                {
                    JsonNode? child = a[i];
                    if (child is JsonValue v && v.TryGetValue(out string? s) && s != null)
                    {
                        if (map(s) is string to) a[i] = to;
                    }
                    else if (child != null) Walk(child, map);
                }
                break;
        }
    }
}
