using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Metadata-only delivery evidence. Never substitutes a prior report or a static recheck for
/// a fresh independent review of the current source, or for runtime verification.</summary>
internal static class DeliveryReviewEvidence
{
    internal static async Task<IReadOnlyList<DeliveryIndependentReview>> ReviewsAsync(AppDbContext db, ProjectId project,
        VerificationSource? source, bool currentSource, CancellationToken cancellation)
    {
        var result = new List<DeliveryIndependentReview>();
        foreach (var role in new[] { AgentRole.LeadSoftwareEngineer, AgentRole.QaEngineer })
        {
            var review = await EfLeadReviewStore.ForRole(db, project, role).OrderByDescending(r => r.CreatedUtc)
                .ThenByDescending(r => r.Id).FirstOrDefaultAsync(cancellation);
            if (review is null)
            {
                continue;
            }

            var current = false;
            var findings = 0;
            var blocking = 0;
            var accepted = 0;
            try
            {
                if (currentSource && source is not null && review.RunId == source.State.Run.Id &&
                    review.State == LeadReviewState.Reviewed &&
                    await db.Jobs.AnyAsync(j => j.ProjectId == project && j.Id == review.Id &&
                        j.State == JobState.Succeeded && j.Attempt == 1, cancellation))
                {
                    if (role == AgentRole.LeadSoftwareEngineer)
                    {
                        var reports = review.Reports();
                        current = await EfLeadReviewStore.CurrentAsync(db, review, role, reports, cancellation, source);
                        if (current)
                        {
                            accepted = reports.Count;
                            findings = reports.Sum(r => r.Assessment.Findings.Count);
                            blocking = reports.Sum(r => r.Assessment.Findings.Count(f => f.Severity is "Critical" or "Major"));
                            if (reports.Any(r => r.Assessment.Disposition is "ChangesRequested" or "InsufficientEvidence" or "ClarificationRequested"))
                            {
                                blocking = Math.Max(1, blocking);
                            }
                        }
                    }
                    else
                    {
                        var reports = review.QaReports();
                        current = await EfLeadReviewStore.CurrentAsync(db, review, role, reports, cancellation, source);
                        if (current)
                        {
                            accepted = reports.Count;
                            findings = reports.Sum(r => r.Assessment.Findings.Count);
                            blocking = reports.Sum(r => r.Assessment.Findings.Count(f => f.Severity is "Critical" or "Major"));
                        }
                    }
                }
            }
            catch (DomainException)
            {
                current = false;
            }

            result.Add(new(role.ToString(), review.Id.Value, review.RunId, review.SourceSha256, review.LineageSha256,
                review.BindingSha256, review.ReportsSha256, review.Model, review.ModelDigest, review.State.ToString(),
                current, current ? findings : 0, current ? blocking : 0, current ? accepted : 0));
        }

        return result;
    }

    internal static async Task<DeliveryLineage?> LineageAsync(AppDbContext db, ProjectId project,
        VerificationSource? source, bool currentSource, CancellationToken cancellation)
    {
        if (source is null)
        {
            return null;
        }

        var run = source.State.Run.Id;
        var rows = await db.LineageRepairAuthorizations.Where(a => a.ProjectId == project &&
            (a.AdmissionsJson.Contains(run) || a.ApprovalJson.Contains(run))).Take(201).ToListAsync(cancellation);
        if (rows.Count > 200)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        var matching = rows.Where(a => a.Admissions().LastOrDefault()?.ChildRunId == run ||
            (a.Admissions().Count == 0 && a.Approval().Scope.Root.Source.RunId == run)).ToArray();
        if (matching.Length == 0)
        {
            return null;
        }

        if (matching.Length != 1)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var row = matching[0];
        var cycles = await LineageRepairEvidence.ReadCyclesAsync(db, row, cancellation);
        var approval = row.Approval();
        var decision = LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, cycles);
        var current = false;
        if (currentSource && row.RevokedUtc is null && decision.Current.RunId == run &&
            decision.Current.SourceSha256 == source.State.SourceFingerprint() &&
            decision.Current.LineageSha256 == source.LineageSha256)
        {
            await LineageRepairEvidence.RequireRootAsync(db, row, cancellation);
            _ = await LineageCoordinationEpochStore.ReadCurrentAsync(db, row, decision, cancellation);
            current = true;
        }

        var repairs = cycles.Select(c => new DeliveryRepair(c.JobId, c.Binding.ParentRunId, c.Binding.ChildRunId,
            c.BindingSha256, c.Strategy, c.State.ToString(), c.RecheckJobId, c.RecheckState?.ToString(),
            c.RecheckVerdictsSha256)).ToArray();
        return new(row.Id, row.ApprovalSha256, decision.State, decision.ConsumedAdmissions, decision.RemainingAdmissions,
            decision.OpenConcerns.Count, current, row.RevokedUtc is null ? decision.Reason : "AuthorizationRevoked", repairs);
    }
}
