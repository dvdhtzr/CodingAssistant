using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfLineageChildInvestigationStore
{
    /// <summary>Revalidate the pair at triage admission, pre-inference and publication. The model receives
    /// only bounded, static context; the host owns all scope and candidate decisions.</summary>
    internal static async Task<object?> EvidenceAsync(AppDbContext db, CollaborationSession session,
        RepairProposal proposal, string path, CancellationToken cancellation)
    {
        var epoch = await db.LineageCoordinationEpochs.SingleOrDefaultAsync(e =>
            e.ProjectId == session.ProjectId && e.ChildSessionId == session.Id, cancellation);
        if (epoch is null)
        {
            return null;
        }

        var authority = await EfLineageRepairStore.FindAsync(db, session.ProjectId, epoch.AuthorizationId, cancellation);
        var convergence = await LineageRepairEvidence.ReadAsync(db, authority, cancellation);
        var handoff = await LineageCoordinationEpochStore.ReadCurrentAsync(db, authority, convergence, cancellation)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        var pair = await CapturePairAsync(db, session.ProjectId, handoff, cancellation)
            ?? throw new DomainException(ErrorCode.InvalidState);
        if (pair.Session.Id != session.Id || !pair.Reviews.Any(r => r.Id == proposal.ReviewId) ||
            pair.Findings.Sum(f => f.Count) > DelegatedTriageService.MaxPerSession)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var parent = await EfEngineeringVerificationReader.ReadAsync(db, session.ProjectId, handoff.Parent.RunId, cancellation);
        if (parent.State.SourceFingerprint() != handoff.Parent.SourceSha256 || parent.LineageSha256 != handoff.Parent.LineageSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var before = parent.State.Sources.SingleOrDefault(f => f.Path == path);
        var after = pair.Source.Sources.Single(f => f.Path == path);
        return new
        {
            handoffSha256 = handoff.Digest(),
            originalAuthoritySha256 = authority.ApprovalSha256,
            handoff.RepairJobId,
            handoff.RecheckJobId,
            handoff.RecheckVerdictsSha256,
            handoff.RemainingAdmissions,
            approvedPaths = authority.Approval().Scope.Root.AllowedPaths,
            remainingStaticConcerns = convergence.OpenConcerns.Take(16).ToArray(),
            sourceComparison = new
            {
                path,
                beforeSha256 = before?.Sha256,
                afterSha256 = after.Sha256,
                changed = before?.Sha256 != after.Sha256,
            },
            independentReviews = pair.Entries.Select((entry, index) => new
            {
                role = entry.Origin.Reviewer.ToString(),
                reviewId = entry.Job.Id.Value,
                bindingSha256 = entry.Job.BindingSha256,
                reportsSha256 = pair.Reviews[index].ReportsSha256,
                findingCount = pair.Findings[index].Count,
                samePathFindings = pair.Findings[index].Where(f => f.Finding.Path == path).Take(3).Select(f => new
                {
                    f.Finding.Severity,
                    f.Finding.Category,
                    requirement = Limit(f.Finding.Requirement),
                    evidence = Limit(f.Finding.Evidence),
                }),
            }),
            constraints = "Distinguish source defects from ambiguous requirements, plan changes and missing verification. " +
                "Parent-to-child hashes and fresh static reviews do not prove causation or executed tests. " +
                "Do not recommend source expansion beyond approved paths.",
        };
    }

    private static string Limit(string value) => value.Length <= 200 ? value : value[..200];
}
