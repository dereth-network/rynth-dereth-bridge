// The carried closure and its boundary, over a Roslyn compilation of the engine.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace FacesGenerator;

/// <summary>
/// From the faces' seed files, every source file whose types the carried code uses, inside the carried
/// folders and not cut. Across the cut: a pure declaration (enum, interface, delegate, record, struct) is
/// copied whole and walked as carried code; a type the manifest carves has the members the carried code
/// uses copied; anything else is boundary, with the members used, for a hand facade or a stub. An enum or
/// delegate from outside the carried folders is copied too (its values and shape matter).
/// </summary>
internal sealed class Closure
{
    private readonly CSharpCompilation _comp;
    private readonly Manifest _manifest;
    private readonly string _root;
    private readonly ISet<string> _handTypes;
    private readonly Queue<(SyntaxTree Tree, SyntaxNode Node)> _queue = new();

    /// <summary>Carried files, by full path.</summary>
    public SortedSet<string> Carried { get; } = new(StringComparer.Ordinal);
    /// <summary>Types copied whole.</summary>
    public HashSet<INamedTypeSymbol> Copied { get; } = new(SymbolEqualityComparer.Default);
    /// <summary>Carved types and the members kept.</summary>
    public Dictionary<INamedTypeSymbol, HashSet<ISymbol>> Carved { get; } = new(SymbolEqualityComparer.Default);
    /// <summary>Boundary types and the members used (a type used only as a type has none).</summary>
    public Dictionary<INamedTypeSymbol, HashSet<ISymbol>> Boundary { get; } = new(SymbolEqualityComparer.Default);
    /// <summary>For each carried file but the seeds: the file that first used it, and the symbol it used.</summary>
    public Dictionary<string, (string From, string Symbol)> CarriedBecause { get; } = new(StringComparer.Ordinal);
    /// <summary>For each boundary or carved member, the carried files that use it.</summary>
    public Dictionary<ISymbol, SortedSet<string>> UsedBy { get; } = new(SymbolEqualityComparer.Default);

    public Closure(CSharpCompilation comp, Manifest manifest, string engineRoot, ISet<string> handTypes)
    {
        _comp = comp;
        _manifest = manifest;
        _root = engineRoot.TrimEnd('/') + "/";
        _handTypes = handTypes;
    }

    /// <summary>The engine's compilation the closure walks.</summary>
    public CSharpCompilation Compilation => _comp;


    /// <summary>A path relative to the engine, spelled with '/' on every system, as the manifest and the lists are.</summary>
    public string Rel(string path) =>
        (path.StartsWith(_root, StringComparison.Ordinal) ? path[_root.Length..] : Path.GetRelativePath(_root, path)).Replace('\\', '/');

    private bool CarryEligible(string path)
    {
        string r = Rel(path);
        if (_manifest.Cut.Contains(r)) return false;
        return _manifest.Also.Contains(r) || _manifest.Carry.Any(c => r.StartsWith(c, StringComparison.Ordinal));
    }

    private bool IsCut(string path) => _manifest.Cut.Contains(Rel(path));

    private static bool IsPureDeclaration(INamedTypeSymbol t) =>
        t.TypeKind is TypeKind.Enum or TypeKind.Interface or TypeKind.Delegate or TypeKind.Struct || t.IsRecord
        // A source-generated JSON context is its attributes: the generator writes the rest.
        || t.BaseType?.ToDisplayString() == "System.Text.Json.Serialization.JsonSerializerContext";

    /// <summary>What is copied from outside the carried folders: enums, delegates, structs and records, whose values
    /// and shape matter (a stub of one would lose them).</summary>
    private static bool IsValueShape(INamedTypeSymbol t) =>
        t.TypeKind is TypeKind.Enum or TypeKind.Delegate or TypeKind.Struct || t.IsRecord;

    public void Run(IEnumerable<string> seeds)
    {
        foreach (var s in seeds) AddFile(s);
        // A class listed in copy is a root too: a face copied from a cut file needs nothing to name it.
        foreach (string name in _manifest.Copy)
        {
            var type = _comp.GetSymbolsWithName(name[(name.LastIndexOf('.') + 1)..], SymbolFilter.Type)
                .OfType<INamedTypeSymbol>().FirstOrDefault(t => t.ToDisplayString() == name)
                ?? throw new InvalidOperationException($"copy: no type {name} in the engine");
            if (Copied.Add(type))
                foreach (var r in type.DeclaringSyntaxReferences) _queue.Enqueue((r.SyntaxTree, r.GetSyntax()));
        }
        while (_queue.Count > 0)
        {
            var (tree, node) = _queue.Dequeue();
            Walk(tree, node);
        }
        CloseSignatures();
    }

    private void AddFile(string path, string? from = null, ISymbol? because = null)
    {
        if (!Carried.Add(path)) return;
        if (from != null) CarriedBecause[Rel(path)] = (from, because?.ToDisplayString() ?? "");
        var tree = _comp.SyntaxTrees.Single(t => t.FilePath == path);
        _queue.Enqueue((tree, tree.GetRoot()));
    }

    private void Walk(SyntaxTree tree, SyntaxNode root)
    {
        var model = _comp.GetSemanticModel(tree);
        string user = Rel(tree.FilePath);
        foreach (var node in root.DescendantNodesAndSelf())
        {
            if (node is not (IdentifierNameSyntax or GenericNameSyntax or ObjectCreationExpressionSyntax or ImplicitObjectCreationExpressionSyntax
                or QualifiedNameSyntax or MemberAccessExpressionSyntax or BaseTypeSyntax)) continue;
            var info = model.GetSymbolInfo(node is BaseTypeSyntax b ? b.Type : node);
            ISymbol? sym = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
            if (sym == null) continue;
            if (sym is IAliasSymbol alias) sym = alias.Target;
            if (sym is INamespaceSymbol or ILocalSymbol or IParameterSymbol or ITypeParameterSymbol or IRangeVariableSymbol or ILabelSymbol) continue;
            Use(sym, user);
        }
    }

    /// <summary>The source type that owns a symbol (a member's containing type, or the type itself).</summary>
    private static INamedTypeSymbol? Owner(ISymbol sym)
    {
        sym = sym.OriginalDefinition;
        if (sym is IMethodSymbol { ReducedFrom: { } reduced }) sym = reduced;
        if (sym is IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove } acc
            && acc.AssociatedSymbol != null) sym = acc.AssociatedSymbol;
        return sym as INamedTypeSymbol ?? sym.ContainingType?.OriginalDefinition;
    }

    private static bool InSource(INamedTypeSymbol t) => t.Locations.Any(l => l.IsInSource);

    private void Use(ISymbol sym, string user)
    {
        var type = Owner(sym);
        if (type == null) return;
        if (type is { IsGenericType: true }) type = type.OriginalDefinition;
        if (!InSource(type)) return; // the framework or a package
        ISymbol member = sym is INamedTypeSymbol ? type : MemberOf(sym);
        var files = type.Locations.Where(l => l.IsInSource).Select(l => l.SourceTree!.FilePath).Distinct().ToList();

        // A nested type is carried with its container's files.
        if (files.All(CarryEligible))
        {
            foreach (var f in files) AddFile(f, user, sym);
            return;
        }
        string full = type.ToDisplayString();
        // A partial type split over carried and cut files: its carried files come, and a member declared in a
        // cut file is carved when the type is listed in carve, else boundary (a hand member or a stub in a
        // partial shell beside them).
        if (files.Any(CarryEligible) && !_manifest.Copy.Contains(full))
        {
            foreach (var f in files.Where(CarryEligible)) AddFile(f, user, sym);
            if (member is INamedTypeSymbol) return;
            var at = member.Locations.Where(l => l.IsInSource).Select(l => l.SourceTree!.FilePath).ToList();
            if (at.Count > 0 && at.All(CarryEligible)) return;
            if (_manifest.Carve.Contains(full))
            {
                if (!Carved.TryGetValue(type, out var carved)) Carved[type] = carved = new(SymbolEqualityComparer.Default);
                if (carved.Add(member))
                    foreach (var r in member.DeclaringSyntaxReferences) _queue.Enqueue((r.SyntaxTree, r.GetSyntax()));
                Note(member, user);
                return;
            }
            if (!Boundary.TryGetValue(type, out var split)) Boundary[type] = split = new(SymbolEqualityComparer.Default);
            split.Add(member);
            Note(member, user);
            return;
        }
        if (_manifest.Copy.Contains(full))
        {
            if (Copied.Add(type))
                foreach (var r in type.DeclaringSyntaxReferences) _queue.Enqueue((r.SyntaxTree, r.GetSyntax()));
            return;
        }
        if (_manifest.Carve.Contains(full))
        {
            if (!Carved.TryGetValue(type, out var kept)) Carved[type] = kept = new(SymbolEqualityComparer.Default);
            if (member is not INamedTypeSymbol && kept.Add(member))
                foreach (var r in member.DeclaringSyntaxReferences) _queue.Enqueue((r.SyntaxTree, r.GetSyntax()));
            Note(member, user);
            return;
        }
        bool fromCut = files.Any(IsCut);
        bool outside = !fromCut;
        if (!_handTypes.Contains(full) && (fromCut && IsPureDeclaration(type) || outside && IsValueShape(type)))
        {
            if (Copied.Add(type))
                foreach (var r in type.DeclaringSyntaxReferences) _queue.Enqueue((r.SyntaxTree, r.GetSyntax()));
            return;
        }
        if (!Boundary.TryGetValue(type, out var used)) Boundary[type] = used = new(SymbolEqualityComparer.Default);
        if (member is not INamedTypeSymbol) used.Add(member);
        Note(member, user);
    }

    private static ISymbol MemberOf(ISymbol sym)
    {
        sym = sym.OriginalDefinition;
        if (sym is IMethodSymbol { ReducedFrom: { } reduced }) return reduced.OriginalDefinition;
        if (sym is IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove } acc
            && acc.AssociatedSymbol != null) return acc.AssociatedSymbol.OriginalDefinition;
        return sym;
    }

    private void Note(ISymbol member, string user)
    {
        if (!UsedBy.TryGetValue(member, out var users)) UsedBy[member] = users = new(StringComparer.Ordinal);
        users.Add(user);
    }

    /// <summary>The types a stub's signatures name must exist too: copied (enums, delegates) or stubbed.</summary>
    private void CloseSignatures()
    {
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var (type, members) in Boundary.ToList())
            {
                var named = new List<ITypeSymbol>();
                if (type.BaseType != null) named.Add(type.BaseType);
                foreach (var m in members)
                    switch (m)
                    {
                        case IMethodSymbol ms: named.Add(ms.ReturnType); named.AddRange(ms.Parameters.Select(p => p.Type)); break;
                        case IPropertySymbol ps: named.Add(ps.Type); named.AddRange(ps.Parameters.Select(p => p.Type)); break;
                        case IFieldSymbol fs: named.Add(fs.Type); break;
                        case IEventSymbol es: named.Add(es.Type); break;
                    }
                foreach (var t in named.SelectMany(Flatten))
                {
                    if (t is not INamedTypeSymbol nt || !InSource(nt.OriginalDefinition)) continue;
                    var od = nt.OriginalDefinition;
                    var files = od.Locations.Where(l => l.IsInSource).Select(l => l.SourceTree!.FilePath).ToList();
                    if (files.All(CarryEligible) && files.All(Carried.Contains)) continue;
                    if (Copied.Contains(od) || Carved.ContainsKey(od) || Boundary.ContainsKey(od)) continue;
                    if (files.All(CarryEligible)) { foreach (var f in files) AddFile(f, Rel(type.Locations.First(l => l.IsInSource).SourceTree!.FilePath), od); grew = true; continue; }
                    if (!_handTypes.Contains(od.ToDisplayString()) && (IsValueShape(od) || files.Any(IsCut) && IsPureDeclaration(od)))
                    {
                        Copied.Add(od);
                        foreach (var r in od.DeclaringSyntaxReferences) _queue.Enqueue((r.SyntaxTree, r.GetSyntax()));
                    }
                    else Boundary[od] = new(SymbolEqualityComparer.Default);
                    grew = true;
                }
            }
            while (_queue.Count > 0)
            {
                var (tree, node) = _queue.Dequeue();
                Walk(tree, node);
                grew = true;
            }
        }
        // Containers of nested boundary or copied types are boundary too (emitted as partial shells).
        foreach (var t in Boundary.Keys.Concat(Copied).ToList())
            for (var c = t.ContainingType; c != null; c = c.ContainingType)
            {
                var od = c.OriginalDefinition;
                var files = od.Locations.Where(l => l.IsInSource).Select(l => l.SourceTree!.FilePath).ToList();
                if (files.All(Carried.Contains) || Copied.Contains(od) || Carved.ContainsKey(od)) break;
                if (!Boundary.ContainsKey(od)) Boundary[od] = new(SymbolEqualityComparer.Default);
            }
    }

    private static IEnumerable<ITypeSymbol> Flatten(ITypeSymbol t)
    {
        yield return t;
        switch (t)
        {
            case INamedTypeSymbol n:
                foreach (var a in n.TypeArguments.SelectMany(Flatten)) yield return a;
                break;
            case IArrayTypeSymbol a:
                foreach (var e in Flatten(a.ElementType)) yield return e;
                break;
            case IPointerTypeSymbol p:
                foreach (var e in Flatten(p.PointedAtType)) yield return e;
                break;
        }
    }
}
