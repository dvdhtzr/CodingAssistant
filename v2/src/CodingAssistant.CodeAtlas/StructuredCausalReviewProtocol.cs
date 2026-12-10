using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.CodeAtlas;

public sealed record StructuredCausalNodeReview(string ObservationSha256, string Classification,
    string Disposition, string Explanation, IReadOnlyList<string> EvidenceIds);

public sealed record StructuredCausalRelationshipReview(string EdgeSha256, string CauseObservationSha256,
    string EffectObservationSha256, string Relationship, string Condition, string Disposition,
    string CauseExplanation, string EffectExplanation, IReadOnlyList<string> EvidenceIds);

public sealed record StructuredCausalCounterevidenceReview(string ObservationSha256, string Disposition,
    string Explanation, string RemainingUncertainty, IReadOnlyList<string> EvidenceIds);

public sealed record StructuredCausalReview(string SnapshotSha256, string ResponseSha256,
    IReadOnlyList<StructuredCausalNodeReview> Nodes,
    IReadOnlyList<StructuredCausalRelationshipReview> Relationships,
    IReadOnlyList<StructuredCausalCounterevidenceReview> Counterevidence)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

public sealed record StructuredCausalReviewCheck(string SnapshotSha256, string ReviewSha256,
    IReadOnlyList<CausalSemanticFinding> Findings, bool StructuredCoverageComplete)
{
    public bool ReadyForIndependentAdjudication => StructuredCoverageComplete && Findings.Count == 0;
    public bool SemanticSufficiencyEstablished => false;
    public bool ActualInferenceAuthorized => false;
    public bool FunctionalVerification => false;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
}

// Reconstruct from the trusted retained source and evaluator, not from
// reviewer-provided graph objects. Parse the raw response independently.
// This is a structural and candidate-consistency check, NOT an adjudication
// of the truth or adequacy of the reviewer's natural-language explanations.
public static class StructuredCausalReviewProtocol
{
    public static string EdgeId(CausalReasoningEdge edge) => CanonicalJson.Hash(edge).Value;

    public static StructuredCausalReviewCheck Review(InvestigationEvidenceContext context,
        BehavioralAssertionProjection assertions, string criterionId, string rawResponse)
    {
        var snapshot = StructuredCausalReasoning.Capture(context, assertions, criterionId);
        var review = Parse(snapshot, rawResponse);
        return Check(snapshot, review);
    }

    public static StructuredCausalReview Parse(CausalReasoningSnapshot snapshot, string rawResponse)
    {
        if (Encoding.UTF8.GetByteCount(rawResponse) > StructuredCausalReviewContract.MaximumResponseBytes ||
            snapshot.Edges.Count > StructuredCausalReviewContract.MaximumItems)
        {
            throw Rejected();
        }

        try
        {
            using var doc = JsonDocument.Parse(rawResponse, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            RequireProperties(root, ["snapshotSha256", "nodes", "relationships", "counterevidence"]);
            var digest = Id(root, "snapshotSha256");
            if (digest != snapshot.Digest())
            {
                throw Rejected();
            }

            var nodes = snapshot.Nodes.ToDictionary(n => n.ObservationSha256, StringComparer.Ordinal);
            var edges = snapshot.Edges.ToDictionary(EdgeId, StringComparer.Ordinal);
            var counters = snapshot.Counterevidence.ToDictionary(n => n.ObservationSha256, StringComparer.Ordinal);
            var nodeReviews = ReadArray(root, "nodes", item =>
            {
                RequireProperties(item, ["observationSha256", "classification", "disposition", "explanation", "evidenceIds"]);
                var id = Id(item, "observationSha256");
                if (!nodes.TryGetValue(id, out var node))
                {
                    throw Rejected();
                }

                return new StructuredCausalNodeReview(id,
                    Choice(item, "classification", StructuredCausalReviewContract.Classifications),
                    Choice(item, "disposition", StructuredCausalReviewContract.HypothesisDispositions),
                    Text(item, "explanation"), Evidence(item, node.EvidenceIds));
            }, n => n.ObservationSha256);
            var relationships = ReadArray(root, "relationships", item =>
            {
                RequireProperties(item, ["edgeSha256", "causeObservationSha256", "effectObservationSha256",
                    "relationship", "condition", "disposition", "causeExplanation", "effectExplanation", "evidenceIds"]);
                var id = Id(item, "edgeSha256");
                if (!edges.TryGetValue(id, out var edge) ||
                    Id(item, "causeObservationSha256") != edge.CauseObservationSha256 ||
                    Id(item, "effectObservationSha256") != edge.EffectObservationSha256 ||
                    Text(item, "relationship") != edge.Relationship)
                {
                    throw Rejected();
                }

                return new StructuredCausalRelationshipReview(id, edge.CauseObservationSha256,
                    edge.EffectObservationSha256, edge.Relationship, Text(item, "condition"),
                    Choice(item, "disposition", StructuredCausalReviewContract.HypothesisDispositions),
                    Text(item, "causeExplanation"), Text(item, "effectExplanation"),
                    Evidence(item, edge.SharedEvidenceIds));
            }, e => e.EdgeSha256);
            var counterReviews = ReadArray(root, "counterevidence", item =>
            {
                RequireProperties(item, ["observationSha256", "disposition", "explanation", "remainingUncertainty", "evidenceIds"]);
                var id = Id(item, "observationSha256");
                if (!counters.TryGetValue(id, out var counter))
                {
                    throw Rejected();
                }

                return new StructuredCausalCounterevidenceReview(id,
                    Choice(item, "disposition", StructuredCausalReviewContract.CounterevidenceDispositions),
                    Text(item, "explanation"), Text(item, "remainingUncertainty"), Evidence(item, counter.EvidenceIds));
            }, c => c.ObservationSha256);

            return new(digest, Sha256Hex.Of(rawResponse).Value, nodeReviews, relationships, counterReviews);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw Rejected();
        }
    }

    private static StructuredCausalReviewCheck Check(CausalReasoningSnapshot snapshot, StructuredCausalReview review)
    {
        var findings = new List<CausalSemanticFinding>();
        // An empty candidate graph cannot become a complete causal review.
        var complete = snapshot.Nodes.Count > 0;
        void Add(CausalReasoningNode node, string issue, string rationale)
        {
            findings.Add(new(node.ObservationSha256, issue, rationale, node.EvidenceIds));
        }

        var nodes = review.Nodes.ToDictionary(n => n.ObservationSha256, StringComparer.Ordinal);
        foreach (var node in snapshot.Nodes)
        {
            if (!nodes.TryGetValue(node.ObservationSha256, out var answer))
            {
                complete = false;
                Add(node, "InsufficientTrace", "Missing explicit observation review.");
                continue;
            }

            if (answer.Classification != node.Classification)
            {
                Add(node, "IncorrectClassification", "Classification differs from the reconstructed candidate classification.");
            }

            if (answer.Disposition == "Unresolved" || !SameIds(answer.EvidenceIds, node.EvidenceIds))
            {
                Add(node, "InsufficientTrace", "Observation remains unresolved or omits assigned source evidence.");
            }
        }

        var relationships = review.Relationships.ToDictionary(e => e.EdgeSha256, StringComparer.Ordinal);
        foreach (var edge in snapshot.Edges)
        {
            var target = snapshot.Nodes.Single(n => n.ObservationSha256 == edge.EffectObservationSha256);
            var edgeId = EdgeId(edge);
            if (!relationships.TryGetValue(edgeId, out var answer))
            {
                complete = false;
                Add(target, "MissingEffect", $"Missing directed relationship {edgeId}.");
                continue;
            }

            if (answer.Condition != edge.Condition)
            {
                Add(target, "MissingCondition", $"Condition differs from the reconstructed relationship {edgeId}.");
            }

            if (answer.Disposition == "Unresolved" || !SameIds(answer.EvidenceIds, edge.SharedEvidenceIds) ||
                !nodes.TryGetValue(edge.CauseObservationSha256, out var cause) || cause.Disposition == "Unresolved" ||
                !nodes.TryGetValue(edge.EffectObservationSha256, out var effect) || effect.Disposition == "Unresolved")
            {
                Add(target, "UnsupportedCause", $"Relationship {edgeId} or one of its endpoints remains unresolved.");
            }
        }

        var counters = review.Counterevidence.ToDictionary(c => c.ObservationSha256, StringComparer.Ordinal);
        foreach (var counter in snapshot.Counterevidence)
        {
            if (!counters.TryGetValue(counter.ObservationSha256, out var answer))
            {
                complete = false;
                Add(counter, "UnresolvedCounterevidence", "Missing explicit counterevidence disposition.");
                continue;
            }

            if (answer.Disposition == "UnresolvedApplicability" || !SameIds(answer.EvidenceIds, counter.EvidenceIds))
            {
                Add(counter, "UnresolvedCounterevidence", "Literal declaration applicability remains unresolved.");
            }
        }

        // Preserve every distinct edge-specific diagnostic. This check is not
        // fed directly into the D12.4A node-level planner; the independent
        // adjudicator must first bind and aggregate its own findings.
        var ordered = findings.OrderBy(f => f.TargetSha256, StringComparer.Ordinal)
            .ThenBy(f => f.Issue, StringComparer.Ordinal).ThenBy(f => f.Rationale, StringComparer.Ordinal).ToArray();
        return new(snapshot.Digest(), review.Digest(), Array.AsReadOnly(ordered), complete);
    }

    private static bool SameIds(IReadOnlyList<string> left, IReadOnlyList<string> right) =>
        left.ToHashSet(StringComparer.Ordinal).SetEquals(right);

    private static DomainException Rejected() => new(ErrorCode.ModelOutputRejected);

    private static void RequireProperties(JsonElement item, string[] allowed)
    {
        var names = item.EnumerateObject().Select(p => p.Name).ToArray();
        if (names.Length != allowed.Length || !names.ToHashSet(StringComparer.Ordinal).SetEquals(allowed))
        {
            throw Rejected();
        }
    }

    private static string Text(JsonElement item, string property)
    {
        var value = item.GetProperty(property).GetString();
        if (string.IsNullOrWhiteSpace(value) || value.Length > StructuredCausalReviewContract.MaximumRationaleLength ||
            value.Any(char.IsControl))
        {
            throw Rejected();
        }

        return value;
    }

    private static string Id(JsonElement item, string property)
    {
        var value = Text(item, property);
        return Sha256Hex.IsValid(value) ? value : throw Rejected();
    }

    private static string Choice(JsonElement item, string property, string[] allowed)
    {
        var value = Text(item, property);
        return allowed.Contains(value, StringComparer.Ordinal) ? value : throw Rejected();
    }

    private static IReadOnlyList<string> Evidence(JsonElement item, IReadOnlyList<string> allowed)
    {
        var values = item.GetProperty("evidenceIds").EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
        if (values.Length is < 1 or > StructuredCausalReviewContract.MaximumItems ||
            values.Distinct(StringComparer.Ordinal).Count() != values.Length ||
            values.Any(id => !Sha256Hex.IsValid(id) || !allowed.Contains(id, StringComparer.Ordinal)))
        {
            throw Rejected();
        }

        return Array.AsReadOnly(values.Order(StringComparer.Ordinal).ToArray());
    }

    private static IReadOnlyList<T> ReadArray<T>(JsonElement root, string property,
        Func<JsonElement, T> parse, Func<T, string> identity)
    {
        var array = root.GetProperty(property);
        if (array.GetArrayLength() > StructuredCausalReviewContract.MaximumItems)
        {
            throw Rejected();
        }

        var values = array.EnumerateArray().Select(parse).ToArray();
        if (values.Select(identity).Distinct(StringComparer.Ordinal).Count() != values.Length)
        {
            throw Rejected();
        }

        return Array.AsReadOnly(values.OrderBy(identity, StringComparer.Ordinal).ToArray());
    }
}
