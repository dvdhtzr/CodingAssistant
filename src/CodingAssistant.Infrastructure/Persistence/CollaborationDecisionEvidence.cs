using System.Text.Json;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Builds bounded, deterministic evidence from the current approved task, exact source inventory
/// and independently accepted review receipts. Incomplete or stale reviews never become accepted findings.</summary>
internal static class CollaborationDecisionEvidence
{
    internal sealed record Capture(CommunicationContext Context, string EvidenceJson,
        IReadOnlyList<HostStep> HostSteps, HostStep? OnlyStep, IReadOnlyList<AgentRole> Finished);

    public static async Task<Capture> CaptureAsync(AppDbContext db, CollaborationSession session, long assignmentSequence,
        string messageId, CancellationToken cancellation, LineageContinuationIntent? continuation = null)
    {
        var project = session.ProjectId;
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, session.RunId, cancellation);
        var state = source.State;
        var delegation = await EfDelegationStore.LoadAsync(db, project, cancellation);
        session.RequireCurrent(CollaborationBinding.Capture(state, source.LineageSha256, source.LatestSource, delegation));
        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, session.PolicyRevision, session.PolicySha256);
        var assignmentRun = continuation?.AssignmentRunId ?? session.RunId;
        var assignment = await db.EngineeringMessages.SingleOrDefaultAsync(m => m.ProjectId == project &&
            m.RunId == assignmentRun && m.Sequence == assignmentSequence && m.Kind == EngineeringMessageKind.TaskAssignment &&
            m.From == AgentRole.TechnicalLead && m.To == AgentRole.SoftwareEngineer && m.PlanSha256 == session.PlanSha256 &&
            m.PlanRevision == state.Run.PlanRevision && m.SpecificationVersion == state.Run.SpecificationVersion &&
            m.SpecificationSha256 == state.Run.SpecificationSha256 && m.ArchitectureSha256 == state.Run.ArchitectureSha256,
            cancellation) ?? throw new DomainException(ErrorCode.InvalidInput);
        var task = state.Planning.RequireCurrentApprovedPlan().Outline.Tasks.SingleOrDefault(t => t.Id == assignment.WorkItemId)
            ?? throw new DomainException(ErrorCode.InvalidInput);
        if (!state.Tasks.Any(t => t.WorkItemId == task.Id && t.Status == EngineeringTaskStatus.Completed))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var scope = new CommunicationContext(project, session.RunId, assignment.WorkItemId, assignment.Sequence,
            AgentRole.TechnicalLead, session.PlanSha256, session.SourceSha256, session.PolicyRevision,
            session.PolicySha256, messageId);
        _ = AgentCommunication.Validate(scope, new CommunicationDraft("ProductOwner", "ReviewRequested", "Scope check.", RequestedRole: "LeadSoftwareEngineer"));

        var reviews = new List<ReviewEvidence>();
        var standings = new Dictionary<AgentRole, ReviewStanding>();
        foreach (var role in new[] { AgentRole.LeadSoftwareEngineer, AgentRole.QaEngineer })
        {
            var review = await EfLeadReviewStore.ForRole(db, project, role).OrderByDescending(r => r.CreatedUtc)
                .ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
            if (review is null)
            {
                reviews.Add(new(role.ToString(), null, "Missing", null, 0, []));
                standings[role] = ReviewStanding.Needed;
                continue;
            }

            IReadOnlyList<FindingOccurrence> findings = [];
            var current = false;
            if (review.RunId == session.RunId && review.State == LeadReviewState.Reviewed)
            {
                if (role == AgentRole.LeadSoftwareEngineer)
                {
                    var reports = review.Reports();
                    current = await EfLeadReviewStore.CurrentAsync(db, review, role, reports, cancellation, source);
                    if (current)
                    {
                        findings = EngineeringIssueProjection.Lead(review.Id.Value, reports, current: true, latest: true);
                    }
                }
                else
                {
                    var reports = review.QaReports();
                    current = await EfLeadReviewStore.CurrentAsync(db, review, role, reports, cancellation, source);
                    if (current)
                    {
                        findings = EngineeringIssueProjection.Qa(review.Id.Value, reports, current: true, latest: true);
                    }
                }
            }

            standings[role] = current ? findings.Count > 0 ? ReviewStanding.HasFindings : ReviewStanding.Clean
                : review.RunId == session.RunId && review.State == LeadReviewState.Running ? ReviewStanding.Running : ReviewStanding.Needed;
            var selected = findings.OrderBy(f => f.Finding.Severity == "Critical" ? 0 : f.Finding.Severity == "Major" ? 1 : 2)
                .ThenBy(f => f.Finding.Path, StringComparer.Ordinal).ThenBy(f => f.Reference.FindingIndex)
                .Take(4).Select(f => new FindingEvidence(f.Finding.Path, f.Finding.Severity, f.Finding.Category,
                    Limit(f.Finding.Requirement, 220), Limit(f.Finding.Evidence, 220), Limit(f.Finding.Recommendation, 220))).ToArray();
            reviews.Add(new(role.ToString(), review.Id.Value, current ? "CurrentStaticReview" : "NotCurrentOrIncomplete",
                review.ReportsSha256, findings.Count, selected));
        }

        var evidence = JsonSerializer.Serialize(new
        {
            scope.WorkItemId,
            task.Title,
            task.Description,
            task.AcceptanceCriteria,
            source = state.Sources.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => new { f.Path, f.Sha256, f.LastWorkItemId }),
            reviews,
            verification = "GENERATED_NOT_TESTED",
            authority = "Communication proposal only; no repair or execution authorization.",
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var remediation = await DelegatedTriageEvidence.ForDecisionAsync(db, session, state, scope.WorkItemId,
            reviews.Where(r => r.State == "CurrentStaticReview").Select(r => r.ReviewId!).ToArray(), cancellation);
        if (remediation.Count > 0)
        {
            // Preserve the legacy evidence bytes when there is no delegated triage. New decisions bind the
            // current triage and derived remediation plan, not merely the original review.
            using var original = JsonDocument.Parse(evidence);
            evidence = JsonSerializer.Serialize(new { assignmentEvidence = original.RootElement, remediation },
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        if (continuation is not null)
        {
            using var original = JsonDocument.Parse(evidence);
            evidence = JsonSerializer.Serialize(new
            {
                assignmentEvidence = original.RootElement,
                continuation,
                instruction = "Consider the exact bounded repair assignment; only RepairRequested to SoftwareEngineer can advance it. " +
                    "Send BlockerRaised to ProductOwner instead if evidence is insufficient. Do not change the approved plan or expand paths."
            },
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        if (evidence.Length > 16000)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var (lead, qa) = (standings[AgentRole.LeadSoftwareEngineer], standings[AgentRole.QaEngineer]);
        return new(scope, evidence, HostStep.Allowed(lead, qa, continuation is not null),
            HostStep.Only(lead, qa, continuation is not null), FinishedReviews.Of(lead, qa));
    }

    private static string Limit(string value, int max) => value.Length <= max ? value : value[..max];

    private sealed record ReviewEvidence(string Role, string? ReviewId, string State, string? ReportsSha256,
        int FindingCount, IReadOnlyList<FindingEvidence> SelectedFindings);

    private sealed record FindingEvidence(string Path, string Severity, string Category, string Requirement,
        string Evidence, string Recommendation);
}
