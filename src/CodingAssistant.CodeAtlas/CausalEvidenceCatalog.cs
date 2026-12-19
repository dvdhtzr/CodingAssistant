using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.CodeAtlas;

// Evidence identity is supplied by the host, never by a model. Lines are
// exact (not trimmed); the file digest binds original newline bytes.
public sealed record CausalSourceReference(string Id, string Path, string FileSha256,
    int Line, string Text);

public sealed record CausalSourceFact(string Kind, string Scope, string Subject,
    string Value, string ReferenceId, int TokenOrder, int Depth);

public sealed class CausalEvidenceCatalog
{
    private CausalEvidenceCatalog(string contextSha256, string atlasRevision,
        IReadOnlyList<CausalSourceReference> references, IReadOnlyList<CausalSourceFact> facts,
        IReadOnlyList<string> diagnostics)
    {
        ContextSha256 = contextSha256;
        AtlasRevision = atlasRevision;
        References = references;
        Facts = facts;
        Diagnostics = diagnostics;
    }

    public string ContextSha256 { get; }
    public string AtlasRevision { get; }
    public IReadOnlyList<CausalSourceReference> References { get; }
    public IReadOnlyList<CausalSourceFact> Facts { get; }
    public IReadOnlyList<string> Diagnostics { get; }
    public string Digest() => CanonicalJson.Hash(new
    {
        ContextSha256,
        AtlasRevision,
        References,
        Facts,
        Diagnostics,
    }).Value;

    public static CausalEvidenceCatalog Capture(InvestigationEvidenceContext context)
    {
        if (!Sha256Hex.IsValid(context.InvestigationSha256) ||
            context.Files.Count is < 1 or > InvestigationEvidenceContext.MaximumFiles ||
            context.Files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != context.Files.Count ||
            context.Files.Any(f => string.IsNullOrWhiteSpace(f.Path) || f.Path.Length > 240 ||
                f.Path.Contains('\\') || f.Path.Contains(':') || f.Path.Any(char.IsControl) ||
                f.Path.Split('/').Any(p => p is "" or "." or "..") ||
                Sha256Hex.Of(f.Content).Value != f.Sha256) ||
            context.Files.Sum(f => (long)Encoding.UTF8.GetByteCount(f.Content)) >
                InvestigationEvidenceContext.MaximumUtf8Bytes ||
            context.FailedCriteria.Count is < 1 or > 128 ||
            context.FailedCriteria.Any(c => string.IsNullOrWhiteSpace(c.CriterionId)) ||
            context.FailedCriteria.Select(c => c.CriterionId).Distinct(StringComparer.Ordinal).Count() !=
                context.FailedCriteria.Count)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var digest = context.Digest();
        var files = context.Files.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        var references = new List<CausalSourceReference>();
        foreach (var file in files)
        {
            var lines = file.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = i + 1;
                var text = lines[i];
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                if (references.Count >= 4096)
                {
                    throw new DomainException(ErrorCode.InvalidInput);
                }

                var id = CanonicalJson.Hash(new { context = digest, file.Path, file.Sha256, line, text }).Value;
                references.Add(new(id, file.Path, file.Sha256, line, text));
            }
        }

        var byLocation = references.ToDictionary(r => (r.Path, r.Line));
        var source = files.Select(f => new EngineeringSourceFile(f.Path, "Investigation",
            f.Content, f.Sha256, "", "")).ToArray();
        var graph = CodeAtlasIndexer.Index(context.InvestigationSha256, source);
        var facts = new List<CausalSourceFact>();
        var diagnostics = graph.Diagnostics.ToList();
        void Add(string path, int line, string kind, string scope, string subject, string value, int order, int depth)
        {
            if (byLocation.TryGetValue((path, line), out var reference))
            {
                facts.Add(new(kind, scope, subject, value, reference.Id, order, depth));
            }
        }

        var nodes = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var edge in graph.Edges)
        {
            if (edge.EvidencePath is { } path && edge.EvidenceLine is { } line)
            {
                Add(path, line, "Atlas:" + edge.Kind, nodes[edge.SourceId].Path ?? nodes[edge.SourceId].QualifiedName,
                    nodes[edge.TargetId].Path ?? nodes[edge.TargetId].QualifiedName, edge.Resolution, -1, -1);
            }
        }

        foreach (var file in files)
        {
            CodeAtlasEcmaIndexer.CollectCausalFacts(file,
                (line, kind, scope, subject, value, order, depth) =>
                    Add(file.Path, line, kind, scope, subject, value, order, depth), diagnostics);
        }

        if (facts.Count > 16000)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new(digest, graph.SourceRevision, Array.AsReadOnly(references.ToArray()),
            Array.AsReadOnly(facts.Distinct().OrderBy(f => f.ReferenceId, StringComparer.Ordinal)
                .ThenBy(f => f.TokenOrder).ThenBy(f => f.Kind, StringComparer.Ordinal)
                .ThenBy(f => f.Subject, StringComparer.Ordinal).ThenBy(f => f.Value, StringComparer.Ordinal)
                .ToArray()),
            Array.AsReadOnly(diagnostics.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()));
    }
}
