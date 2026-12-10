using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

// The model supplies observations, never the identity of the admitted round or authority.
public sealed record HostBoundInvestigationSlot(string ReferenceId, string TargetId, bool IsCriterion);
public sealed record HostBoundInvestigationResponse(HostBoundInvestigationSlot Slot, string ContextSha256,
    string ReceiptSha256, InvestigationFindingDisposition ProposedDisposition, IReadOnlyList<string> CriterionIds,
    IReadOnlyList<InvestigationCitation> Citations, string Hypothesis, string CounterEvidence, string RequiredVerification)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
    public bool FunctionalVerification => false;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
}

// An independent review must bind the entire parsed hypothesis, not merely its citations.
// A model's proposed disposition is not an independent semantic or causal determination.
public sealed record InvestigationSemanticReview(string ResponseSha256, string ContextSha256,
    bool SourceSupported, bool CausallySufficientForPlanning, string Rationale);

public static class HostBoundInvestigation
{
    public const string ResponsePolicy =
        "Return exactly one JSON object: disposition, criterionIds, citations, hypothesis, counterEvidence, requiredVerification. " +
        "Citations contain only path, line and exact excerpt. Do not echo issue IDs, receipt IDs or hashes. " +
        "For criterion work, criterionIds must contain only the assigned criterion. " +
        "Allowed dispositions: Unresolved, SourceSupportedForPlanning, Contradicted, Unrelated. " +
        "Describe only source hypotheses, not observed outputs, runtime causes or functional verification. " +
        "Address counterevidence and specify a concrete independent verification step. No tools or source changes.";

    public static HostBoundInvestigationResponse Parse(InvestigationEvidenceContext context,
        HostBoundInvestigationSlot slot, string receiptSha256, string text)
    {
        if (!Sha256Hex.IsValid(receiptSha256) || string.IsNullOrWhiteSpace(slot.TargetId) ||
            slot.ReferenceId != (slot.IsCriterion ? "d12c-criterion:" : "d12c-finding:") + slot.TargetId ||
            (!slot.IsCriterion && !Sha256Hex.IsValid(slot.TargetId)) || text.Length > 32768)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            RequireProperties(root, "disposition", "criterionIds", "citations", "hypothesis", "counterEvidence", "requiredVerification");
            var name = ReadString(root, "disposition", 64);
            if (!Enum.TryParse<InvestigationFindingDisposition>(name, out var disposition) ||
                !Enum.IsDefined(disposition) || disposition.ToString() != name)
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            var ids = root.GetProperty("criterionIds").EnumerateArray()
                .Select(item => item.GetString() ?? throw new DomainException(ErrorCode.ModelOutputRejected)).ToArray();
            var known = context.FailedCriteria.Select(item => item.CriterionId).ToHashSet(StringComparer.Ordinal);
            if (ids.Length > known.Count || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length ||
                ids.Any(id => !known.Contains(id)) ||
                (slot.IsCriterion && (ids.Length != 1 || ids[0] != slot.TargetId)) ||
                (disposition == InvestigationFindingDisposition.SourceSupportedForPlanning && ids.Length == 0))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            var citations = root.GetProperty("citations").EnumerateArray().Select(item =>
            {
                RequireProperties(item, "path", "line", "excerpt");
                var path = ReadString(item, "path", 512);
                var file = context.Files.SingleOrDefault(candidate => candidate.Path == path);
                var line = item.GetProperty("line").GetInt32();
                var excerpt = ReadString(item, "excerpt", 2048);
                if (file is null || Sha256Hex.Of(file.Content).Value != file.Sha256)
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                var lines = file.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                if (line < 1 || line > lines.Length || !lines[line - 1].Contains(excerpt, StringComparison.Ordinal))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                return new InvestigationCitation(path, file.Sha256, line, excerpt);
            }).ToArray();
            if (citations.Length > 16 || citations.Distinct().Count() != citations.Length ||
                (disposition == InvestigationFindingDisposition.SourceSupportedForPlanning && citations.Length == 0))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            return new(slot, context.Digest(), receiptSha256, disposition, ids, citations,
                ReadString(root, "hypothesis", 4096), ReadString(root, "counterEvidence", 4096),
                ReadString(root, "requiredVerification", 4096));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }

    // Call only with a host/owner independently produced review. No model-generated
    // boolean or receipt is sufficient. Missing review leaves the item unresolved.
    public static bool IsResolved(HostBoundInvestigationResponse response, InvestigationSemanticReview? review)
    {
        return review is not null && review.ResponseSha256 == response.Digest() &&
            review.ContextSha256 == response.ContextSha256 && !string.IsNullOrWhiteSpace(review.Rationale) &&
            review.Rationale.Length <= 4096 &&
            (response.ProposedDisposition switch
            {
                InvestigationFindingDisposition.SourceSupportedForPlanning =>
                    review.SourceSupported && (!response.Slot.IsCriterion || review.CausallySufficientForPlanning),
                InvestigationFindingDisposition.Contradicted or InvestigationFindingDisposition.Unrelated =>
                    review.SourceSupported && !review.CausallySufficientForPlanning,
                _ => false,
            });
    }

    private static void RequireProperties(JsonElement value, params string[] expected)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        var properties = value.EnumerateObject().Select(item => item.Name).ToArray();
        if (properties.Length != expected.Length || !properties.ToHashSet(StringComparer.Ordinal).SetEquals(expected))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }

    private static string ReadString(JsonElement value, string name, int maximum)
    {
        var text = value.GetProperty(name).GetString();
        if (string.IsNullOrWhiteSpace(text) || text.Length > maximum)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        return text;
    }
}
