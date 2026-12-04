using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Reads existing engineering provenance and source writes; never creates retrospective evidence.</summary>
internal sealed class EfObservatorySourceWriteReader(IDbContextFactory<AppDbContext> contexts) : IObservatorySourceWriteReader
{
    public async Task<ObservatorySourceWrite?> ReadAsync(ProjectId project, string leaseId, CancellationToken cancellation)
    {
        _ = HexId.Require(leaseId);
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var row = await (from proof in context.EngineeringSourceProvenance
                         join run in context.EngineeringRuns on proof.RunId equals run.Id
                         join write in context.EngineeringSourceWrites on proof.LeaseId equals write.LeaseId
                         where run.ProjectId == project && proof.LeaseId == leaseId && write.RunId == run.Id
                         select new { Proof = proof, Run = run, Write = write }).SingleOrDefaultAsync(cancellation);
        if (row is null)
        {
            return null;
        }

        var proof = row.Proof;
        var write = row.Write;
        var accepted = await EfInferenceLeaseStore.AcceptedEngineeringAsync(context, project, row.Run.Id, cancellation);
        var lease = accepted.SingleOrDefault(l => l.LeaseId == leaseId);
        if (lease is null || proof.PlanSha256 != row.Run.PlanSha256 || proof.BeforeSourceSha256 != write.BeforeSourceSha256 ||
            proof.AfterSourceSha256 != write.AfterSourceSha256 || lease.SourceSha256 != write.BeforeSourceSha256 ||
            lease.Model != row.Run.Model || lease.ReferenceId != EngineeringRunState.ReferenceFor(row.Run.Id, proof.WorkItemId) ||
            !Sha256Hex.IsValid(proof.PlanSha256) || !Sha256Hex.IsValid(proof.BeforeSourceSha256) ||
            !Sha256Hex.IsValid(proof.AfterSourceSha256) || !Sha256Hex.IsValid(proof.ChangesSha256) ||
            !Sha256Hex.IsValid(lease.ModelDigest) || !Sha256Hex.IsValid(lease.ResponseSha256))
        {
            return null;
        }

        await transaction.CommitAsync(cancellation);
        return new ObservatorySourceWrite(write.Sequence, row.Run.Id, proof.WorkItemId, leaseId, proof.PlanSha256,
            proof.BeforeSourceSha256, proof.AfterSourceSha256, proof.ChangesSha256, lease.ModelDigest, lease.ResponseSha256);
    }
}
