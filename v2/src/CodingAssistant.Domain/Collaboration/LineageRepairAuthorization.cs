using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Collaboration;

public sealed record LineageRepairApproval(LineageRepairScope Scope, string ProposalId, string ProposalSha256,
    string TriageSha256, int TriageRevision, IReadOnlyList<LineageConcern> InitialConcerns)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

public sealed record LineageAdmission(int Number, string JobId, string BindingSha256, string ParentRunId,
    string ChildRunId, string Strategy, string SessionId, int SessionRevision);

/// <summary>Durable owner approval and append-only budget. Consumption requires a store-proven current
/// convergence decision in the same transaction as the repair child and job.</summary>
public sealed class LineageRepairAuthorization
{
    private LineageRepairAuthorization()
    {
        Id = RootSessionId = ApprovalJson = ApprovalSha256 = AdmissionsJson = AdmissionsSha256 = "";
    }

    public string Id { get; private set; }
    public ProjectId ProjectId { get; private set; }
    public string RootSessionId { get; private set; }
    public int RootSessionRevision { get; private set; }
    public string ApprovalJson { get; private set; }
    public string ApprovalSha256 { get; private set; }
    public string AdmissionsJson { get; private set; }
    public string AdmissionsSha256 { get; private set; }
    public int Revision { get; private set; }
    public DateTimeOffset ApprovedUtc { get; private set; }
    public DateTimeOffset? RevokedUtc { get; private set; }

    public static LineageRepairAuthorization Approve(LineageRepairApproval approval, string? hash, string? confirmation, DateTimeOffset now)
    {
        if (hash != approval.Digest() || confirmation != "AUTHORIZE LINEAGE REPAIR " + hash)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        ValidateApproval(approval);
        var json = JsonSerializer.Serialize(approval);
        if (json.Length > 65536)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return new()
        {
            Id = approval.Scope.Root.GrantId,
            ProjectId = approval.Scope.Root.Source.ProjectId,
            RootSessionId = approval.Scope.Root.SessionId,
            RootSessionRevision = approval.Scope.Root.SessionRevision,
            ApprovalJson = json,
            ApprovalSha256 = hash!,
            AdmissionsJson = "[]",
            AdmissionsSha256 = Sha256Hex.Of("[]").Value,
            Revision = 1,
            ApprovedUtc = now,
        };
    }

    public LineageRepairApproval Approval()
    {
        if (ApprovalJson.Length > 65536)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var approval = JsonSerializer.Deserialize<LineageRepairApproval>(ApprovalJson)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (approval.Digest() != ApprovalSha256 || approval.Scope.Root.GrantId != Id ||
            approval.Scope.Root.Source.ProjectId != ProjectId || approval.Scope.Root.SessionId != RootSessionId ||
            approval.Scope.Root.SessionRevision != RootSessionRevision || RevokedUtc < ApprovedUtc)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        ValidateApproval(approval);
        return approval;
    }

    public IReadOnlyList<LineageAdmission> Admissions()
    {
        var approval = Approval();
        if (AdmissionsJson.Length > 8192 || Sha256Hex.Of(AdmissionsJson).Value != AdmissionsSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var entries = JsonSerializer.Deserialize<LineageAdmission[]>(AdmissionsJson)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (entries.Length > approval.Scope.MaxAdmissions ||
            Revision != 1 + entries.Length + (RevokedUtc is null ? 0 : 1) ||
            entries.Select(e => e.JobId).Distinct(StringComparer.Ordinal).Count() != entries.Length)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var runs = new HashSet<string>([approval.Scope.Root.Source.RunId], StringComparer.Ordinal);
        var parent = approval.Scope.Root.Source.RunId;
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Number != i + 1 || entry.ParentRunId != parent || !HexId.IsValid(entry.JobId) ||
                !HexId.IsValid(entry.ChildRunId) || !runs.Add(entry.ChildRunId) ||
                !Sha256Hex.IsValid(entry.BindingSha256) || !RepairStrategies.IsKnown(entry.Strategy) ||
                !HexId.IsValid(entry.SessionId) || entry.SessionRevision < 1 ||
                (i == 0 && (entry.SessionId != RootSessionId || entry.SessionRevision != RootSessionRevision)))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            parent = entry.ChildRunId;
        }

        return entries;
    }

    public void RequireActive()
    {
        _ = Admissions();
        if (RevokedUtc is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    public void Consume(LineageConvergenceDecision current, string jobId, RepairCycleBinding binding,
        string strategy, string sessionId, int sessionRevision)
    {
        RequireActive();
        var approval = Approval();
        var prior = Admissions();
        if (current.State != "Ready" || current.ConsumedAdmissions != prior.Count ||
            current.RemainingAdmissions != approval.Scope.MaxAdmissions - prior.Count ||
            current.RemainingAdmissions < 1 || current.NextStrategy != strategy ||
            current.Current.ProjectId != ProjectId || current.Current.PlanSha256 != approval.Scope.Root.Source.PlanSha256 ||
            current.Current.PolicyRevision != approval.Scope.Root.Source.PolicyRevision ||
            current.Current.PolicySha256 != approval.Scope.Root.Source.PolicySha256 ||
            (prior.Count == 0 && (current.Current != approval.Scope.Root.Source || binding.ProposalId != approval.ProposalId ||
                binding.ProposalSha256 != approval.ProposalSha256 || binding.TriageSha256 != approval.TriageSha256 ||
                binding.TriageRevision != approval.TriageRevision)) ||
            binding.ProjectId != ProjectId.Value || binding.ParentRunId != current.Current.RunId ||
            binding.ParentSourceSha256 != current.Current.SourceSha256 ||
            binding.ParentLineageSha256 != current.Current.LineageSha256 || binding.PlanSha256 != current.Current.PlanSha256 ||
            binding.ParentRunId != (prior.Count == 0 ? approval.Scope.Root.Source.RunId : prior[^1].ChildRunId) ||
            binding.DelegatedOrigin is not { } origin || origin.GrantId != Id ||
            origin.Lineage is not { } lineage || lineage.AuthoritySha256 != ApprovalSha256 || lineage.Admission != prior.Count + 1 ||
            origin.SessionId != sessionId || origin.SessionRevision != sessionRevision ||
            binding.AuthorizedPaths.Length is < 1 or > DelegatedRepairGrantBinding.MaxFiles ||
            binding.AuthorizedPaths.Distinct(StringComparer.Ordinal).Count() != binding.AuthorizedPaths.Length ||
            binding.AuthorizedPaths.Any(path => !approval.Scope.Root.AllowedPaths.Contains(path, StringComparer.Ordinal) ||
                !current.OpenConcerns.Any(c => c.Path == path)))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        _ = HexId.Require(jobId);
        var entry = new LineageAdmission(prior.Count + 1, jobId, binding.Digest(), binding.ParentRunId,
            binding.ChildRunId, strategy, sessionId, sessionRevision);
        AdmissionsJson = JsonSerializer.Serialize(prior.Append(entry).ToArray());
        AdmissionsSha256 = Sha256Hex.Of(AdmissionsJson).Value;
        Revision++;
        _ = Admissions();
    }

    public void RequireConsumed(string jobId, RepairCycleBinding binding)
    {
        RequireActive();
        var entry = Admissions().LastOrDefault();
        if (entry is null || entry.JobId != jobId || entry.BindingSha256 != binding.Digest() ||
            binding.DelegatedOrigin?.Lineage is not { } origin || origin.AuthoritySha256 != ApprovalSha256 ||
            origin.Admission != entry.Number)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    public void Revoke(int revision, string? hash, string? confirmation, DateTimeOffset now)
    {
        _ = Admissions();
        if (revision != Revision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (hash != ApprovalSha256 || confirmation != "REVOKE LINEAGE REPAIR " + hash)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (RevokedUtc is null)
        {
            if (now < ApprovedUtc)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            RevokedUtc = now;
            Revision++;
        }
    }

    private static void ValidateApproval(LineageRepairApproval approval)
    {
        if (!HexId.IsValid(approval.ProposalId) || !Sha256Hex.IsValid(approval.ProposalSha256) ||
            !Sha256Hex.IsValid(approval.TriageSha256) || approval.TriageRevision < 1)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var decision = LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, []);
        if (decision.State != "Ready")
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
    }
}
