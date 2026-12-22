using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodingAssistant.CodeAtlas;

// A bounded, source-backed projection. This never loads a project, executes
// untrusted code, invokes MSBuild, restores dependencies, or reads disk files.
public sealed record AtlasNode(string Id, string Kind, string Name,
    string QualifiedName, string? ParentId, string? Path, int? Line);
public sealed record AtlasEdge(string SourceId, string TargetId, string Kind,
    string? EvidencePath = null, int? EvidenceLine = null,
    string Resolution = "Syntax");
public sealed record AtlasSnapshot(string RunId, string SourceRevision,
    string Coverage, IReadOnlyList<AtlasNode> Nodes,
    IReadOnlyList<AtlasEdge> Edges, IReadOnlyList<string> Diagnostics);

public static class CodeAtlasIndexer
{
    public const int MaximumNodes = 4000;
    public const int MaximumEdges = 8000;

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))
            .ToLowerInvariant();

    internal static string Id(string kind, string key) =>
        kind.ToLowerInvariant() + ":" + Hash(kind + "|" + key)[..24];

    private static bool ValidPath(string path) =>
        !string.IsNullOrWhiteSpace(path) && path.Length <= 240 &&
        !path.StartsWith('/') && !path.Contains('\\') && !path.Contains(':') &&
        !path.Any(char.IsControl) &&
        path.Split('/').All(part => part.Length > 0 && part is not ("." or ".."));

    internal static string NamespaceOf(SyntaxNode node) =>
        string.Join(".", node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>()
            .Reverse().Select(n => n.Name.ToString()));

    internal static string TypeName(BaseTypeDeclarationSyntax node) =>
        node.Identifier.ValueText + (node is TypeDeclarationSyntax t &&
            t.TypeParameterList is { } generics
            ? "#" + generics.Parameters.Count : "");

    internal static string FullTypeName(BaseTypeDeclarationSyntax node)
    {
        var ns = NamespaceOf(node);
        var parents = node.Ancestors().OfType<BaseTypeDeclarationSyntax>()
            .Reverse().Append(node).Select(TypeName);
        return (ns.Length == 0 ? "" : ns + ".") + string.Join(".", parents);
    }

    internal static string TypeKind(BaseTypeDeclarationSyntax node) => node switch
    {
        InterfaceDeclarationSyntax => "Interface",
        EnumDeclarationSyntax => "Enum",
        StructDeclarationSyntax => "Struct",
        RecordDeclarationSyntax record when
            record.ClassOrStructKeyword.ValueText == "struct" => "Struct",
        _ => "Class"
    };

    internal static int Line(SyntaxNode node) =>
        node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    public static AtlasSnapshot Index(string runId,
        IReadOnlyList<EngineeringSourceFile> files,
        string rootLabel = "Generated source")
    {
        ArgumentNullException.ThrowIfNull(files);
        var valid = files.Where(f => ValidPath(f.Path))
            .OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        var graph = new CodeAtlasSyntaxGraph(runId, rootLabel);
        if (valid.Length != files.Count)
            graph.Report("UNSAFE_PATH_EXCLUDED");
        graph.AddProjects(valid);
        foreach (var file in valid)
            graph.AddFile(file);

        var snapshot = graph.ToSnapshot(Hash(string.Join("\n",
            valid.Select(f => f.Path + "|" + Hash(f.Content)))));
        return Enrichments.Aggregate(snapshot, (current, step) => step.Apply(current, valid));
    }

    /// <summary>
    /// The later analyses, in order. A failed analysis is reported but never hides saved source or rolls back an
    /// accepted source revision. The report names the types of the errors, not their messages: those can quote source.
    /// </summary>
    private static readonly Enrichment[] Enrichments =
    [
        new("PROJECT_REFERENCE_ANALYSIS_UNAVAILABLE", CodeAtlasProjectReferences.Enrich),
        new("SEMANTIC_ANALYSIS_UNAVAILABLE", CodeAtlasSemanticIndexer.Enrich),
        new("ECMA_STRUCTURE_ANALYSIS_UNAVAILABLE", CodeAtlasEcmaIndexer.Enrich),
        new("PYTHON_STRUCTURE_ANALYSIS_UNAVAILABLE", CodeAtlasPythonIndexer.Enrich),
        new("JAVA_STRUCTURE_ANALYSIS_UNAVAILABLE", CodeAtlasJavaIndexer.Enrich),
        new("MARKUP_REFERENCE_ANALYSIS_UNAVAILABLE", CodeAtlasMarkupIndexer.Enrich),
    ];

    internal sealed record Enrichment(string Unavailable,
        Func<AtlasSnapshot, IReadOnlyList<EngineeringSourceFile>, AtlasSnapshot> Analyse)
    {
        public AtlasSnapshot Apply(AtlasSnapshot graph, IReadOnlyList<EngineeringSourceFile> files)
        {
            try
            {
                return Analyse(graph, files);
            }
            catch (Exception exception)
            {
                return graph with
                {
                    Diagnostics = [.. graph.Diagnostics, Unavailable + ":" + DomainException.CauseOf(exception)],
                };
            }
        }
    }
}
