using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Optional metadata is written inside the artifact transaction but after its authoritative
/// changes. Failure rolls back only the optional savepoint; no replay or change to the artifact.</summary>
internal static class EfOptionalArtifactReceipt
{
    internal const string Kind = "ObservatoryArtifactSaved";

    internal static async Task TryAppendAsync(AppDbContext context, ProjectId project, ActivityEvent row,
        CancellationToken cancellation)
    {
        using var timing = Ao4PerformanceDiagnostics.Start("artifact.receipt.persist");
        if (row.ProjectId != project || row.Kind != Kind)
        {
            return;
        }

        var transaction = context.Database.CurrentTransaction;
        if (transaction is null || !transaction.SupportsSavepoints)
        {
            return;
        }

        const string savepoint = "ao4_optional_artifact";
        // If creation fails, no optional write has occurred; the authoritative commit remains the caller's decision.
        try
        {
            using var savepointTiming = Ao4PerformanceDiagnostics.Start("artifact.receipt.savepoint-create");
            await transaction.CreateSavepointAsync(savepoint, cancellation);
        }
        catch (Exception)
        {
            return;
        }

        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            budget.CancelAfter(TimeSpan.FromSeconds(1));
            using var matchTiming = Ao4PerformanceDiagnostics.Start("artifact.receipt.match");
            var lease = await MatchLeaseAsync(context, row, budget.Token);
            matchTiming?.Stop();
            if (lease is not null)
            {
                using var saveTiming = Ao4PerformanceDiagnostics.Start("artifact.receipt.save");
                ActivityLog.Append(context, row);
                await context.SaveChangesAsync(budget.Token);
            }
        }
        catch (Exception)
        {
            // Never retry an ambiguous insert. If rollback itself fails, the enclosing
            // authoritative transaction cannot be certified and must fail closed.
            using var rollbackTiming = Ao4PerformanceDiagnostics.Start("artifact.receipt.savepoint-rollback");
            await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
            context.Entry(row).State = EntityState.Detached;
        }

        using var releaseTiming = Ao4PerformanceDiagnostics.Start("artifact.receipt.savepoint-release");
        await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
    }

    internal static async Task<InferenceLease?> MatchLeaseAsync(AppDbContext context, ActivityEvent row,
        CancellationToken cancellation)
    {
        if (row.Kind != Kind || row.Origin != ActivityOrigin.HostObservation ||
            row.ReferenceType != "ObservatoryArtifact" || !HexId.IsValid(row.ReferenceId) ||
            row.Model is null || row.ToActor is not null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(row.PayloadJson);
        var payload = document.RootElement;
        if (payload.GetProperty("schemaVersion").GetInt32() != 1 ||
            !HexId.IsValid(payload.GetProperty("invocationId").GetString()) ||
            !Sha256Hex.IsValid(payload.GetProperty("referenceSha256").GetString()) ||
            !Sha256Hex.IsValid(payload.GetProperty("artifactSha256").GetString()) ||
            payload.GetProperty("round").GetInt32() <= 0 || payload.GetProperty("attempt").GetInt32() <= 0)
        {
            return null;
        }

        var operation = payload.GetProperty("operation").GetString();
        var artifact = payload.GetProperty("artifactType").GetString();
        var allowed = (operation, artifact, row.Actor) switch
        {
            ("ProductOwnerInterview", "InterviewMessage", ActivityActor.ProductOwner) => true,
            ("ProductOwnerSpecification", "Specification", ActivityActor.ProductOwner) => true,
            ("SolutionArchitectRecommendation", "ArchitectureDecision", ActivityActor.SolutionArchitect) => true,
            ("TechnicalLeadPlan", "ImplementationPlan", ActivityActor.TechnicalLead) => true,
            ("TechnicalLeadReorganization", "WorkPlanRevision", ActivityActor.TechnicalLead) => true,
            ("DraftManifest", "DraftManifestDecision", ActivityActor.SoftwareEngineer) => true,
            ("DraftFile", "DraftFile", ActivityActor.SoftwareEngineer) => true,
            ("HtmlPreview", "HtmlArtifact", ActivityActor.SoftwareEngineer) => true,
            _ => false,
        };
        if (!allowed)
        {
            return null;
        }

        using var queryTiming = Ao4PerformanceDiagnostics.Start("artifact.receipt.lease-query");
        var lease = await context.InferenceLeases.AsNoTracking().SingleOrDefaultAsync(l =>
            l.ProjectId == row.ProjectId && l.Id == row.ReferenceId && l.Model == row.Model &&
            l.SourceSha256 == row.SourceSha256 && l.State == InferenceLeaseState.ResponseAccepted, cancellation);
        queryTiming?.Stop();
        if (lease is null || ActivityActors.From(lease.Role) != row.Actor ||
            Sha256Hex.Of(lease.ReferenceId).Value != payload.GetProperty("referenceSha256").GetString() ||
            lease.ModelDigest != payload.GetProperty("modelDigest").GetString() ||
            lease.ResponseSha256 != payload.GetProperty("responseSha256").GetString())
        {
            return null;
        }

        return lease;
    }
}
