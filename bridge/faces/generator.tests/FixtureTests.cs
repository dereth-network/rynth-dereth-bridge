// The generator over a small engine tree: what it carries, copies, carves and stubs, and that the result
// compiles with the carried files and the hand facade.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace FacesGenerator.Tests;

public sealed class FixtureTests
{
    private static readonly Dictionary<string, string> Tree = new()
    {
        ["ImGui/Panels/DemoFace.cs"] = """
            using Engine.Compatibility;
            using Engine.Data;
            namespace Engine.Panels;
            internal sealed class DemoFace : IPanel
            {
                public static void Register() => PanelHost.Register("Demo", new Spec(300), () => new DemoFace());
                public void Draw()
                {
                    Kit.Line(Hub.Demo.Text + Hub.Cached);
                    if (Hooks.TryGetPose(out int x, out float y)) Kit.Line(x + "," + y);
                    Kit.Line(Hooks.Echo("echo") + Mode.B);
                    Kit.Line(Split.Kept + new Info(1).X + Hooks.Label.ToString());
                }
            }
            """,
        ["ImGui/Split.cs"] = """
            namespace Engine.Panels;
            internal sealed partial class Split { public static int Kept => Helper(); }
            """,
        ["ImGui/SplitRest.cs"] = """
            namespace Engine.Panels;
            internal sealed partial class Split : System.IDisposable
            {
                private static int Helper() => 1;
                private static int Unused() => 2;
                public void Dispose() { }
            }
            """,
        ["ImGui/Kit.cs"] = """
            namespace Engine.Panels;
            internal static class Kit { public static void Line(string s) { } }
            """,
        ["UI/Data/DemoData.cs"] = """
            namespace Engine.Data;
            internal sealed class DemoSource { public string Text => "demo"; }
            """,
        ["UI/Data/OtherData.cs"] = """
            namespace Engine.Data;
            internal sealed class OtherSource { public void Huge() { } }
            """,
        ["UI/Data/Hub.cs"] = """
            using System;
            namespace Engine.Data;
            internal static class Hub
            {
                public static readonly DemoSource Demo = new();
                public static readonly OtherSource Other = new();
                public static int Cached;
                private static int _unusedCache;
                public static event Action? Unloaded;
                static Hub()
                {
                    Register(Demo);
                    Register(Other);
                    Console.WriteLine("hub");
                    Unloaded += () => { Cached = 0; _unusedCache = 0; };
                }
                private static void Register(object source) { }
            }
            """,
        ["ImGui/PanelHost.cs"] = """
            using System;
            using Engine.Data;
            namespace Engine.Panels;
            internal interface IPanel { void Draw(); }
            internal sealed record Spec(int Width, Corner Corner = Corner.None);
            internal enum Corner { None, Top }
            internal sealed class LonelyFace { public string Name => "lonely"; }
            internal static class PanelHost
            {
                public static void Register(string title, Spec spec, Func<IPanel> factory) => new OtherSource().Huge();
            }
            """,
        ["Compatibility/Hooks.cs"] = """
            using System.Net.Http;
            using System.Text;
            namespace Engine.Compatibility;
            internal static class Hooks
            {
                public static bool TryGetPose(out int x, out float y) { x = 1; y = 2; return true; }
                public static T Echo<T>(T value) => value;
                public static Tag Label => new();
            }
            internal enum Mode { A, B }
            internal readonly struct Info { public readonly int X; public Info(int x) => X = x; }
            internal sealed class Tag { public override string ToString() => "tag"; }
            internal static class Net { public static HttpClient Client => new(); }
            """,
    };

    private const string Facade = """
        namespace Engine.Compatibility
        {
            internal static partial class Hooks
            {
                public static bool TryGetPose(out int x, out float y) { x = 0; y = 0; return false; }
            }
        }
        """;

    private const string Manifest = """
        carry = ["ImGui/", "UI/"]
        cut = ["UI/Data/Hub.cs", "ImGui/PanelHost.cs", "ImGui/SplitRest.cs"]
        carve = ["Engine.Data.Hub", "Engine.Panels.Split"]
        copy = ["Engine.Panels.LonelyFace"]
        [[rewrite]]
        file = "ImGui/Kit.cs"
        before = "public static void Line(string s) { }"
        after = "public static void Line(string s) { Lines++; } public static int Lines;"
        [faces.demo]
        seeds = ["ImGui/Panels/Demo*.cs"]
        """;

    private sealed class Run : IDisposable
    {
        public readonly string Root = Directory.CreateTempSubdirectory("faces-fixture-").FullName;
        public readonly Closure Closure;
        public readonly Emitter Emitter;
        public readonly Manifest Manifest;
        public readonly string Gen;

        public Run()
        {
            foreach (var (rel, text) in Tree)
            {
                string path = Path.Combine(Root, "engine", rel);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            string facade = Path.Combine(Root, "facade", "Hooks.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(facade)!);
            File.WriteAllText(facade, Facade);
            string engine = Path.Combine(Root, "engine");
            var files = Tree.Keys.Select(k => Path.Combine(engine, k)).ToArray();
            var comp = Engine.Compile(files, Refs());
            Manifest = FacesGenerator.Manifest.Parse(Manifest_);
            var hand = HandFacade.Read(new[] { facade });
            Closure = new Closure(comp, Manifest, engine, hand.Types.Keys.ToHashSet());
            Closure.Run(new[] { Path.Combine(engine, "ImGui/Panels/DemoFace.cs") });
            Emitter = new Emitter(Closure, hand, comp);
            Gen = Path.Combine(Root, "gen");
            Emitter.Write(Gen, Manifest.Rewrites);
        }

        private static string Manifest_ => FixtureTests.Manifest;

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    internal static string[] Refs() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);

    [Fact]
    public void The_face_and_its_kit_are_carried_and_the_source_it_never_reaches_is_not()
    {
        using var r = new Run();
        var carried = r.Closure.Carried.Select(r.Closure.Rel).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "ImGui/Kit.cs", "ImGui/Panels/DemoFace.cs", "ImGui/Split.cs", "UI/Data/DemoData.cs" }, carried);
    }

    [Fact]
    public void Each_carried_file_names_the_file_and_the_symbol_that_carried_it_back_to_a_seed()
    {
        using var r = new Run();
        Assert.Equal(("ImGui/Panels/DemoFace.cs", "Engine.Data.DemoSource.Text"), r.Closure.CarriedBecause["UI/Data/DemoData.cs"]);
        Assert.Equal("ImGui/Panels/DemoFace.cs", r.Closure.CarriedBecause["ImGui/Kit.cs"].From);
        Assert.False(r.Closure.CarriedBecause.ContainsKey("ImGui/Panels/DemoFace.cs"));
    }

    [Fact]
    public void Pure_declarations_across_the_cut_and_enums_outside_are_copied_whole()
    {
        using var r = new Run();
        var copied = r.Closure.Copied.Select(t => t.ToDisplayString()).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "Engine.Compatibility.Info", "Engine.Compatibility.Mode", "Engine.Panels.Corner", "Engine.Panels.IPanel", "Engine.Panels.LonelyFace", "Engine.Panels.Spec" }, copied);
    }

    [Fact]
    public void A_class_listed_in_copy_is_copied_though_nothing_carried_names_it_and_an_unknown_one_is_an_error()
    {
        using var r = new Run();
        Assert.True(File.Exists(Path.Combine(r.Gen, "Copied.Engine.Panels.LonelyFace.g.cs")));
        var manifest = FacesGenerator.Manifest.Parse(Manifest.Replace("Engine.Panels.LonelyFace", "Engine.Panels.Nowhere"));
        var comp = r.Closure.Compilation;
        var closure = new Closure(comp, manifest, Path.Combine(r.Root, "engine"), new HashSet<string>());
        Assert.Throws<InvalidOperationException>(() => closure.Run(new[] { Path.Combine(r.Root, "engine", "ImGui/Panels/DemoFace.cs") }));
    }

    [Fact]
    public void A_partial_type_split_by_a_cut_carries_its_carried_file_and_carves_what_it_uses_from_the_cut_one()
    {
        using var r = new Run();
        string carved = File.ReadAllText(Path.Combine(r.Gen, "Carved.Engine.Panels.Split.g.cs"));
        Assert.Contains("private static int Helper() => 1;", carved);
        Assert.DoesNotContain("Unused", carved);
        // Its interfaces go with the members that would implement them.
        Assert.DoesNotContain("IDisposable", carved);
    }

    [Fact]
    public void A_stub_of_an_overriding_member_overrides()
    {
        using var r = new Run();
        string stubs = File.ReadAllText(Path.Combine(r.Gen, "Stubs.g.cs"));
        Assert.Contains("public override string ToString()", stubs);
    }

    [Fact]
    public void A_seed_pattern_never_brings_in_a_file_the_manifest_cuts()
    {
        var manifest = FacesGenerator.Manifest.Parse("""
            cut = ["ImGui/Panels/DemoRelay.cs"]
            [faces.demo]
            seeds = ["ImGui/Panels/Demo*.cs"]
            """);
        var files = new[] { "/e/ImGui/Panels/DemoFace.cs", "/e/ImGui/Panels/DemoRelay.cs", "/e/ImGui/Kit.cs" };
        Assert.Equal(new[] { "/e/ImGui/Panels/DemoFace.cs" }, manifest.SeedFiles(files, p => p["/e/".Length..]));
    }

    [Fact]
    public void A_copy_keeps_only_the_usings_its_declaration_uses()
    {
        using var r = new Run();
        string copy = File.ReadAllText(Path.Combine(r.Gen, "Copied.Engine.Compatibility.Mode.g.cs"));
        Assert.DoesNotContain("System.Net.Http", copy);
        Assert.DoesNotContain("using System.Text;", copy);
        Assert.Contains("enum Mode", copy);
    }

    [Fact]
    public void A_carved_aggregator_keeps_the_face_s_member_and_only_the_statements_that_use_kept_members()
    {
        using var r = new Run();
        string carved = File.ReadAllText(Path.Combine(r.Gen, "Carved.Engine.Data.Hub.g.cs"));
        Assert.Contains("public static readonly DemoSource Demo = new();", carved);
        Assert.Contains("Register(Demo);", carved);
        Assert.DoesNotContain("Other", carved);
        Assert.DoesNotContain("Console.WriteLine", carved);
    }

    [Fact]
    public void A_carved_reset_of_cached_state_stays_whole_with_the_plain_fields_it_also_clears()
    {
        using var r = new Run();
        string carved = File.ReadAllText(Path.Combine(r.Gen, "Carved.Engine.Data.Hub.g.cs"));
        Assert.Contains("Unloaded += () => { Cached = 0; _unusedCache = 0; };", carved);
        Assert.Contains("private static int _unusedCache;", carved);
    }

    [Fact]
    public void Each_boundary_member_is_answered_by_hand_or_by_a_stub_of_the_same_signature()
    {
        using var r = new Run();
        string boundary = r.Emitter.BoundaryList();
        Assert.Contains("Engine.Compatibility.Hooks\tHooks.TryGetPose(out int, out float)\thand", boundary);
        Assert.Contains("Engine.Compatibility.Hooks\tHooks.Echo<T>(T)\tstub", boundary);
        Assert.Contains("Engine.Panels.PanelHost\tPanelHost.Register(string, Spec, Func<IPanel>)\tstub", boundary);
        string stubs = File.ReadAllText(Path.Combine(r.Gen, "Stubs.g.cs"));
        Assert.Contains("public static T Echo<T>(T @value)", stubs);
        Assert.DoesNotContain("TryGetPose", stubs);
    }

    [Fact]
    public void The_carried_files_the_generated_code_and_the_facade_compile_together()
    {
        using var r = new Run();
        var sources = File.ReadAllText(Path.Combine(r.Gen, "carried.props"))
            .Split('"').Where(s => s.EndsWith(".cs", StringComparison.Ordinal) && File.Exists(s))
            .Concat(Directory.GetFiles(r.Gen, "*.g.cs"))
            .Append(Path.Combine(r.Root, "facade", "Hooks.cs"));
        var trees = sources.Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p));
        var comp = CSharpCompilation.Create("faces", trees, Refs().Select(p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    [Fact]
    public void A_rewrite_applies_to_a_copy_and_one_whose_text_is_gone_is_an_error()
    {
        using var r = new Run();
        string copy = File.ReadAllText(Path.Combine(r.Gen, "Rewritten", "ImGui", "Kit.cs"));
        Assert.Contains("Lines++", copy);
        Assert.Contains("ImGui/Kit.cs\t", r.Emitter.CarriedList(r.Manifest.Rewrites));
        Assert.Contains("\trewritten", r.Emitter.CarriedList(r.Manifest.Rewrites));
        var gone = new List<(string, string, string)> { ("ImGui/Kit.cs", "not there", "x") };
        Assert.Throws<InvalidOperationException>(() => r.Emitter.Write(Path.Combine(r.Root, "gen2"), gone));
    }
}
