using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Exact bounded historical readback of an ordinary artifact save. No authority,
/// paths, prompts, response text or source content are returned.</summary>
internal sealed class EfObservatoryArtifactReader(IDbContextFactory<AppDbContext> contexts) : IObservatoryArtifactReader
{
    public async Task<ObservatoryArtifactReceipt?> ReadAsync(ProjectId project, string invocationId, string leaseId,
        CancellationToken cancellation)
    {
        if (!HexId.IsValid(invocationId) || !HexId.IsValid(leaseId))
        {
            return null;
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);
        var receipts = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == project &&
            e.Kind == EfOptionalArtifactReceipt.Kind && e.ReferenceId == leaseId).Take(2).ToArrayAsync(cancellation);
        if (receipts.Length != 1)
        {
            return null;
        }

        var row = receipts[0];
        try
        {
            var lease = await EfOptionalArtifactReceipt.MatchLeaseAsync(db, row, cancellation);
            using var document = JsonDocument.Parse(row.PayloadJson);
            var payload = document.RootElement;
            if (lease is null || payload.GetProperty("invocationId").GetString() != invocationId)
            {
                return null;
            }

            var round = payload.GetProperty("round").GetInt32();
            var attempt = payload.GetProperty("attempt").GetInt32();
            var operation = payload.GetProperty("operation").GetString()!;
            var referenceHash = payload.GetProperty("referenceSha256").GetString()!;
            var type = payload.GetProperty("artifactType").GetString()!;
            var id = payload.GetProperty("artifactId").GetString()!;
            var hash = payload.GetProperty("artifactSha256").GetString()!;
            if (!await MatchInvocationAsync(db, row, invocationId, leaseId, round, attempt, operation, referenceHash, cancellation) ||
                !await MatchArtifactAsync(db, lease, row.ReferenceSequence, type, id, hash, cancellation))
            {
                return null;
            }

            var handoffs = await HandoffsAsync(db, row, type, id, cancellation);
            var result = new ObservatoryArtifactReceipt(project.Value, invocationId, round, attempt, leaseId, operation,
                row.Actor.ToString(), lease.Model, referenceHash, lease.SourceSha256, lease.ModelDigest, lease.ResponseSha256,
                row.Sequence, type, id, row.ReferenceSequence, hash,
                type == "DraftManifestDecision" ? "PersistedManifestDecision" : "PersistedArtifact", handoffs);
            await transaction.CommitAsync(cancellation);
            return result;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or DomainException)
        {
            return null;
        }
    }

    private static async Task<bool> MatchInvocationAsync(AppDbContext db, ActivityEvent receipt, string invocationId,
        string leaseId, int round, int attempt, string operation, string referenceHash, CancellationToken cancellation)
    {
        var rows = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == receipt.ProjectId &&
            e.Kind == "ObservatoryInvocationObserved" && e.ReferenceType == "ObservatoryInvocation" &&
            e.ReferenceId == invocationId).OrderBy(e => e.Sequence).Take(201).ToArrayAsync(cancellation);
        if (rows.Length is 0 or > 200)
        {
            return false;
        }

        long start = 0, link = 0, accepted = 0;
        var terminalCount = 0;
        var initialCount = 0;
        foreach (var row in rows)
        {
            if (row.Actor != receipt.Actor || row.Model != receipt.Model || row.SourceSha256 != receipt.SourceSha256 ||
                row.Origin != ActivityOrigin.HostObservation || row.Sequence >= receipt.Sequence)
            {
                return false;
            }

            using var document = JsonDocument.Parse(row.PayloadJson);
            var payload = document.RootElement;
            var identity = payload.GetProperty("operation");
            if (payload.GetProperty("schemaVersion").GetInt32() != 1 || identity.GetProperty("id").GetString() != operation ||
                identity.GetProperty("path").GetString() != "Pipeline" ||
                identity.GetProperty("referenceSha256").GetString() != referenceHash)
            {
                return false;
            }

            var stage = payload.GetProperty("stage").GetString();
            if (stage == "InvocationStarted")
            {
                initialCount++;
            }

            if (stage is "CandidateAccepted" or "InvocationStopped" or "InvocationCancelled")
            {
                terminalCount++;
            }

            if (payload.GetProperty("round").GetInt32() != round)
            {
                continue;
            }

            if (payload.GetProperty("attempt").GetInt32() != attempt)
            {
                return false;
            }

            switch (stage)
            {
                case "RoundStarted":
                    if (start != 0)
                    {
                        return false;
                    }

                    start = row.Sequence;
                    break;
                case "LeaseLinked":
                    if (link != 0 || payload.GetProperty("leaseId").GetString() != leaseId)
                    {
                        return false;
                    }

                    link = row.Sequence;
                    break;
                case "CandidateAccepted":
                    if (accepted != 0)
                    {
                        return false;
                    }

                    accepted = row.Sequence;
                    break;
            }
        }

        return initialCount == 1 && terminalCount == 1 && start > 0 && start < link && link < accepted &&
            rows[^1].Sequence == accepted;
    }

    private static async Task<bool> MatchArtifactAsync(AppDbContext db, InferenceLease lease, long? ordinal,
        string type, string id, string hash, CancellationToken cancellation)
    {
        var project = lease.ProjectId;
        if (ordinal is <= 0 or > int.MaxValue)
        {
            return false;
        }

        switch (type)
        {
            case "InterviewMessage":
                if (id != project.Value || ordinal is null || !lease.ReferenceId.StartsWith("interview:", StringComparison.Ordinal))
                {
                    return false;
                }

                var message = await db.InterviewMessages.AsNoTracking().SingleOrDefaultAsync(m =>
                    m.ProjectId == project && m.Sequence == ordinal && m.Speaker == InterviewSpeaker.Assistant, cancellation);
                return message is not null &&
                    (lease.ReferenceId == "interview:" + message.Sequence || lease.ReferenceId == "interview:" + (message.Sequence - 1)) &&
                    CanonicalJson.Hash(new { message.Sequence, message.Content, message.ChoiceKind, message.ChoiceOptionsJson }).Value == hash;
            case "Specification":
                return id == hash && ordinal is not null && lease.ReferenceId == "specification:" + ordinal &&
                    await db.Specifications.AnyAsync(s => s.ProjectId == project && s.Version == ordinal &&
                        s.Sha256 == hash && s.Model == lease.Model, cancellation);
            case "ArchitectureDecision":
                if (id != hash || ordinal is null)
                {
                    return false;
                }

                var decision = await db.ArchitectureDecisions.AsNoTracking().SingleOrDefaultAsync(d =>
                    d.ProjectId == project && d.Revision == ordinal && d.ProposalSha256 == hash, cancellation);
                return decision is not null && lease.ReferenceId == "architecture:" + decision.Topic + ":" + decision.Revision;
            case "ImplementationPlan":
                return id == hash && ordinal is not null && lease.ReferenceId == "plan:" + ordinal &&
                    await db.ImplementationPlans.AnyAsync(p => p.ProjectId == project && p.Revision == ordinal &&
                        p.PlanSha256 == hash && p.Model == lease.Model && p.ArchitectureSha256 == lease.SourceSha256, cancellation);
            case "WorkPlanRevision":
                if (!Sha256Hex.IsValid(id) || ordinal is null || lease.ReferenceId != "work-plan:" + (ordinal - 1))
                {
                    return false;
                }

                var revision = await db.WorkPlanRevisions.AsNoTracking().SingleOrDefaultAsync(r =>
                    r.ProjectId == project && r.PlanSha256 == id && r.Revision == ordinal, cancellation);
                return revision is not null &&
                    CanonicalJson.Hash(JsonSerializer.Deserialize<WorkPlanPackage[]>(revision.PackagesJson)).Value == hash;
            case "DraftManifestDecision":
            case "DraftFile":
                if (!HexId.IsValid(id) || ordinal is null ||
                    !await db.ProjectDrafts.AnyAsync(d => d.ProjectId == project && d.Id == id && d.Model == lease.Model, cancellation))
                {
                    return false;
                }

                var note = await db.ProjectDraftEvents.AsNoTracking().SingleOrDefaultAsync(e =>
                    e.DraftId == id && e.Sequence == ordinal, cancellation);
                if (type == "DraftManifestDecision")
                {
                    // The legacy draft stores the PlanAccepted note, not the full manifest.
                    return lease.ReferenceId == "draft:" + id && note?.Kind == "PlanAccepted";
                }

                var prefix = "draft:" + id + ":";
                if (note is null || note.Kind != "FileSaved" || !lease.ReferenceId.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return false;
                }

                var path = lease.ReferenceId[prefix.Length..];
                return note.Detail.StartsWith(path + " saved (", StringComparison.Ordinal) &&
                    await db.ProjectDraftFiles.AnyAsync(f => f.DraftId == id && f.Path == path && f.Sha256 == hash, cancellation);
            case "HtmlArtifact":
                return ordinal is null && HexId.IsValid(id) && lease.ReferenceId == "html-preview" &&
                    await db.HtmlArtifacts.AnyAsync(a => a.ProjectId == project && a.Id == id && a.Model == lease.Model &&
                        a.Sha256 == hash, cancellation);
            default:
                return false;
        }
    }

    private static async Task<IReadOnlyList<ObservatoryArtifactHandoff>> HandoffsAsync(AppDbContext db, ActivityEvent receipt,
        string type, string id, CancellationToken cancellation)
    {
        if (type is not ("Specification" or "ArchitectureDecision" or "ImplementationPlan" or "WorkPlanRevision"))
        {
            return [];
        }

        var referenceType = type == "WorkPlanRevision" ? "ImplementationPlan" : type;
        var rows = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == receipt.ProjectId &&
            e.ReferenceType == referenceType && e.ReferenceId == id && e.ReferenceSequence == receipt.ReferenceSequence &&
            (e.Kind == "SpecificationHandoff" || e.Kind == "ArchitectureProposalSaved" || e.Kind == "PlanProposed" ||
                e.Kind == "PlanApproved" || e.Kind == "WorkPlanRevised")).OrderBy(e => e.Sequence).Take(11).ToArrayAsync(cancellation);
        if (rows.Length > 10)
        {
            return [];
        }

        return rows.Where(e => (type, e.Kind, e.Actor, e.ToActor, e.Origin) switch
            {
                ("Specification", "SpecificationHandoff", ActivityActor.ProductOwner, ActivityActor.SolutionArchitect, ActivityOrigin.HostObservation)
                    => e.Model == receipt.Model && e.Sequence > receipt.Sequence,
                ("ArchitectureDecision", "ArchitectureProposalSaved", ActivityActor.SolutionArchitect, ActivityActor.HumanOwner, ActivityOrigin.HostObservation)
                    => e.Model == receipt.Model && e.Sequence < receipt.Sequence,
                ("ImplementationPlan", "PlanProposed", ActivityActor.TechnicalLead, ActivityActor.HumanOwner, ActivityOrigin.HostObservation)
                    => e.Model == receipt.Model && e.Sequence < receipt.Sequence,
                ("ImplementationPlan", "PlanApproved", ActivityActor.HumanOwner, ActivityActor.TechnicalLead, ActivityOrigin.HostObservation)
                    => e.Sequence > receipt.Sequence,
                ("WorkPlanRevision", "WorkPlanRevised", ActivityActor.TechnicalLead, ActivityActor.HumanOwner, ActivityOrigin.AgentProposal)
                    => e.Model == receipt.Model && e.Sequence > receipt.Sequence,
                _ => false,
            }).GroupBy(e => e.Kind).Where(g => g.Count() == 1).Select(g => g.Single())
            .OrderBy(e => e.Sequence).Select(e => new ObservatoryArtifactHandoff(e.Sequence, e.Kind, e.Actor.ToString(),
                e.ToActor!.Value.ToString())).ToArray();
    }
}
