using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

// Versioned compact projection. The full assignment and all original
// claim/evidence identities remain the readback authority. Do not drop
// any source file, evaluator step, obligation or reviewer evidence choice.
public static class CompactCausalAdjudicationPrompt
{
    public const string Format = "causal-adjudication-compact-v1";
    public const string Policy = IndependentCausalAdjudication.Policy +
        " The compact payload contains exact claim text in obligations; the claims are not repeated in the review evidence selections. " +
        " Evidence locations refer to exact one-based lines in the complete source files, with CRLF treated as LF. " +
        " Use the original obligation, claim and evidence hashes in your verdicts. Do not treat graph candidates as established truth.";

    public static CausalAdjudicationPrompt Build(CausalAdjudicationAssignment assignment)
    {
        var digest = assignment.Digest();
        var files = assignment.Context.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        foreach (var reference in assignment.Evidence)
        {
            if (!files.TryGetValue(reference.Path, out var file) || file.Sha256 != reference.FileSha256 ||
                Sha256Hex.Of(file.Content).Value != file.Sha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var lines = file.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            if (reference.Line < 1 || reference.Line > lines.Length || lines[reference.Line - 1] != reference.Text)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        // Review explanation, classification, disposition and condition are
        // already bound to the exact individual claims in Obligations.
        // Keep chosen evidence distinct from the larger permitted evidence
        // sets. Endpoints and relationship are checked by the original parser.
        var message = Encoding.UTF8.GetString(CanonicalJson.Serialize(new
        {
            format = Format,
            assignmentSha256 = digest,
            assignment.SnapshotSha256,
            assignment.ContextSha256,
            assignment.CriterionId,
            assignment.ReviewSha256,
            assignment.ResponseSha256,
            assignment.Author,
            assignment.Adjudicator,
            assignment.Context,
            assignment.Assertions,
            assignment.Snapshot,
            assignment.Obligations,
            evidenceLocations = assignment.Evidence.Select(r => new { r.Id, r.Path, r.Line }).ToArray(),
            reviewEvidenceSelections = new
            {
                nodes = assignment.Review.Nodes.Select(n => new { n.ObservationSha256, n.EvidenceIds }).ToArray(),
                relationships = assignment.Review.Relationships.Select(e => new { e.EdgeSha256, e.EvidenceIds }).ToArray(),
                counterevidence = assignment.Review.Counterevidence.Select(c => new { c.ObservationSha256, c.EvidenceIds }).ToArray(),
            },
            assignment.StructuralFindings,
            assignment.StructuralReviewReady,
        }));
        if (Encoding.UTF8.GetByteCount(message) + Encoding.UTF8.GetByteCount(Policy) >
            IndependentCausalAdjudication.MaximumPromptBytes)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new(digest, CanonicalJson.Hash(IndependentCausalAdjudication.ResponseSchema).Value, Policy, message);
    }
}
