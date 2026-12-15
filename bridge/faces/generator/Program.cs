// faces-generator: the faces' carried closure, boundary, carving and stubs (faces/README.md).
//
//   faces-generator --engine <RynthCore.Engine dir> --files <compile list> --refs <reference list>
//                   --manifest faces/faces.toml --facade faces/facade --gen <generated dir> --lists faces [--check]
//                   [--why <carried file>]
//
// Writes the generated sources (never committed) to --gen, and carried.txt and boundary.txt to --lists; with
// --check it writes nothing to --lists and fails when either list differs from what is there. --why prints
// the chain of uses that carries a file (engine-relative, e.g. UI/AvaloniaOverlay.cs) from a seed, and stops.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using FacesGenerator;

var opt = new Dictionary<string, string>();
bool check = false;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--check") { check = true; continue; }
    opt[args[i]] = args[++i];
}
string Need(string k) => opt.TryGetValue(k, out var v) ? v : throw new ArgumentException($"{k} is needed");

string engine = Path.GetFullPath(Need("--engine"));
var manifest = Manifest.Parse(File.ReadAllText(Need("--manifest")));
var files = Engine.Items(Need("--files"), "Compile", "FullPath");
var refs = Engine.Items(Need("--refs"), "ReferencePath", "Identity");
var hand = HandFacade.Read(Directory.Exists(Need("--facade")) ? Directory.GetFiles(Need("--facade"), "*.cs", SearchOption.AllDirectories) : Array.Empty<string>());

var comp = Engine.Compile(files, refs);
var closure = new Closure(comp, manifest, engine, hand.Types.Keys.ToHashSet(StringComparer.Ordinal));
var seeds = manifest.SeedFiles(files, closure.Rel);
if (seeds.Count == 0) { Console.Error.WriteLine("faces-generator: no seed file matched"); return 2; }
closure.Run(seeds);
if (opt.TryGetValue("--why", out var why))
{
    if (!closure.Carried.Any(p => closure.Rel(p) == why)) { Console.WriteLine($"{why}: not carried"); return 1; }
    for (string f = why; closure.CarriedBecause.TryGetValue(f, out var r); f = r.From)
        Console.WriteLine($"{f}  <-  {r.From}  ({r.Symbol})");
    return 0;
}
// A carried file that keeps something under a user or data folder must have it rewritten (to FacesData.Folder), so
// the faces never write into a player's own RynthCore settings or a test's user folders.
var unrouted = closure.Carried.Select(closure.Rel)
    .Where(f =>
    {
        // The file as carried, after its rewrites: no user or data folder of its own may be left.
        string text = File.ReadAllText(Path.Combine(engine, f));
        foreach (var r in manifest.Rewrites.Where(r => r.File == f)) text = text.Replace(r.Before, r.After);
        return System.Text.RegularExpressions.Regex.IsMatch(text,
            @"(?<!FacesData\.Folder\()Environment\.GetFolderPath\(Environment\.SpecialFolder\.(LocalApplicationData|ApplicationData|CommonApplicationData|MyDocuments|Personal|UserProfile)\b");
    })
    .ToList();
// Nor may it call ImGui's number fields with EnterReturnsTrue, which ImGui asserts against there (RynthCore's
// own cimgui doesn't assert): a rewrite to FacesImGui keeps the behavior without the assert.
var asserting = closure.Carried.Select(closure.Rel)
    .Where(f =>
    {
        string text = File.ReadAllText(Path.Combine(engine, f));
        foreach (var r in manifest.Rewrites.Where(r => r.File == f)) text = text.Replace(r.Before, r.After);
        return System.Text.RegularExpressions.Regex.IsMatch(text, @"ImGui\.Input(Int|Float|Double|Scalar)\w*\([^;]*EnterReturnsTrue");
    })
    .ToList();
foreach (string f in asserting) Console.Error.WriteLine($"faces-generator: {f} calls a number field with EnterReturnsTrue: give it a [[rewrite]] to FacesImGui");
if (asserting.Count > 0) return 4;
foreach (string f in unrouted) Console.Error.WriteLine($"faces-generator: {f} names a user or data folder: give it a [[rewrite]] to FacesData.Folder");
if (unrouted.Count > 0) return 3;

var emitter = new Emitter(closure, hand, comp);
emitter.Write(Path.GetFullPath(Need("--gen")), manifest.Rewrites);
string carried = emitter.CarriedList(manifest.Rewrites), boundary = emitter.BoundaryList();
Console.WriteLine($"faces-generator: {closure.Carried.Count} files carried, {closure.Copied.Count} declarations copied, " +
                  $"{closure.Carved.Sum(c => c.Value.Count)} members carved, {closure.Boundary.Count} boundary types " +
                  $"({closure.Boundary.Sum(b => b.Value.Count)} members)");

string lists = Need("--lists");
int status = 0;
// The lists are spelled with LF on every system (AppendLine writes CRLF on Windows).
foreach (var (name, built) in new[] { ("carried.txt", carried), ("boundary.txt", boundary) })
{
    string text = built.Replace("\r\n", "\n");
    string path = Path.Combine(lists, name);
    if (!check) { File.WriteAllText(path, text); continue; }
    string was = File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : "";
    if (was == text) continue;
    status = 1;
    var before = was.Split('\n').ToHashSet();
    var after = text.Split('\n').ToHashSet();
    Console.WriteLine($"faces-generator: {name} changed:");
    foreach (var l in before.Except(after).Where(l => l.Length > 0)) Console.WriteLine("  - " + l);
    foreach (var l in after.Except(before).Where(l => l.Length > 0)) Console.WriteLine("  + " + l);
}
return status;

namespace FacesGenerator
{
    internal static class Engine
    {
        /// <summary>
        /// An item list: MSBuild's -getItem JSON ({"Items": {kind: [{field: …}]}}), or one path a line.
        /// </summary>
        public static string[] Items(string path, string kind, string field)
        {
            string text = File.ReadAllText(path);
            int brace = text.IndexOf('{');
            if (brace < 0) return text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            using var doc = System.Text.Json.JsonDocument.Parse(text[brace..]);
            return doc.RootElement.GetProperty("Items").GetProperty(kind).EnumerateArray()
                .Select(i => i.GetProperty(field).GetString()!).ToArray();
        }

        /// <summary>The engine's sources compiled as the engine is (the defines MSBuild adds at build time).</summary>
        public static CSharpCompilation Compile(IEnumerable<string> files, IEnumerable<string> refs)
        {
            var symbols = new[] { "TRACE", "DEBUG", "NET", "NET10_0", "NET10_0_OR_GREATER", "NET9_0_OR_GREATER", "NET8_0_OR_GREATER",
                "NET7_0_OR_GREATER", "NET6_0_OR_GREATER", "NET5_0_OR_GREATER", "NETCOREAPP", "WINDOWS" };
            var parse = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: symbols);
            var trees = files.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), parse, path: f));
            return CSharpCompilation.Create("engine", trees, refs.Select(r => MetadataReference.CreateFromFile(r)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
        }
    }
}
