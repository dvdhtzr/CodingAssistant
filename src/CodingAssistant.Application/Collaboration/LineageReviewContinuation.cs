using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Collaboration;

/// <summary>Continues an approved repair lineage from its recheck through both independent reviews.</summary>
public sealed class LineageReviewContinuation(ILineageRepairStore lineages, LineageChildReviewService reviews,
    LineageChildInvestigationService investigations, IActivityNotifier notifier) : ILineageContinuation
{
    public async Task AfterRecheckAsync(ProjectId project, JobId recheck, string? bindingSha256, CancellationToken cancellation)
    {
        if (await lineages.HandoffAfterRecheckAsync(project, recheck, bindingSha256, cancellation))
        {
            try
            {
                await reviews.AdvanceAsync(project, recheck, AgentRole.LeadSoftwareEngineer, cancellation);
            }
            finally
            {
                await notifier.NotifyAsync(project, CancellationToken.None);
            }
        }
    }

    public Task AfterLeadReviewAsync(ProjectId project, JobId review, CancellationToken cancellation) =>
        reviews.AdvanceAsync(project, review, AgentRole.QaEngineer, cancellation);

    public Task AfterQaReviewAsync(ProjectId project, JobId review, CancellationToken cancellation) =>
        investigations.AdvanceAsync(project, review, cancellation);
}
