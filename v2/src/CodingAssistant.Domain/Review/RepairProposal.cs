using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

public sealed record RepairFinding(string IssueId, EngineeringFinding Finding, EngineeringFindingReference Reference);

public sealed record RepairProposalSnapshot(string ProjectId, string ReviewId, string Origin, string RunId,
    string SourceSha256, string LineageSha256, string PlanSha256, string SpecificationSha256, string ArchitectureSha256,
    string ReviewBindingSha256, string ReportsSha256, string Model, string ModelDigest, IReadOnlyList<RepairFinding> Findings);

public sealed record RepairTriageDecision(string IssueId, string Path, int FindingIndex, string Classification,
    string Rationale, DateTimeOffset CreatedUtc,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DelegatedTriageReceipt? Delegated = null);

/// <summary>Immutable review-derived proposal and append-only owner or receipt-bound delegated triage. Neither authorizes a source write.</summary>
public sealed class RepairProposal
{
    private RepairProposal()
    {
        Id = RunId = SnapshotJson = SnapshotSha256 = TriageJson = TriageSha256 = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public JobId ReviewId { get; private set; }

    public string RunId { get; private set; }

    public string SnapshotJson { get; private set; }

    public string SnapshotSha256 { get; private set; }

    public string TriageJson { get; private set; }

    public string TriageSha256 { get; private set; }

    public int Revision { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public static RepairProposal Create(ProjectId project, LeadReviewRun review, AgentRole role,
        EngineeringRunState source, IReadOnlyList<FindingOccurrence> occurrences, DateTimeOffset now)
    {
        if (review.ProjectId != project || source.Run.ProjectId != project ||
            review.RunId != source.Run.Id || review.State != LeadReviewState.Reviewed || !source.HasReviewableSource ||
            !Sha256Hex.IsValid(review.ReportsSha256) || review.SourceSha256 != source.SourceFingerprint() ||
            review.PlanSha256 != source.Run.PlanSha256 || occurrences.Count is < 1 or > EngineeringLimits.MaxDistinctFiles * 6 ||
            occurrences.Any(o => !HexId.IsValid(o.Reference.LeaseId) || !Sha256Hex.IsValid(o.Reference.ResponseSha256) ||
                o.Reference.FindingIndex < 0 || !o.Reference.Current || !o.Reference.LatestReview ||
                o.Reference.ReviewId != review.Id.Value || o.Finding.Origin != role.ToString() ||
                o.Finding.Path != o.Reference.Path || o.Finding.FileSha256 != o.Reference.FileSha256 ||
                !source.Sources.Any(f => f.Path == o.Finding.Path && f.Sha256 == o.Finding.FileSha256)))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        source.RequireBinding();
        var findings = occurrences.Select(o => new RepairFinding(
            o.Finding.Id(project.Value, review.RunId, review.SourceSha256, review.PlanSha256), o.Finding, o.Reference))
            .OrderBy(f => f.Reference.Path, StringComparer.Ordinal).ThenBy(f => f.Reference.FindingIndex).ToArray();
        if (findings.Select(f => (f.Reference.Path, f.Reference.FindingIndex)).Distinct().Count() != findings.Length)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var snapshot = new RepairProposalSnapshot(project.Value, review.Id.Value, role.ToString(), review.RunId,
            review.SourceSha256, review.LineageSha256, review.PlanSha256, source.Run.SpecificationSha256, source.Run.ArchitectureSha256,
            review.BindingSha256, review.ReportsSha256!, review.Model, review.ModelDigest, findings);
        var json = JsonSerializer.Serialize(snapshot);
        if (json.Length > 800000)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return new RepairProposal
        {
            Id = HexId.New(),
            ProjectId = project,
            ReviewId = review.Id,
            RunId = review.RunId,
            SnapshotJson = json,
            SnapshotSha256 = Sha256Hex.Of(json).Value,
            TriageJson = "[]",
            TriageSha256 = Sha256Hex.Of("[]").Value,
            CreatedUtc = now,
        };
    }

    public RepairProposalSnapshot Snapshot()
    {
        if (SnapshotJson.Length > 800000 || Sha256Hex.Of(SnapshotJson).Value != SnapshotSha256)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var snapshot = JsonSerializer.Deserialize<RepairProposalSnapshot>(SnapshotJson)
            ?? throw new DomainException(ErrorCode.InvalidState);
        if (snapshot.ProjectId != ProjectId.Value || snapshot.ReviewId != ReviewId.Value || snapshot.RunId != RunId ||
            snapshot.Findings.Count is < 1 or > EngineeringLimits.MaxDistinctFiles * 6)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return snapshot;
    }

    public IReadOnlyList<RepairTriageDecision> Decisions()
    {
        if (TriageJson.Length > 400000 || Sha256Hex.Of(TriageJson).Value != TriageSha256)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var decisions = JsonSerializer.Deserialize<RepairTriageDecision[]>(TriageJson)
            ?? throw new DomainException(ErrorCode.InvalidState);
        var snapshot = Snapshot();
        if (decisions.Length != Revision || decisions.Select(d => (d.Path, d.FindingIndex)).Distinct().Count() != Revision ||
            decisions.Any(d => !snapshot.Findings.Any(f => f.IssueId == d.IssueId && f.Reference.Path == d.Path &&
                f.Reference.FindingIndex == d.FindingIndex) ||
                d.Classification is not ("ImplementationDefect" or "NeedsVerification" or "SpecificationAmbiguity" or
                    "PlanChangeRequired" or "NonBlockingImprovement") || !ImplementationOutline.IsText(d.Rationale, 12, 500)))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        for (var i = 0; i < decisions.Length; i++)
        {
            if (decisions[i].Delegated is { } receipt)
            {
                var decision = decisions[i];
                receipt.RequireStored(this, decision, i, Sha256Hex.Of(JsonSerializer.Serialize(decisions.Take(i).ToArray())).Value);
            }
        }

        return decisions;
    }

    public RepairTriageDecision Classify(string? proposalSha256, int expectedRevision, string? path, int index,
        string? classification, string? rationale, DateTimeOffset now) =>
        ClassifyCore(proposalSha256, expectedRevision, path, index, classification, rationale, now, null);

    public RepairTriageDecision ClassifyDelegated(DelegatedTriageProposal proposed, DelegatedTriageReceipt receipt, DateTimeOffset now)
    {
        receipt.Require(proposed);
        var binding = proposed.Binding;
        if (binding.ProposalId != Id || binding.TriageSha256 != TriageSha256 || binding.TriageRevision != Revision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        receipt.RequireStored(this, new RepairTriageDecision(binding.IssueId, binding.Finding.Path,
            binding.Finding.FindingIndex, proposed.Draft.Classification, proposed.Draft.Rationale, now, receipt),
            Revision, TriageSha256);
        return ClassifyCore(binding.ProposalSha256, binding.TriageRevision, binding.Finding.Path,
            binding.Finding.FindingIndex, proposed.Draft.Classification, proposed.Draft.Rationale, now, receipt);
    }

    private RepairTriageDecision ClassifyCore(string? proposalSha256, int expectedRevision, string? path, int index,
        string? classification, string? rationale, DateTimeOffset now, DelegatedTriageReceipt? delegated)
    {
        if (proposalSha256 != SnapshotSha256)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (classification is not ("ImplementationDefect" or "NeedsVerification" or "SpecificationAmbiguity" or
            "PlanChangeRequired" or "NonBlockingImprovement") || !ImplementationOutline.IsText(rationale, 12, 500))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var finding = Snapshot().Findings.SingleOrDefault(f => f.Reference.Path == path && f.Reference.FindingIndex == index)
            ?? throw new DomainException(ErrorCode.InvalidInput);
        var decisions = Decisions();
        if (decisions.SingleOrDefault(d => d.Path == path && d.FindingIndex == index) is { } prior)
        {
            return prior.Classification == classification && prior.Rationale == rationale!.Trim() && prior.Delegated == delegated
                ? prior : throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        if (Revision != expectedRevision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        // Ungrounded hypotheses cannot become repair authority via triage.
        if (classification == "ImplementationDefect" && string.IsNullOrWhiteSpace(finding.Finding.SourceExcerpt))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var decision = new RepairTriageDecision(finding.IssueId, finding.Reference.Path, index,
            classification, rationale!.Trim(), now, delegated);
        var json = JsonSerializer.Serialize(decisions.Append(decision).ToArray());
        if (json.Length > 400000)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        TriageJson = json;
        TriageSha256 = Sha256Hex.Of(json).Value;
        Revision++;
        return decision;
    }

    /// <summary>Advisory paths only; scope is empty until every finding is classified.</summary>
    public IReadOnlyList<string> CandidatePaths()
    {
        var snapshot = Snapshot();
        var decisions = Decisions();
        if (decisions.Count != snapshot.Findings.Count)
        {
            return [];
        }

        return decisions.Where(d => d.Classification == "ImplementationDefect")
            .Select(d => d.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
    }
}
