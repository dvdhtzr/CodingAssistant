using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Reconstructs the durable authorization's actual job chain; never trusts client-reported progress.</summary>
internal static class LineageRepairEvidence
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task RequireRootAsync(AppDbContext db, LineageRepairAuthorization row, CancellationToken cancellation)
    {
        var epochs = await db.LineageCoordinationEpochs.Where(e => e.AuthorizationId == row.Id && e.ProjectId == row.ProjectId)
            .OrderBy(e => e.Admission).ToListAsync(cancellation);
        await RequireRootCoreAsync(db, row, epochs.FirstOrDefault()?.Receipt(), cancellation);
        if (epochs.Count > 0)
        {
            var entries = row.Admissions();
            var active = epochs[^1].Receipt();
            if (epochs.Count > 8 || active.Admission != epochs.Count || entries.Count < active.Admission ||
                entries.Count > active.Admission + 1 || (entries.Count == active.Admission + 1 &&
                    entries[^1].SessionId != active.ChildSessionId))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var session = await EfCollaborationStore.FindAsync(db, row.ProjectId, active.ChildSessionId, cancellation);
            session.RequireAwaitingDecision(1);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, row.ProjectId, active.Child.RunId, cancellation);
            var delegation = await EfDelegationStore.LoadAsync(db, row.ProjectId, cancellation);
            session.RequireCurrent(CollaborationBinding.Capture(source.State, source.LineageSha256, true, delegation));
            if (session.Binding() != active.Child)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }
    }

    // Historical approval remains pinned to the original epoch and exact source. Only a separately
    // reconstructed persisted handoff can account for retiring that epoch; it grants no write permission.
    internal static Task RequireHistoricalRootAsync(AppDbContext db, LineageRepairAuthorization row,
        LineageCoordinationHandoff handoff, CancellationToken cancellation) =>
        RequireRootCoreAsync(db, row, handoff, cancellation);

    private static async Task RequireRootCoreAsync(AppDbContext db, LineageRepairAuthorization row,
        LineageCoordinationHandoff? handoff, CancellationToken cancellation)
    {
        row.RequireActive();
        var approval = row.Approval();
        var scope = approval.Scope.Root;
        var session = await EfCollaborationStore.FindAsync(db, row.ProjectId, row.RootSessionId, cancellation);
        if (handoff is null)
        {
            session.RequireAwaitingDecision(row.RootSessionRevision);
        }
        var source = await EfEngineeringVerificationReader.ReadAsync(db, row.ProjectId, scope.Source.RunId, cancellation);
        var delegation = await EfDelegationStore.LoadAsync(db, row.ProjectId, cancellation);
        // Historical root is allowed only when the exact ledger child is still latest.
        var current = CollaborationBinding.Capture(source.State, source.LineageSha256, true, delegation);
        DelegatedRepairGrantBinding binding;
        if (handoff is null)
        {
            binding = DelegatedRepairGrantBinding.Preview(row.Id, session, current, delegation, source.State, scope.AllowedPaths);
        }
        else
        {
            if (handoff.AuthorizationSha256 != row.ApprovalSha256 || handoff.PreviousSessionId != row.RootSessionId ||
                handoff.PreviousSessionRevision != row.RootSessionRevision || handoff.Parent != scope.Source ||
                session.State != CollaborationSessionState.Continued || session.Revision != row.RootSessionRevision + 1)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            session.RequireCurrent(current);
            delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.RequestRepair, current.PolicyRevision, current.PolicySha256);
            delegation.Authorize(AgentRole.SoftwareEngineer, DelegatedOperation.WriteSource, current.PolicyRevision, current.PolicySha256);
            if (scope.AllowedPaths.Any(path => !source.State.Sources.Any(file => file.Path == path)))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            binding = new(row.Id, session.Id, row.RootSessionRevision, session.BindingSha256, current, scope.AllowedPaths);
        }
        if (binding.Digest() != scope.Digest())
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var expectedLatest = row.Admissions().LastOrDefault()?.ChildRunId ?? scope.Source.RunId;
        var latest = await db.EngineeringRuns.Where(r => r.ProjectId == row.ProjectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        if (latest != expectedLatest)
        {
            throw new DomainException(ErrorCode.StaleSourceRun);
        }

        var proposal = await EfRepairProposalStore.FindAsync(db, row.ProjectId, approval.ProposalId, cancellation);
        await EfDelegatedTriageStore.RequireReceiptsAsync(db, proposal, cancellation);
        if (proposal.SnapshotSha256 != approval.ProposalSha256 || proposal.TriageSha256 != approval.TriageSha256 ||
            proposal.Revision != approval.TriageRevision)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (row.Admissions().Count == 0)
        {
            await EfRepairProposalStore.RequireCurrentProposalAsync(db, proposal, cancellation);
        }
    }

    internal static async Task<LineageConvergenceDecision> ReadAsync(AppDbContext db, LineageRepairAuthorization row,
        CancellationToken cancellation)
    {
        var approval = row.Approval();
        var evidence = await ReadCyclesAsync(db, row, cancellation);
        return LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, evidence);
    }

    internal static async Task<IReadOnlyList<LineageCycleEvidence>> ReadCyclesAsync(AppDbContext db,
        LineageRepairAuthorization row, CancellationToken cancellation, int? throughAdmission = null)
    {
        var approval = row.Approval();
        var scope = approval.Scope;
        var evidence = new List<LineageCycleEvidence>();
        var remaining = approval.InitialConcerns.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var admissions = row.Admissions();
        if (throughAdmission is { } limit && (limit < 1 || limit > admissions.Count))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        foreach (var admission in admissions.Take(throughAdmission ?? admissions.Count))
        {
            var cycle = await db.Jobs.SingleOrDefaultAsync(j => j.Id == JobId.Parse(admission.JobId) &&
                j.ProjectId == row.ProjectId && j.Kind == RepairCycleHandler.JobKind, cancellation)
                ?? throw new DomainException(ErrorCode.SourceChanged);
            var binding = JsonSerializer.Deserialize<RepairCycleJob>(cycle.PayloadJson, Json)?.Binding
                ?? throw new DomainException(ErrorCode.SourceChanged);
            var origin = binding.DelegatedOrigin;
            if (cycle.BindingSha256 != admission.BindingSha256 || binding.Digest() != admission.BindingSha256 ||
                binding.ParentRunId != admission.ParentRunId || binding.ChildRunId != admission.ChildRunId ||
                origin is not { Lineage: { } lineageOrigin } || origin.GrantId != row.Id || lineageOrigin.AuthoritySha256 != row.ApprovalSha256 ||
                lineageOrigin.Admission != admission.Number || origin.SessionId != admission.SessionId ||
                origin.SessionRevision != admission.SessionRevision)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var continuation = admission.Number > 1
                ? await LineageContinuationHistory.RequireAsync(db, row, admission, binding, evidence, cancellation)
                : null;

            var run = await db.EngineeringRuns.SingleOrDefaultAsync(r => r.Id == binding.ChildRunId &&
                r.ProjectId == row.ProjectId, cancellation) ?? throw new DomainException(ErrorCode.SourceChanged);
            var inheritance = await db.EngineeringSourceInheritance.SingleOrDefaultAsync(i => i.RunId == run.Id, cancellation);
            if (run.JobId != cycle.Id || run.Strategy != admission.Strategy || run.PlanSha256 != binding.PlanSha256 ||
                run.SpecificationSha256 != binding.SpecificationSha256 || run.ArchitectureSha256 != binding.ArchitectureSha256 ||
                run.Model != binding.Model || inheritance is not { Kind: SourceInheritanceKind.Repair } ||
                inheritance.ParentRunId != binding.ParentRunId || inheritance.SourceSha256 != binding.ParentSourceSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            CollaborationBinding? child = null;
            string? recheckId = null;
            string? recheckBinding = null;
            string? verdictHash = null;
            JobState? recheckState = null;
            IReadOnlyList<LineageConcern>? concerns = null;
            if (cycle.State == JobState.Succeeded)
            {
                // Avoid a diagnostic/lineage dependency cycle: this read reconstructs source provenance,
                // not diagnostic eligibility. The final diagnostic reader independently checks this chain.
                var source = await EfEngineeringVerificationReader.ReadAsync(db, row.ProjectId, run.Id, cancellation,
                    includeSourceDiagnostic: false);
                if (source.LineageSha256 is null || !source.State.HasReviewableSource)
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                child = scope.Root.Source with
                {
                    RunId = run.Id,
                    SourceSha256 = source.State.SourceFingerprint(),
                    LineageSha256 = source.LineageSha256,
                };
                var recheck = await db.RepairRechecks.SingleOrDefaultAsync(r => r.ProjectId == row.ProjectId &&
                    r.CycleId == cycle.Id, cancellation);
                if (recheck is not null)
                {
                    var job = await db.Jobs.SingleAsync(j => j.ProjectId == row.ProjectId && j.Id == recheck.Id &&
                        j.Kind == RepairRecheckHandler.JobKind, cancellation);
                    recheckId = job.Id.Value;
                    recheckState = job.State;
                    recheckBinding = job.BindingSha256;
                    if (job.BindingSha256 != recheck.BindingSha256 || Sha256Hex.Of(job.PayloadJson).Value != job.BindingSha256 ||
                        JsonSerializer.Deserialize<RepairRecheckJob>(job.PayloadJson, Json) is not { } payload ||
                        payload.CycleId != cycle.Id.Value || payload.CycleBindingSha256 != binding.Digest() ||
                        payload.ChildSourceSha256 != child.SourceSha256 || payload.ChildLineageSha256 != child.LineageSha256)
                    {
                        throw new DomainException(ErrorCode.SourceChanged);
                    }

                    if (job.State == JobState.Succeeded)
                    {
                        if (recheck.VerdictsJson is null || Sha256Hex.Of(recheck.VerdictsJson).Value != recheck.VerdictsSha256)
                        {
                            throw new DomainException(ErrorCode.SourceChanged);
                        }

                        var proposal = await EfRepairProposalStore.FindAsync(db, row.ProjectId, binding.ProposalId, cancellation);
                        if (proposal.SnapshotSha256 != binding.ProposalSha256 || proposal.TriageSha256 != binding.TriageSha256 ||
                            proposal.Revision != binding.TriageRevision)
                        {
                            throw new DomainException(ErrorCode.SourceChanged);
                        }

                        await EfRepairCycleStore.RequirePinnedProposalAsync(db, proposal, cancellation);
                        var findings = JsonSerializer.Deserialize<List<RepairRecheckFindingView>>(recheck.VerdictsJson, Json)
                            ?? throw new DomainException(ErrorCode.SourceChanged);
                        await LineageRecheckEvidence.ValidateStoredAsync(db, job, binding, source.State.Sources,
                            proposal, findings, cancellation);
                        // An opted-in new concern becomes outstanding only from a successfully reconstructed
                        // continuation and recheck. Findings from non-selected work stay open, never disappear.
                        foreach (var additional in continuation?.AdditionalConcerns ?? [])
                        {
                            if (!scope.AllowInScopeAdditionalConcerns ||
                                !scope.Root.AllowedPaths.Contains(additional.Path, StringComparer.Ordinal) ||
                                !remaining.TryAdd(additional.Id, additional))
                            {
                                throw new DomainException(ErrorCode.SourceChanged);
                            }
                        }

                        foreach (var concern in EfRepairRecoveryStore.ClassifiedBlocking(proposal))
                        {
                            var matching = proposal.Snapshot().Findings.Where(f => EfRepairRecoveryStore.ConcernKey(f.Finding) == concern.Key);
                            if (matching.All(f => findings.Any(v => v.ReviewId == f.Reference.ReviewId &&
                                v.Path == f.Reference.Path && v.FindingIndex == f.Reference.FindingIndex &&
                                v.Origin == f.Finding.Origin && v.Gate == RepairRecheckGate.Passed && v.Verdict == "Addressed")))
                            {
                                remaining.Remove(concern.Key);
                            }
                            else
                            {
                                remaining[concern.Key] = new LineageConcern(concern.Key, concern.Value.Path);
                            }
                        }

                        verdictHash = recheck.VerdictsSha256;
                        concerns = remaining.Values.ToArray();
                    }
                }
            }

            evidence.Add(new(admission.Number, cycle.Id.Value, scope.Digest(), binding, admission.BindingSha256,
                admission.Strategy, cycle.State, child, recheckId, recheckBinding, verdictHash, recheckState, concerns));
        }

        return evidence;
    }
}
