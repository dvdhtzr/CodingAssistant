using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.CodeAtlas;

// No free-form disposition, fabricated line number, runtime claim or
// repair authorization can enter this protocol. A selected observation is
// still only a source hypothesis for independent review.
public sealed record CausalInvestigationAssignment(string CatalogSha256, string AssertionProjectionSha256, string CriterionId,
    int Round, IReadOnlyList<string> CandidateIds, IReadOnlyList<string> CounterevidenceIds)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

public sealed record CausalInvestigationSelection(string AssignmentSha256, string ReceiptSha256,
    IReadOnlyList<string> SelectedIds, IReadOnlyList<string> ConsideredCounterevidenceIds,
    string Decision)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

public sealed record CausalInvestigationCheck(string SelectionSha256, string AssignmentSha256,
    bool AllCandidatesConsidered, bool AllCounterevidenceConsidered,
    IReadOnlyList<string> MissingCandidateIds, IReadOnlyList<string> MissingCounterevidenceIds)
{
    public bool ReadyForIndependentSemanticReview => AllCandidatesConsidered && AllCounterevidenceConsidered;
    public bool FunctionalVerification => false;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
}

public static class CausalInvestigationProtocol
{
    public const int MaximumRounds = 3;

    // This is the schema for a future separately authorized local-model call.
    // Parsing independently enforces all constraints even if a provider ignores it.
    public static object ResponseSchema => new
    {
        type = "object",
        properties = new
        {
            decision = new { type = "string", @enum = new[] { "ReviewCandidates", "Unresolved" } },
            selectedIds = new { type = "array", items = new { type = "string", pattern = "^[a-f0-9]{64}$" }, maxItems = 128, uniqueItems = true },
            consideredCounterevidenceIds = new { type = "array", items = new { type = "string", pattern = "^[a-f0-9]{64}$" }, maxItems = 128, uniqueItems = true },
        },
        required = new[] { "decision", "selectedIds", "consideredCounterevidenceIds" },
        additionalProperties = false,
    };

    public static CausalInvestigationAssignment Assign(CausalEvidenceCatalog catalog, string criterionId,
        IReadOnlyList<CausalObservation> observations, int round, string assertionProjectionSha256)
    {
        if (!Sha256Hex.IsValid(assertionProjectionSha256) || string.IsNullOrWhiteSpace(criterionId) || round is < 1 or > MaximumRounds)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var candidates = observations.Where(o => o.CriterionId == criterionId)
            .Select(o => o.Digest()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var counterevidence = observations.Where(o => o.Kind == "LiteralDomIdCounterevidence")
            .Select(o => o.Digest()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (candidates.Length > 128 || counterevidence.Length > 128)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new(catalog.Digest(), assertionProjectionSha256, criterionId, round, Array.AsReadOnly(candidates),
            Array.AsReadOnly(counterevidence));
    }

    // The host supplies its independently captured behavioral projection.
    // No observation object returned by the model is admitted here.
    public static CausalInvestigationAssignment ReconstructAssignment(InvestigationEvidenceContext context,
        BehavioralAssertionProjection assertions, string criterionId, int round)
    {
        if (!context.FailedCriteria.Any(c => c.CriterionId == criterionId))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var catalog = CausalEvidenceCatalog.Capture(context);
        var observations = CausalInvestigationProjection.Project(context, catalog, assertions);
        return Assign(catalog, criterionId, observations, round, assertions.ProjectionSha256);
    }

    public static CausalInvestigationSelection Parse(CausalInvestigationAssignment assignment,
        string receiptSha256, string json)
    {
        if (!Sha256Hex.IsValid(receiptSha256) || json.Length > 32768 ||
            assignment.Round is < 1 or > MaximumRounds)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            var properties = root.EnumerateObject().Select(p => p.Name).ToArray();
            if (properties.Length != 3 || !properties.ToHashSet(StringComparer.Ordinal).SetEquals(
                ["decision", "selectedIds", "consideredCounterevidenceIds"]))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            string[] ReadIds(string property, IReadOnlyList<string> allowed)
            {
                var ids = root.GetProperty(property).EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
                if (ids.Length > 128 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length ||
                    ids.Any(id => !Sha256Hex.IsValid(id) || !allowed.Contains(id, StringComparer.Ordinal)))
                {
                    throw new DomainException(ErrorCode.ModelOutputRejected);
                }

                return ids.Order(StringComparer.Ordinal).ToArray();
            }

            var decision = root.GetProperty("decision").GetString();
            var selected = ReadIds("selectedIds", assignment.CandidateIds);
            var counter = ReadIds("consideredCounterevidenceIds", assignment.CounterevidenceIds);
            if (decision is not ("ReviewCandidates" or "Unresolved") ||
                (decision == "ReviewCandidates" && selected.Length == 0))
            {
                throw new DomainException(ErrorCode.ModelOutputRejected);
            }

            return new(assignment.Digest(), receiptSha256, Array.AsReadOnly(selected),
                Array.AsReadOnly(counter), decision);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }

    // A caller must independently recapture the catalog and observations from
    // the retained snapshot, and verify the receipt against the inference lease.
    // This check deliberately cannot confer independent semantic sufficiency.
    public static CausalInvestigationCheck Check(CausalInvestigationAssignment independentAssignment,
        CausalInvestigationSelection selection)
    {
        if (selection.AssignmentSha256 != independentAssignment.Digest() ||
            !Sha256Hex.IsValid(selection.ReceiptSha256) ||
            selection.SelectedIds.Any(id => !independentAssignment.CandidateIds.Contains(id, StringComparer.Ordinal)) ||
            selection.ConsideredCounterevidenceIds.Any(id => !independentAssignment.CounterevidenceIds.Contains(id, StringComparer.Ordinal)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var candidates = selection.Decision == "ReviewCandidates" &&
            independentAssignment.CandidateIds.Count > 0 &&
            selection.SelectedIds.SequenceEqual(independentAssignment.CandidateIds);
        var counter = selection.ConsideredCounterevidenceIds.SequenceEqual(independentAssignment.CounterevidenceIds);
        return new(selection.Digest(), independentAssignment.Digest(), candidates, counter,
            Array.AsReadOnly(independentAssignment.CandidateIds.Except(selection.SelectedIds, StringComparer.Ordinal).ToArray()),
            Array.AsReadOnly(independentAssignment.CounterevidenceIds.Except(selection.ConsideredCounterevidenceIds,
                StringComparer.Ordinal).ToArray()));
    }

    // Model-free planning only. A fresh assignment has a different digest.
    // The durable host must enforce one admission per assignment and a new
    // authorization before calling an actual model. There is no dispatch here.
    public static CausalInvestigationAssignment? Next(CausalEvidenceCatalog catalog,
        CausalInvestigationAssignment current, CausalInvestigationCheck check,
        IReadOnlyList<CausalObservation> observations)
    {
        if (current.CatalogSha256 != catalog.Digest() || check.AssignmentSha256 != current.Digest() ||
            current.Round is < 1 or > MaximumRounds)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return check.ReadyForIndependentSemanticReview || current.Round == MaximumRounds ? null :
            Assign(catalog, current.CriterionId, observations, current.Round + 1, current.AssertionProjectionSha256);
    }
}


// A receipt identity and response hash must be taken from the retained host
// record, not the model. This model-free readback does not authenticate an
// inference lease or establish durable, cross-session receipt uniqueness.
public sealed record CausalRetainedRound(string AssignmentSha256, string ReceiptSha256,
    string ResponseSha256, string RawResponse);

public sealed record CausalReviewedObservation(string ObservationSha256, string Kind, string Subject,
    string EvidenceClassification, IReadOnlyList<CausalSourceReference> References);

public sealed record CausalRoundReadback(int Round, string AssignmentSha256, string ReceiptSha256,
    string ResponseSha256, CausalInvestigationCheck Check);

public sealed record CausalInvestigationReadback(string ContextSha256, string CatalogSha256,
    string AssertionProjectionSha256, string CriterionId, IReadOnlyList<CausalRoundReadback> Rounds,
    IReadOnlyList<CausalReviewedObservation> Observations, string Status,
    CausalInvestigationAssignment? NextAssignment)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
    public bool SemanticSufficiencyEstablished => false;
    public bool FunctionalVerification => false;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
}

// Rebuild from trusted inputs, never from model-selected source facts or a
// caller-supplied Check. This is an offline readback, not an admission API.
public static class CausalInvestigationReadbackService
{
    public static CausalInvestigationReadback Review(InvestigationEvidenceContext context,
        BehavioralAssertionProjection assertions, string criterionId, IReadOnlyList<CausalRetainedRound> retained)
    {
        if (!context.FailedCriteria.Any(c => c.CriterionId == criterionId) ||
            retained.Count > CausalInvestigationProtocol.MaximumRounds)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var catalog = CausalEvidenceCatalog.Capture(context);
        var observations = CausalInvestigationProjection.Project(context, catalog, assertions);
        var assignment = CausalInvestigationProtocol.Assign(catalog, criterionId, observations, 1,
            assertions.ProjectionSha256);
        var refs = catalog.References.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var reviewed = observations.Where(o => assignment.CandidateIds.Contains(o.Digest(), StringComparer.Ordinal) ||
                assignment.CounterevidenceIds.Contains(o.Digest(), StringComparer.Ordinal))
            .Select(o => new CausalReviewedObservation(o.Digest(), o.Kind, o.Subject,
                o.Kind == "LiteralDomIdCounterevidence" ? "LiteralLinkedDeclaration" : "LexicalHypothesis",
                Array.AsReadOnly(o.EvidenceIds.Select(id => refs[id]).ToArray())))
            .ToArray();
        var receipts = new HashSet<string>(StringComparer.Ordinal);
        var rounds = new List<CausalRoundReadback>();
        var status = "AwaitingResponse";
        CausalInvestigationAssignment? next = assignment;
        foreach (var round in retained)
        {
            if (next is null || next.Digest() != round.AssignmentSha256 ||
                !Sha256Hex.IsValid(round.ReceiptSha256) || !receipts.Add(round.ReceiptSha256) ||
                !Sha256Hex.IsValid(round.ResponseSha256) || round.RawResponse.Length > 32768 ||
                Sha256Hex.Of(round.RawResponse).Value != round.ResponseSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var selection = CausalInvestigationProtocol.Parse(next, round.ReceiptSha256, round.RawResponse);
            var check = CausalInvestigationProtocol.Check(next, selection);
            rounds.Add(new(next.Round, next.Digest(), round.ReceiptSha256, round.ResponseSha256, check));
            status = check.ReadyForIndependentSemanticReview ? "AwaitingIndependentSemanticReview" :
                next.Round == CausalInvestigationProtocol.MaximumRounds ? "ExhaustedUnresolved" : "CorrectionRequired";
            next = CausalInvestigationProtocol.Next(catalog, next, check, observations);
        }

        return new(context.Digest(), catalog.Digest(), assertions.ProjectionSha256, criterionId,
            Array.AsReadOnly(rounds.ToArray()), Array.AsReadOnly(reviewed), status, next);
    }

    // Refute only a claim that a literal ID declaration is absent from an
    // exact linked markup file. This does not prove a live DOM node exists.
    // Unsupported paths, dynamic IDs and absent observations remain unresolved.
    public static IReadOnlyList<CausalSourceReference> FindLiteralDeclarationCounterevidence(
        InvestigationEvidenceContext context, string scriptPath, string markupPath, string id)
    {
        var catalog = CausalEvidenceCatalog.Capture(context);
        var refs = catalog.References.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var lookup = catalog.Facts.Where(f => f.Kind == "DomIdLookup" && f.Subject == id &&
            refs[f.ReferenceId].Path == scriptPath).ToArray();
        var links = catalog.Facts.Where(f => f.Kind == "Atlas:MarkupReferences" && f.Subject == scriptPath &&
            f.Value == "LiteralMarkupReference" && refs[f.ReferenceId].Path == markupPath).ToArray();
        var declarations = catalog.Facts.Where(f => f.Kind == "MarkupIdDeclaration" && f.Subject == id &&
            refs[f.ReferenceId].Path == markupPath).ToArray();
        if (lookup.Length == 0 || links.Length == 0 || declarations.Length == 0)
        {
            return [];
        }

        return Array.AsReadOnly(lookup.Concat(links).Concat(declarations).Select(f => refs[f.ReferenceId])
            .DistinctBy(r => r.Id).OrderBy(r => r.Path, StringComparer.Ordinal).ThenBy(r => r.Line).ToArray());
    }
}
