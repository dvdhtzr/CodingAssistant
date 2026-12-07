using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Read-only, exact-run evidence. Never joins a historical run to the latest unrelated proposal or review.</summary>
internal sealed class EfRunReviewEvidenceReader(IDbContextFactory<AppDbContext> contexts) : IRunReviewEvidenceReader
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<RunReviewEvidence> ReadAsync(ProjectId project, string runId, CancellationToken cancellation)
    {
        _ = HexId.Require(runId);
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, cancellation);
        var issues = await EfRepairProposalStore.IssuesForRunAsync(db, project, runId, cancellation);
        var attempts = new List<RunRepairAttempt>();
        var jobs = new List<Job>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        string? authorizationId = null;
        LineageConvergenceDecision? convergence = null;
        RepairRecoveryHistory? advisory = null;
        string? refusal = null;
        try
        {
            var cursor = runId;
            while (true)
            {
                if (visited.Count >= 128 || !visited.Add(cursor))
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                var run = await db.EngineeringRuns.SingleOrDefaultAsync(r => r.ProjectId == project && r.Id == cursor, cancellation)
                    ?? throw new DomainException(ErrorCode.SourceChanged);
                var inherited = await db.EngineeringSourceInheritance.SingleOrDefaultAsync(i => i.RunId == cursor, cancellation);
                if (inherited is null)
                {
                    break;
                }

                if (inherited.Kind == SourceInheritanceKind.Repair)
                {
                    var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == run.JobId &&
                        j.Kind == RepairCycleHandler.JobKind, cancellation) ?? throw new DomainException(ErrorCode.SourceChanged);
                    var binding = Read(job);
                    if (binding.ProjectId != project.Value || binding.ChildRunId != cursor ||
                        binding.ParentRunId != inherited.ParentRunId || binding.ParentSourceSha256 != inherited.SourceSha256 ||
                        binding.Digest() != job.BindingSha256 || binding.PlanSha256 != run.PlanSha256 ||
                        binding.SpecificationSha256 != run.SpecificationSha256 || binding.ArchitectureSha256 != run.ArchitectureSha256)
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    var child = await EfEngineeringVerificationReader.ReadAsync(db, project, cursor, cancellation);
                    if (job.State == JobState.Succeeded && child.LineageSha256 is null)
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    attempts.Add(new(job.Id.Value, binding.ParentRunId, cursor, binding.ProposalId, binding.Digest(),
                        binding.ParentSourceSha256, child.LineageSha256, job.State.ToString(), run.Strategy, binding.AuthorizedPaths));
                    jobs.Add(job);
                }

                cursor = inherited.ParentRunId;
            }

            attempts.Reverse();
            jobs.Reverse();
            if (jobs.Count > 0)
            {
                var last = Read(jobs[^1]);
                if (last.ChildRunId != runId)
                {
                    refusal = "INHERITED_HISTORY_ONLY";
                }
                else if (last.DelegatedOrigin is { Lineage: { } origin } delegated)
                {
                    var authority = await EfLineageRepairStore.FindAsync(db, project, delegated.GrantId, cancellation);
                    authorizationId = authority.Id;
                    var cycles = await LineageRepairEvidence.ReadCyclesAsync(db, authority, cancellation, origin.Admission);
                    if (cycles[^1].JobId != jobs[^1].Id.Value)
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    var approval = authority.Approval();
                    convergence = LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, cycles);
                    if (authority.RevokedUtc is not null)
                    {
                        refusal = "AUTHORIZATION_REVOKED";
                    }
                }
                else if (jobs.Count <= RepairRecovery.Budget &&
                    jobs.All(j => Read(j).DelegatedOrigin?.Lineage is null) &&
                    jobs.Zip(jobs.Skip(1)).All(pair => Read(pair.First).ChildRunId == Read(pair.Second).ParentRunId))
                {
                    advisory = await EfRepairRecoveryStore.ExactHistoryAsync(db, project, jobs, cancellation);
                }
                else
                {
                    refusal = "MIXED_AUTHORIZATION_HISTORY";
                }
            }
            else
            {
                advisory = new([], false, []);
            }
        }
        catch (DomainException error)
        {
            // A partial or damaged receipt must not be reported as completed convergence.
            attempts.Clear();
            convergence = null;
            advisory = null;
            refusal = error.Error.Code;
        }

        var progress = new RunRepairProgress(project.Value, runId, issues.SourceSha256!, source.LineageSha256,
            issues.CurrentSource, attempts, advisory, authorizationId, convergence, refusal);
        await transaction.CommitAsync(cancellation);
        return new(source, issues, progress);
    }

    private static RepairCycleBinding Read(Job job) =>
        JsonSerializer.Deserialize<RepairCycleJob>(job.PayloadJson, Json)?.Binding ?? throw new DomainException(ErrorCode.SourceChanged);
}
