using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Owner of the engineering-run tables, <c>engineering_messages</c> and <c>atlas_ledger</c>. The planning state
/// comes from the Planning module's own query on the same transaction, so every source save is checked against
/// the approvals in force when it commits.
/// </summary>
internal sealed partial class EfEngineeringStore(IDbContextFactory<AppDbContext> contexts,
    IContractAwareAdmissionGate? contractAwareGate = null) : IEngineeringStore, IQualifiedEngineerCommit
{
    private IDbContextFactory<AppDbContext> KnowledgeContexts => contexts;

    public async Task<EngineeringRunState> LoadAsync(ProjectId projectId, string runId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await LoadAsync(context, projectId, runId, cancellation);
    }

    public async Task<EngineeringRunState?> LatestAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        var runId = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        return runId is null ? null : await LoadAsync(context, projectId, runId, cancellation);
    }

    public async Task<EngineeringRunState> AdmitAsync(ProjectId projectId, Func<EngineeringAdmission, Task<EngineeringRunState>> admit,
        CancellationToken cancellation, BoundedGenerationAdmission? boundedAdmission = null)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        await RequireNoApprovedSourceCoordinationAsync(context, projectId, cancellation);
        var latest = await context.EngineeringRuns.Where(r => r.ProjectId == projectId)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Select(r => r.Id).FirstOrDefaultAsync(cancellation);
        var state = await admit(new EngineeringAdmission(await EfPlanningStore.LoadAsync(context, projectId, cancellation), latest,
            async runId =>
            {
                var previous = await LoadAsync(context, projectId, runId, cancellation);
                // A knowledge-authorized attempt cannot be continued under the ordinary
                // plan-only binding. Preserve its committed prefix as historical evidence.
                await EfKnowledgeJobAdmission.RequireOrdinaryResumeAsync(context, previous.Run, cancellation);
                if (previous.Run.JobId is { } previousJob && await context.CoordinationIntents.AnyAsync(i =>
                    i.ProjectId == projectId && i.JobId == previousJob.Value, cancellation))
                {
                    throw new DomainException(ErrorCode.DelegationNotAuthorized);
                }
                return previous;
            }));
        // Preparation markers alone are never authority. Both markers and a separately
        // installed owner-local gate are required for this narrowly scoped admission.
        var contractAwareSpecification = state.Planning.Specification?.Content.StartsWith(
            BoundedSourceDiagnostic.PreparationSpecificationPrefix, StringComparison.Ordinal) == true;
        var contractAwarePlan = state.Planning.LatestPlan?.Outline.TestStrategy.Contains(
            BoundedSourceDiagnostic.PreparationMarker, StringComparer.Ordinal) == true;
        if ((contractAwareSpecification || contractAwarePlan || boundedAdmission?.DraftSha256 == BoundedSourceDiagnostic.ContractAwareDraftSha256 ||
            boundedAdmission?.DraftSha256 == BoundedSourceDiagnostic.CorrectiveDraftSha256) &&
            (!contractAwareSpecification || !contractAwarePlan || contractAwareGate is null || boundedAdmission is null))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        var bounded = state.Planning.Specification?.Content.StartsWith(BoundedSourceDiagnostic.SpecificationPrefix, StringComparison.Ordinal) == true;
        if (bounded != (boundedAdmission is not null))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (boundedAdmission is { } grant)
        {
            var project = await EfProjectStore.FindAsync(context, projectId, cancellation);
            if (latest is not null || project is null || project.RequestId != grant.RequestId ||
                grant.ProjectId != projectId.Value || grant.PlanSha256 != state.Run.PlanSha256 || grant.Model != state.Run.Model ||
                grant.Scenario is not ("positive" or "negative-history-persistence") ||
                !HexId.IsValid(grant.RequestId) || !Sha256Hex.IsValid(grant.DraftSha256) || !Sha256Hex.IsValid(grant.CommissionBindingSha256) ||
                grant.RequestId != Sha256Hex.Of(grant.DraftSha256 + ":" + grant.Scenario).Value[..32] ||
                await context.ActivityEvents.AnyAsync(row => row.ProjectId == projectId && row.Kind == "BoundedGenerationAdmitted", cancellation))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            if (contractAwareSpecification)
            {
                var corrective = BoundedSourceDiagnostic.CorrectiveProfile(state);
                if (grant.DraftSha256 != (corrective ? BoundedSourceDiagnostic.CorrectiveDraftSha256 : BoundedSourceDiagnostic.ContractAwareDraftSha256) ||
                    (corrective && contractAwareGate is not ICorrectiveQualificationAdmissionGate))
                {
                    throw new DomainException(ErrorCode.InvalidState);
                }

                // Called inside the admission transaction, before any run or activity write.
                // A failed or torn external claim/slot must never become a retry.
                await contractAwareGate!.RequireAndConsumeAsync(context, state, grant, cancellation);
            }

            context.ActivityEvents.Add(ActivityEvent.Create(projectId, "BoundedGenerationAdmitted", DateTimeOffset.UtcNow,
                new ActivityDetails(ReferenceType: "BoundedGeneration", ReferenceId: state.Run.Id,
                    PayloadJson: System.Text.Json.JsonSerializer.Serialize(new { Grant = grant, RunId = state.Run.Id },
                        new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)))));
        }

        await SaveAsync(context, state, null, ErrorCode.BuildBusy, cancellation); // A second running run is BUILD_BUSY.
        await transaction.CommitAsync(cancellation);
        return state;
    }

    public async Task<bool> AdmitContractAwareJobAsync(ProjectId projectId, JobId jobId, EngineeringRunJob payload,
        CancellationToken cancellation)
    {
        if (contractAwareGate is null)
        {
            return false;
        }

        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var state = await LoadAsync(context, projectId, payload.RunId, cancellation);
        var rows = await context.ActivityEvents.AsNoTracking().Where(row => row.ProjectId == projectId &&
            row.Kind == "BoundedGenerationAdmitted" && row.ReferenceType == "BoundedGeneration").Take(2).ToArrayAsync(cancellation);
        if (rows.Length != 1 || rows[0].Actor != ActivityActor.Host || rows[0].Origin != ActivityOrigin.HostObservation ||
            rows[0].ReferenceId != payload.RunId || state.Run.Status != EngineeringRunStatus.Running ||
            state.Planning.Specification?.Content.StartsWith(BoundedSourceDiagnostic.PreparationSpecificationPrefix, StringComparison.Ordinal) != true ||
            state.Planning.LatestPlan?.Outline.TestStrategy.Contains(BoundedSourceDiagnostic.PreparationMarker, StringComparer.Ordinal) != true)
        {
            return false;
        }

        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var evidence = System.Text.Json.JsonSerializer.Deserialize<ContractAwareAdmissionEvidence>(rows[0].PayloadJson!, json);
        if (evidence?.Grant is not { } grant || evidence.RunId != payload.RunId ||
            grant.DraftSha256 != (BoundedSourceDiagnostic.CorrectiveProfile(state)
                ? BoundedSourceDiagnostic.CorrectiveDraftSha256 : BoundedSourceDiagnostic.ContractAwareDraftSha256) ||
            (BoundedSourceDiagnostic.CorrectiveProfile(state) && contractAwareGate is not ICorrectiveQualificationAdmissionGate) ||
            grant.ProjectId != projectId.Value || grant.Digest() != payload.BoundedAdmissionSha256 ||
            grant.PlanSha256 != state.Run.PlanSha256 || grant.Model != state.Run.Model)
        {
            return false;
        }

        var job = await context.Jobs.AsNoTracking().SingleOrDefaultAsync(row => row.Id == jobId && row.ProjectId == projectId, cancellation);
        if (job is null || job.Kind != EngineeringService.JobKind || job.Attempt != 0 ||
            System.Text.Json.JsonSerializer.Deserialize<EngineeringRunJob>(job.PayloadJson, json) != payload ||
            (state.Run.JobId is { } attached && attached != jobId) ||
            await context.Jobs.CountAsync(row => row.ProjectId == projectId && row.Kind == EngineeringService.JobKind, cancellation) != 1)
        {
            return false;
        }

        await contractAwareGate.RequireAndConsumeJobAsync(context, state, grant, jobId, cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }

    // Ordinary and separately Knowledge-authorized initial admissions cannot race an
    // approved source/review coordination grant. Explicit revocation ends this fence.
    private static async Task RequireNoApprovedSourceCoordinationAsync(AppDbContext context, ProjectId projectId,
        CancellationToken cancellation)
    {
        if (await context.CoordinationGrants.AnyAsync(g => g.ProjectId == projectId &&
            g.Phase == CoordinationPhase.SourceAndReview && g.State == CoordinationGrantState.Approved, cancellation))
        {
            throw new DomainException(ErrorCode.Busy);
        }
    }

    private sealed record ContractAwareAdmissionEvidence(BoundedGenerationAdmission Grant, string RunId);

    public Task<T> UpdateAsync<T>(ProjectId projectId, string runId,
        Func<EngineeringRunState, int, (T Result, AtlasLedgerEntry? Ledger)> change, CancellationToken cancellation) =>
        UpdateCoreAsync(projectId, runId, change, null, cancellation);

    public async Task CommitAsync(EngineeringResult result, IAtlasLedger ledger, DateTimeOffset now,
        CancellationToken cancellation)
    {
        var candidate = result.QualifiedCandidate ?? throw new DomainException(ErrorCode.InvalidState);
        candidate.Validate();
        var scope = candidate.Scope;
        if (result.ResponseSha256 != candidate.ResponseSha256 ||
            CanonicalJson.Hash(ChangeSetRules.Validate(result.Changes)).Value != candidate.ChangesSha256)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await UpdateCoreAsync(scope.ProjectId, scope.RunId, (state, sequence) =>
        {
            var (before, after) = state.CompleteTask(scope.WorkItemId, result.Changes, now,
                candidate.ResponseSha256, candidate.LeaseId);
            return (true, ledger.Next(scope.RunId, sequence, scope.WorkItemId, before, after, now));
        }, async (db, state, token) =>
        {
            await EfNativeEngineerAuthority.RequireCurrentJobAsync(db, state, scope, token);
            state.RequireQualifiedCandidate(candidate);
            if (!await EfInferenceLeaseStore.AcceptedQualifiedCandidateAsync(db, candidate, token))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }
        }, cancellation);
    }

    private async Task<T> UpdateCoreAsync<T>(ProjectId projectId, string runId,
        Func<EngineeringRunState, int, (T Result, AtlasLedgerEntry? Ledger)> change,
        Func<AppDbContext, EngineeringRunState, CancellationToken, Task>? requireCurrent, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var state = await LoadAsync(context, projectId, runId, cancellation);
        if (requireCurrent is not null)
        {
            await requireCurrent(context, state, cancellation);
        }

        var coordinated = state.Run.JobId is { } job && await context.CoordinationIntents.AnyAsync(i =>
            i.ProjectId == projectId && i.JobId == job.Value &&
            i.Operation == CoordinationOperation.AdmitInitialSource, cancellation);
        var priorSource = coordinated ? state.SourceFingerprint() : null;
        var priorCompleted = coordinated ? state.Tasks.Count(t => t.Status == EngineeringTaskStatus.Completed) : 0;
        var priorStatus = state.Run.Status;
        var next = (await context.AtlasLedger.Where(e => e.RunId == runId).MaxAsync(e => (int?)e.Sequence, cancellation) ?? 0) + 1;
        var (result, ledger) = change(state, next);
        // Ordinary cancellation/failure remains available. Task start, callbacks,
        // source changes and success for coordinated runs use their own exact transaction.
        if (coordinated && (state.SourceFingerprint() != priorSource ||
            state.Tasks.Count(t => t.Status == EngineeringTaskStatus.Completed) != priorCompleted ||
            state.Added.OfType<EngineeringSourceWrite>().Any() || ledger is not null ||
            (state.Run.Status is not (EngineeringRunStatus.Failed or EngineeringRunStatus.Interrupted) &&
                (state.Run.Status != priorStatus || state.Added.Count != 0 || state.Activity.Count != 0))))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        await SaveWithLedgerAsync(context, state, ledger, ErrorCode.InvalidState, cancellation);
        await transaction.CommitAsync(cancellation);
        return result;
    }

    public async Task<int> InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation)
    {
        List<(ProjectId Project, string Run)> running;
        await using (var context = await contexts.CreateDbContextAsync(cancellation))
        {
            running = [.. (await context.EngineeringRuns.AsNoTracking().Where(r => r.Status == EngineeringRunStatus.Running)
                .Select(r => new { r.ProjectId, r.Id }).ToListAsync(cancellation)).Select(r => (r.ProjectId, r.Id))];
        }

        foreach (var (project, run) in running)
        {
            await UpdateAsync(project, run, (state, _) =>
            {
                state.Interrupt(restart: true, now);
                return (true, (AtlasLedgerEntry?)null);
            }, cancellation);
        }

        return running.Count;
    }

    public async Task<IReadOnlyList<EngineeringMessage>> MessagesAsync(ProjectId projectId, long after, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.EngineeringMessages.AsNoTracking().Where(m => m.ProjectId == projectId && m.Sequence > after)
            .OrderBy(m => m.Sequence).Take(200).ToListAsync(cancellation);
    }

    public async Task<IReadOnlyList<AtlasLedgerEntry>> LedgerAsync(string runId, int after, int limit, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var rows = await context.AtlasLedger.AsNoTracking().Where(e => e.RunId == runId && e.Sequence > after)
            .OrderBy(e => e.Sequence).Take(limit)
            .Select(e => new { e.Sequence, e.WorkItemId, e.SourceRevision, e.ChangesJson, e.DeltaJson, e.CreatedUtc })
            .ToListAsync(cancellation);
        return [.. rows.Select(e => AtlasLedgerEntry.Create(runId, e.Sequence, e.WorkItemId, e.SourceRevision, e.ChangesJson,
            e.DeltaJson, null, e.CreatedUtc))];
    }

    public async Task<int> LastLedgerSequenceAsync(string runId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.AtlasLedger.Where(e => e.RunId == runId).MaxAsync(e => (int?)e.Sequence, cancellation) ?? 0;
    }

    public async Task<IReadOnlyList<AtlasLedgerEntry>> RetainedGraphsAsync(string runId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        var rows = await context.AtlasLedger.AsNoTracking().Where(e => e.RunId == runId && e.GraphJson != null)
            .OrderBy(e => e.Sequence).Take(AtlasLedgerEntry.RetainedGraphs)
            .Select(e => new { e.Sequence, e.WorkItemId, e.SourceRevision, e.CreatedUtc }).ToListAsync(cancellation);
        return [.. rows.Select(e => AtlasLedgerEntry.Create(runId, e.Sequence, e.WorkItemId, e.SourceRevision, "[]", null, null,
            e.CreatedUtc))];
    }

    public async Task<AtlasLedgerEntry?> LedgerEntryAsync(string runId, int sequence, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        return await context.AtlasLedger.AsNoTracking().SingleOrDefaultAsync(e => e.RunId == runId && e.Sequence == sequence,
            cancellation);
    }

    internal static async Task SaveWithLedgerAsync(AppDbContext context, EngineeringRunState state,
        AtlasLedgerEntry? ledger, ErrorCode conflict, CancellationToken cancellation)
    {
        await SaveAsync(context, state, ledger, conflict, cancellation);
        if (ledger?.GraphJson is not null)
        {
            // Keep only the most recent graphs (v1: 64 frames); the change records themselves are permanent.
            var oldest = ledger.Sequence - AtlasLedgerEntry.RetainedGraphs + 1;
            await context.AtlasLedger.Where(e => e.RunId == state.Run.Id && e.Sequence < oldest && e.GraphJson != null)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.GraphJson, (string?)null), cancellation);
        }
    }

    internal static async Task SaveStagedWithLedgerAsync(AppDbContext context, EngineeringRunState state,
        AtlasLedgerEntry? ledger, CancellationToken cancellation)
    {
        // Caller owns the transaction. Insert write receipts in projection order so the generated sequence
        // cannot be reordered by EF's command batching. Nothing is externally visible before commit.
        if (context.Database.CurrentTransaction is null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        context.AddRange(state.Added.Where(item => item is not EngineeringSourceWrite));
        context.ActivityEvents.AddRange(state.Activity);
        if (ledger is not null)
        {
            context.AtlasLedger.Add(ledger);
        }

        await context.SaveChangesAsync(cancellation);
        foreach (var write in state.Added.OfType<EngineeringSourceWrite>())
        {
            context.Add(write);
            await context.SaveChangesAsync(cancellation);
        }
    }

    private static async Task SaveAsync(AppDbContext context, EngineeringRunState state, AtlasLedgerEntry? ledger,
        ErrorCode conflict, CancellationToken cancellation)
    {
        context.AddRange(state.Added);
        context.ActivityEvents.AddRange(state.Activity);
        if (ledger is not null)
        {
            context.AtlasLedger.Add(ledger);
        }

        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.InvalidState); // Stopped or changed concurrently.
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(conflict);
        }
    }

    internal static async Task<EngineeringRunState> LoadAsync(AppDbContext context, ProjectId projectId, string runId,
        CancellationToken cancellation)
    {
        var run = await context.EngineeringRuns.SingleOrDefaultAsync(r => r.Id == runId && r.ProjectId == projectId, cancellation)
            ?? throw new DomainException(ErrorCode.NotFound);
        var planning = await EfPlanningStore.LoadAsync(context, projectId, cancellation);
        var tasks = await context.EngineeringRunTasks.Where(t => t.RunId == runId).ToListAsync(cancellation);
        var events = await context.EngineeringRunEvents.Where(e => e.RunId == runId).ToListAsync(cancellation);
        var files = await context.EngineeringRunFiles.Where(f => f.RunId == runId).ToListAsync(cancellation);
        var inferences = await EfInferenceLeaseStore.AcceptedEngineeringAsync(context, projectId, runId, cancellation);
        return new EngineeringRunState(planning, run, tasks, events, files, inferences);
    }
}
