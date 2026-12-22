using CodingAssistant.Domain.Engineering;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static CodingAssistant.CodeAtlas.CodeAtlasIndexer;

namespace CodingAssistant.CodeAtlas;

/// <summary>Builds the syntax-only graph of one source revision: projects, folders, files and C# declarations.</summary>
internal sealed class CodeAtlasSyntaxGraph
{
    private readonly string _runId;
    private readonly string _root;
    private readonly Dictionary<string, AtlasNode> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AtlasEdge> _edges = new(StringComparer.Ordinal);
    private readonly List<string> _diagnostics = [];
    private string[] _projects = [];

    public CodeAtlasSyntaxGraph(string runId, string rootLabel)
    {
        _runId = runId;
        _root = Node("Repository", runId, rootLabel);
    }

    /// <summary>The project a file belongs to, or the repository when no project contains it.</summary>
    private sealed record Owner(string Id, string Scope);

    public void Report(string diagnostic) => _diagnostics.Add(diagnostic);

    public void AddProjects(IReadOnlyList<EngineeringSourceFile> files)
    {
        _projects = files.Where(f => f.Path.EndsWith(".csproj",
            StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).ToArray();
        foreach (var project in _projects)
        {
            var id = Node("Project", project, project.Split('/').Last(), _root, project, 1);
            Edge(_root, id, "Contains");
        }
    }

    public void AddFile(EngineeringSourceFile file)
    {
        var owner = OwnerOf(file.Path);
        var parent = owner.Id;
        var segments = file.Path.Split('/');
        var directory = "";
        foreach (var segment in segments.SkipLast(1))
        {
            directory += segment + "/";
            var folder = Node("Folder", owner.Scope + "|" + directory, segment, parent);
            Edge(parent, folder, "Contains");
            parent = folder;
        }

        var fileId = Node("File", file.Path, segments[^1], parent, file.Path, 1);
        Edge(parent, fileId, "Contains");
        if (!file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return;

        var tree = CSharpSyntaxTree.ParseText(file.Content, path: file.Path);
        var syntax = tree.GetRoot();
        if (tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error))
            _diagnostics.Add("INCOMPLETE_CSHARP:" + file.Path);
        AddNamespaces(syntax, file, fileId, owner);
        AddTypes(syntax, file, fileId, owner);
        AddMembers(syntax, file, fileId, owner);
    }

    public AtlasSnapshot ToSnapshot(string revision)
    {
        var coverage = _diagnostics.Any(d =>
            d.StartsWith("INCOMPLETE_CSHARP:", StringComparison.Ordinal))
            ? "PARTIAL_SYNTAX" : "SYNTAX_ONLY";
        return new AtlasSnapshot(_runId, revision, coverage,
            _nodes.Values.OrderBy(n => n.Kind, StringComparer.Ordinal)
                .ThenBy(n => n.QualifiedName, StringComparer.Ordinal).ToArray(),
            _edges.Values.OrderBy(e => e.Kind, StringComparer.Ordinal)
                .ThenBy(e => e.SourceId, StringComparer.Ordinal)
                .ThenBy(e => e.TargetId, StringComparer.Ordinal).ToArray(),
            _diagnostics.AsReadOnly());
    }

    private Owner OwnerOf(string path)
    {
        var project = _projects.Where(p =>
        {
            var slash = p.LastIndexOf('/');
            return path.StartsWith(slash < 0 ? "" : p[..(slash + 1)], StringComparison.Ordinal);
        }).OrderByDescending(p => p.LastIndexOf('/'))
            .ThenBy(p => p, StringComparer.Ordinal).FirstOrDefault();
        return project is null ? new(_root, _runId) : new(Id("Project", project), project);
    }

    private void AddNamespaces(SyntaxNode syntax, EngineeringSourceFile file, string fileId, Owner owner)
    {
        foreach (var ns in syntax.DescendantNodes()
            .OfType<BaseNamespaceDeclarationSyntax>())
        {
            var qualifier = NamespaceOf(ns);
            var full = (qualifier.Length == 0 ? "" : qualifier + ".") +
                ns.Name.ToString();
            var nsId = Node("Namespace", owner.Scope + "|" + full, full,
                owner.Id,
                file.Path, Line(ns));
            Edge(owner.Id,
                nsId, "Contains");
            Edge(fileId, nsId, "Declares");
        }
    }

    private void AddTypes(SyntaxNode syntax, EngineeringSourceFile file, string fileId, Owner owner)
    {
        foreach (var type in syntax.DescendantNodes()
            .OfType<BaseTypeDeclarationSyntax>())
        {
            var full = FullTypeName(type);
            var outer = type.Ancestors().OfType<BaseTypeDeclarationSyntax>()
                .FirstOrDefault();
            var ns = NamespaceOf(type);
            var parent = outer is not null
                ? Id(TypeKind(outer), owner.Scope + "|" + FullTypeName(outer))
                : ns.Length > 0 ? Id("Namespace", owner.Scope + "|" + ns)
                : owner.Id;
            if (!_nodes.ContainsKey(parent))
                parent = owner.Id;
            var typeId = Node(TypeKind(type), owner.Scope + "|" + full,
                type.Identifier.ValueText, parent, file.Path, Line(type));
            Edge(parent, typeId, "Contains");
            Edge(fileId, typeId, "Declares");
        }
    }

    private void AddMembers(SyntaxNode syntax, EngineeringSourceFile file, string fileId, Owner owner)
    {
        foreach (var method in syntax.DescendantNodes()
            .OfType<BaseMethodDeclarationSyntax>())
        {
            if (method is not (MethodDeclarationSyntax or ConstructorDeclarationSyntax))
                continue;
            var type = method.Ancestors().OfType<BaseTypeDeclarationSyntax>()
                .FirstOrDefault();
            if (type is null)
                continue;
            var typeId = Id(TypeKind(type), owner.Scope + "|" + FullTypeName(type));
            var parameters = method switch
            {
                MethodDeclarationSyntax m => m.ParameterList.Parameters,
                ConstructorDeclarationSyntax c => c.ParameterList.Parameters,
                _ => default
            };
            var methodName = method is MethodDeclarationSyntax declared
                ? declared.Identifier.ValueText +
                    (declared.TypeParameterList is { } generic
                        ? "#" + generic.Parameters.Count : "")
                : ".ctor";
            var signature = methodName + "(" + string.Join(",",
                parameters.Select(p => p.Modifiers.ToString() + ":" +
                    p.Type?.ToString())) + ")";
            var kind = method is ConstructorDeclarationSyntax
                ? "Constructor" : "Method";
            var member = Node(kind, owner.Scope + "|" + FullTypeName(type) +
                "." + signature, signature, typeId, file.Path, Line(method));
            Edge(typeId, member, "Contains");
            Edge(fileId, member, "Declares");
        }
    }

    private string Node(string kind, string key, string name,
        string? parent = null, string? path = null, int? line = null)
    {
        var id = Id(kind, key);
        if (!_nodes.ContainsKey(id))
        {
            if (_nodes.Count >= MaximumNodes)
            {
                if (!_diagnostics.Contains("NODE_LIMIT"))
                    _diagnostics.Add("NODE_LIMIT");
                return "";
            }
            _nodes.Add(id, new(id, kind, name, key, parent, path, line));
        }
        return id;
    }

    private void Edge(string from, string to, string kind)
    {
        if (!_nodes.ContainsKey(from) || !_nodes.ContainsKey(to))
            return;
        var key = kind + "|" + from + "|" + to;
        if (_edges.Count >= MaximumEdges && !_edges.ContainsKey(key))
        {
            if (!_diagnostics.Contains("EDGE_LIMIT"))
                _diagnostics.Add("EDGE_LIMIT");
            return;
        }
        _edges.TryAdd(key, new(from, to, kind));
    }
}
