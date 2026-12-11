using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Read existing committed metadata by explicit project, job and lease. Never reconstruct authorization,
/// infer from timing, disclose a rationale/path, or write to the authoritative workflow.</summary>
internal sealed class EfObservatoryLineageReader(IDbContextFactory<AppDbContext> contexts) : IObservatoryLineageReader
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ObservatoryLineageReceipt?> ReadAsync(ProjectId project, JobId jobId, string leaseId,
        CancellationToken cancellation)
    {
        _ = HexId.Require(leaseId);
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        try
        {
            var receipt = await ReadCoreAsync(db, project, jobId, leaseId, cancellation);
            await transaction.CommitAsync(cancellation);
            return receipt;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (DomainException)
        {
            return null;
        }
    }

    public async Task<ObservatoryOrdinaryRecheckReceipt?> ReadOrdinaryAsync(ProjectId project, JobId jobId, string leaseId,
        CancellationToken cancellation)
    {
        _ = HexId.Require(leaseId);
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        try
        {
            var row = await db.RepairRechecks.SingleOrDefaultAsync(r => r.ProjectId == project && r.Id == jobId, cancellation);
            var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == jobId, cancellation);
            if (row?.VerdictsJson is null || row.CompletedUtc is null || job is null || job.Kind != RepairRecheckHandler.JobKind ||
                job.BindingSha256 != row.BindingSha256 || Sha256Hex.Of(job.PayloadJson).Value != row.BindingSha256 ||
                Sha256Hex.Of(row.VerdictsJson).Value != row.VerdictsSha256)
            {
                return null;
            }

            var payload = JsonSerializer.Deserialize<RepairRecheckJob>(job.PayloadJson, Json);
            var cycle = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == row.CycleId, cancellation);
            if (payload is null || cycle is null || cycle.State != JobState.Succeeded ||
                payload.CycleId != row.CycleId.Value || cycle.BindingSha256 != payload.CycleBindingSha256)
            {
                return null;
            }

            var binding = JsonSerializer.Deserialize<RepairCycleJob>(cycle.PayloadJson, Json)?.Binding;
            if (binding is null || binding.DelegatedOrigin?.Lineage is not null || binding.ProjectId != project.Value ||
                binding.Digest() != cycle.BindingSha256)
            {
                return null;
            }

            var findings = JsonSerializer.Deserialize<List<RepairRecheckFindingView>>(row.VerdictsJson, Json);
            var matches = findings?.Where(v => v.Observation?.LeaseId == leaseId).ToArray();
            if (findings is null || matches is not { Length: > 0 })
            {
                return null;
            }

            var first = matches[0];
            var proof = first.Observation!;
            if (first.Origin is not ("LeadSoftwareEngineer" or "QaEngineer") ||
                matches.Any(v => v.Observation != proof || v.Origin != first.Origin || v.Path != first.Path ||
                    v.Gate != RepairRecheckGate.Passed || v.State != "Open" ||
                    v.Verdict is not ("Addressed" or "NotAddressed" or "UnableToDetermine")))
            {
                return null;
            }

            var groups = findings.Where(v => v.Gate == RepairRecheckGate.Passed && v.Origin == first.Origin)
                .Select(v => v.Path).Distinct(StringComparer.Ordinal).Count();
            var batch = findings.Where(v => v.Gate == RepairRecheckGate.Passed && v.Origin == first.Origin &&
                v.Path == first.Path).ToArray();
            var reference = OrdinaryRecheckReference.For(binding.ChildRunId, jobId, first.Origin, first.Path, groups);
            var role = Enum.Parse<AgentRole>(first.Origin);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, project, binding.ChildRunId, cancellation,
                includeSourceDiagnostic: false);
            if (batch.Length != matches.Length || proof.ReferenceSha256 != Sha256Hex.Of(reference).Value ||
                proof.SourceSha256 != source.State.SourceFingerprint() || proof.ChildLineageSha256 != source.LineageSha256 ||
                !Sha256Hex.IsValid(proof.ChildLineageSha256) || !Sha256Hex.IsValid(proof.ModelDigest) ||
                !Sha256Hex.IsValid(proof.ResponseSha256) ||
                !await db.InferenceLeases.AnyAsync(l => l.ProjectId == project && l.Id == leaseId &&
                    l.Role == role && l.ReferenceId == reference && l.SourceSha256 == proof.SourceSha256 &&
                    l.Model == proof.Model && l.ModelDigest == proof.ModelDigest && l.ResponseSha256 == proof.ResponseSha256 &&
                    l.State == InferenceLeaseState.ResponseAccepted && l.StartedUtc >= job.CreatedUtc, cancellation))
            {
                return null;
            }

            await transaction.CommitAsync(cancellation);
            return new(jobId.Value, cycle.Id.Value, leaseId, first.Origin, proof.Model, proof.ReferenceSha256,
                proof.ModelDigest, proof.ResponseSha256, proof.SourceSha256, proof.ChildLineageSha256,
                row.VerdictsSha256!, job.State.ToString(), matches.Select(v =>
                    new ObservatoryRecheckOccurrence(v.ReviewId, v.FindingIndex, Sha256Hex.Of(v.Path).Value, v.Verdict)).ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
        catch (DomainException)
        {
            return null;
        }
    }

    private static async Task<ObservatoryLineageReceipt?> ReadCoreAsync(AppDbContext db, ProjectId project, JobId jobId,
        string leaseId, CancellationToken cancellation)
    {
        var row = await db.RepairRechecks.SingleOrDefaultAsync(r => r.ProjectId == project && r.Id == jobId, cancellation);
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == jobId, cancellation);
        if (row?.VerdictsJson is null || row.CompletedUtc is null || job is null || job.Kind != RepairRecheckHandler.JobKind ||
            job.Attempt != 1 || job.BindingSha256 != row.BindingSha256 ||
            Sha256Hex.Of(job.PayloadJson).Value != row.BindingSha256 || Sha256Hex.Of(row.VerdictsJson).Value != row.VerdictsSha256)
        {
            return null;
        }

        var payload = JsonSerializer.Deserialize<RepairRecheckJob>(job.PayloadJson, Json);
        var cycle = await db.Jobs.SingleOrDefaultAsync(j => j.ProjectId == project && j.Id == row.CycleId, cancellation);
        if (payload is null || payload.CycleId != row.CycleId.Value || cycle is null ||
            cycle.State != JobState.Succeeded || cycle.BindingSha256 != payload.CycleBindingSha256 ||
            !Sha256Hex.IsValid(payload.ChildSourceSha256) || !Sha256Hex.IsValid(payload.ChildLineageSha256))
        {
            return null;
        }

        var binding = JsonSerializer.Deserialize<RepairCycleJob>(cycle.PayloadJson, Json)?.Binding;
        if (binding?.DelegatedOrigin is not { Lineage: { } lineage } origin || binding.ProjectId != project.Value ||
            binding.Digest() != cycle.BindingSha256)
        {
            return null;
        }

        var verdicts = JsonSerializer.Deserialize<List<RepairRecheckFindingView>>(row.VerdictsJson, Json);
        var matches = verdicts?.Where(v => v.Receipt?.LeaseId == leaseId).ToArray();
        if (matches is not { Length: 1 })
        {
            return null;
        }

        var finding = matches[0];
        var receipt = finding.Receipt!;
        if (finding.Gate != RepairRecheckGate.Passed || finding.State != "Open" ||
            finding.Verdict is not ("Addressed" or "NotAddressed" or "UnableToDetermine") ||
            finding.Origin is not ("LeadSoftwareEngineer" or "QaEngineer") ||
            !LineageRecheckProtocol.ValidRationale(receipt.Rationale) ||
            !Sha256Hex.IsValid(receipt.ModelDigest) || !Sha256Hex.IsValid(receipt.ResponseSha256))
        {
            return null;
        }

        var reference = LineageRecheckProtocol.ReferenceFor(jobId, binding, payload.ChildSourceSha256!,
            payload.ChildLineageSha256!, finding.ReviewId, finding.FindingIndex, finding.Path, finding.Origin);
        var role = Enum.Parse<AgentRole>(finding.Origin);
        if (receipt.ProposalSha256 != LineageRecheckProtocol.Digest(reference, finding.Verdict, receipt.Rationale) ||
            !await db.InferenceLeases.AnyAsync(l => l.ProjectId == project && l.Id == leaseId &&
                l.ReferenceId == reference && l.Role == role && l.SourceSha256 == payload.ChildSourceSha256 &&
                l.Model == receipt.Model && l.ModelDigest == receipt.ModelDigest && l.ResponseSha256 == receipt.ResponseSha256 &&
                l.State == InferenceLeaseState.ResponseAccepted && l.StartedUtc >= job.CreatedUtc, cancellation))
        {
            return null;
        }

        ObservatoryLineageHandoff? handoff = null;
        var epoch = await db.LineageCoordinationEpochs.SingleOrDefaultAsync(e => e.ProjectId == project &&
            e.AuthorizationId == origin.GrantId && e.Admission == lineage.Admission, cancellation);
        if (epoch is not null)
        {
            var saved = epoch.Receipt();
            if (saved.RepairJobId == cycle.Id.Value && saved.RepairBindingSha256 == cycle.BindingSha256 &&
                saved.RecheckJobId == jobId.Value && saved.RecheckBindingSha256 == row.BindingSha256 &&
                saved.RecheckVerdictsSha256 == row.VerdictsSha256 && saved.PreviousSessionId == origin.SessionId &&
                saved.Parent.RunId == binding.ParentRunId && saved.Parent.SourceSha256 == binding.ParentSourceSha256 &&
                saved.Parent.LineageSha256 == binding.ParentLineageSha256 && saved.Child.RunId == binding.ChildRunId &&
                saved.Child.SourceSha256 == payload.ChildSourceSha256 && saved.Child.LineageSha256 == payload.ChildLineageSha256)
            {
                handoff = new(epoch.ReceiptSha256, epoch.PreviousSessionId, epoch.ChildSessionId, epoch.Admission);
            }
        }

        return new(jobId.Value, cycle.Id.Value, leaseId, finding.Origin, receipt.Model, Sha256Hex.Of(reference).Value,
            receipt.ModelDigest, receipt.ResponseSha256, row.BindingSha256, row.VerdictsSha256!, receipt.ProposalSha256,
            binding.ParentRunId, binding.ParentSourceSha256, binding.ParentLineageSha256, binding.ChildRunId,
            payload.ChildSourceSha256!, payload.ChildLineageSha256!, finding.Verdict, job.State.ToString(), handoff);
    }
}
