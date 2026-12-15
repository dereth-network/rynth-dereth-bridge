// faces/faces.toml: what the generator carries and where it cuts.

using Tomlyn;
using Tomlyn.Model;

namespace FacesGenerator;

/// <summary>The manifest (faces/README.md).</summary>
internal sealed class Manifest
{
    /// <summary>Folders (relative to the engine's source root) followed into.</summary>
    public List<string> Carry { get; } = new();
    /// <summary>Single files carried besides the folders (RynthCore's linked shared files).</summary>
    public List<string> Also { get; } = new();
    /// <summary>Files cut at: never carried whole. Their pure declarations are copied when used.</summary>
    public List<string> Cut { get; } = new();
    /// <summary>Types (full names) carved: only the members the carried code uses are copied.</summary>
    public List<string> Carve { get; } = new();
    /// <summary>Types (full names) from a cut file copied whole, as a pure declaration is: a data source
    /// whose members the hub calls virtually, a DTO with its JSON context.</summary>
    public List<string> Copy { get; } = new();
    /// <summary>Literal source rewrites on carried files, each applied to a copy of that file only.</summary>
    public List<(string File, string Before, string After)> Rewrites { get; } = new();
    /// <summary>Each face: its name and seed globs.</summary>
    public List<(string Name, List<string> Seeds)> Faces { get; } = new();

    public static Manifest Parse(string text)
    {
        var t = Toml.ToModel(text);
        var m = new Manifest();
        static IEnumerable<string> Strings(TomlTable t, string key) =>
            t.TryGetValue(key, out var v) && v is TomlArray a ? a.Select(x => x?.ToString() ?? "") : Array.Empty<string>();
        m.Carry.AddRange(Strings(t, "carry"));
        m.Also.AddRange(Strings(t, "also"));
        m.Cut.AddRange(Strings(t, "cut"));
        m.Carve.AddRange(Strings(t, "carve"));
        m.Copy.AddRange(Strings(t, "copy"));
        if (t.TryGetValue("rewrite", out var rw) && rw is TomlTableArray rewrites)
            foreach (var r in rewrites)
                m.Rewrites.Add(((string)r["file"], (string)r["before"], (string)r["after"]));
        if (t.TryGetValue("faces", out var f) && f is TomlTable faces)
            foreach (var (name, v) in faces)
                if (v is TomlTable face)
                    m.Faces.Add((name, Strings(face, "seeds").ToList()));
        return m;
    }

    /// <summary>Whether a glob ("dir/Name*.cs") matches a relative path.</summary>
    /// <summary>The seed files among <paramref name="files"/> (engine-relative by <paramref name="rel"/>): every face's
    /// seed patterns, never a file the manifest cuts.</summary>
    public List<string> SeedFiles(IEnumerable<string> files, Func<string, string> rel) =>
        Faces.SelectMany(f => f.Seeds)
            .SelectMany(g => files.Where(p => Glob(g, rel(p)) && !Cut.Contains(rel(p))))
            .Distinct().ToList();

    public static bool Glob(string pattern, string path)
    {
        string re = "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", "[^/]*") + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(path, re);
    }
}
