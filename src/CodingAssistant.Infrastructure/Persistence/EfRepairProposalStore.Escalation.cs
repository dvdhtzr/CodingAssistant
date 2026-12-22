using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

internal sealed partial class EfRepairProposalStore
{
    /// <summary>
    /// Saves a fix plan when the Technical Lead raises a blocker and a current review names concrete findings.
    /// The plan has no classification, approval or source-write authority: the owner must act on it first.
    /// Runs inside the transaction that publishes the decision, so neither can exist without the other.
    /// </summary>
    internal static async Task SaveEscalationPlanAsync(AppDbContext context, CommunicationContext scope,
        VerificationSource source, DateTimeOffset now, CancellationToken cancellation)
    {
        var project = scope.ProjectId;
        // An active coordination grant owns proposal creation and its budget.
        if (!IsCurrentSource(source) || await context.CoordinationGrants.AnyAsync(g => g.ProjectId == project &&
            g.Phase == CoordinationPhase.SourceAndReview && g.State == CoordinationGrantState.Approved, cancellation))
        {
            return;
        }

        var candidates = new List<(LeadReviewRun Review, AgentRole Role, IReadOnlyList<FindingOccurrence> Findings)>();
        foreach (var role in new[] { AgentRole.LeadSoftwareEngineer, AgentRole.QaEngineer })
        {
            var review = await EfLeadReviewStore.ForRole(context, project, role)
                .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
            if (review is not { State: LeadReviewState.Reviewed } || review.RunId != scope.RunId)
            {
                continue;
            }

            var findings = await OccurrencesAsync(context, review, role, true, source, cancellation);
            if (findings.Any(f => f.Reference.Current && Grounded(f.Finding, source)))
            {
                candidates.Add((review, role, findings));
            }
        }

        // The workspace shows one plan at a time. Keep a plan the owner may already be working on.
        var reviews = candidates.Select(c => c.Review.Id).ToArray();
        if (candidates.Count == 0 ||
            await context.RepairProposals.AnyAsync(p => p.ProjectId == project && reviews.Contains(p.ReviewId), cancellation))
        {
            return;
        }

        var chosen = candidates.OrderBy(c => c.Findings.Where(f => Grounded(f.Finding, source)).Min(f => Rank(f.Finding.Severity)))
            .First();
        var proposal = RepairProposal.Create(project, chosen.Review, chosen.Role, source.State, chosen.Findings, now);
        context.RepairProposals.Add(proposal);
        ActivityLog.Append(context, ActivityEvent.Create(project, "EscalationFixPlanSaved", now,
            new ActivityDetails(ToActor: ActivityActor.HumanOwner, ReferenceType: "RepairProposal", ReferenceId: proposal.Id,
                SourceSha256: scope.SourceSha256,
                PayloadJson: JsonSerializer.Serialize(new { decisionMessageId = scope.MessageId, findingCount = chosen.Findings.Count }))));
    }

    private static bool Grounded(EngineeringFinding finding, VerificationSource source) =>
        !string.IsNullOrWhiteSpace(finding.SourceExcerpt) && source.State.Sources.Any(f => f.Path == finding.Path &&
            f.Sha256 == finding.FileSha256 && f.Content.Contains(finding.SourceExcerpt, StringComparison.Ordinal));

    private static int Rank(string severity) => severity == "Critical" ? 0 : severity == "Major" ? 1 : 2;
}
