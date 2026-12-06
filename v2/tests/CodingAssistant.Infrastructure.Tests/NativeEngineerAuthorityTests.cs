using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class NativeEngineerAuthorityTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private IEngineeringStore Store => db.Get<IEngineeringStore>();
    private INativeEngineerAuthority Authority => new EfNativeEngineerAuthority(db.Contexts, TimeProvider.System);

    [Fact]
    public async Task Exact_current_native_receipt_is_one_shot_and_incomplete_admission_cannot_replay()
    {
        var scope = await SeedAsync();
        await Authority.RequireCurrentAsync(scope, Token);
        var first = await LeaseAsync(scope, native: true);
        var turn = new NativeAtlasTurn(first.Id, 1, 1, "atlas.find_symbols");
        var sources = await Authority.AdmitAtlasAsync(scope, turn, Token);
        Assert.Equal("index.html", Assert.Single(sources).Path);
        await Assert.ThrowsAsync<DomainException>(() => Authority.AdmitAtlasAsync(scope, turn, Token));
        var inspection = new AtlasInspection(turn.Operation, scope.SourceSha256, 1);
        await Authority.CompleteAtlasAsync(scope, turn, inspection, Token);
        await Assert.ThrowsAsync<DomainException>(() => Authority.CompleteAtlasAsync(scope, turn, inspection, Token));
        var second = await LeaseAsync(scope, native: true, round: 2, ordinal: 2, operation: "atlas.source_excerpt");
        var next = new NativeAtlasTurn(second.Id, 2, 2, "atlas.source_excerpt");
        await Authority.AdmitAtlasAsync(scope, next, Token);
        await Assert.ThrowsAsync<DomainException>(() => Authority.AdmitAtlasAsync(scope, next, Token));
        var third = await LeaseAsync(scope, native: true, round: 3, ordinal: 2, operation: "atlas.get_relationships");
        await Assert.ThrowsAsync<DomainException>(() => Authority.AdmitAtlasAsync(scope,
            new NativeAtlasTurn(third.Id, 3, 2, "atlas.get_relationships"), Token));
        await Store.UpdateAsync(scope.ProjectId, scope.RunId, (state, _) =>
        {
            state.Interrupt(restart: true, Now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        await Assert.ThrowsAsync<DomainException>(() => Authority.CompleteAtlasAsync(scope, next,
            new AtlasInspection(next.Operation, scope.SourceSha256, 1), Token));
        var loaded = await Store.LoadAsync(scope.ProjectId, scope.RunId, Token);
        Assert.Equal(2, loaded.Events.Count(e => e.Kind == EngineeringRunState.NativeAtlasAdmitted));
        Assert.Single(loaded.Events, e => e.Kind == EngineeringRunState.NativeAtlasCompleted);
        Assert.Single(loaded.Events, e => e.Kind == "EngineerAtlasInspected");
        Assert.Equal(scope.SourceSha256, loaded.SourceFingerprint());
        await using var check = await db.Contexts.CreateDbContextAsync(Token);
        Assert.Empty(await EfInferenceLeaseStore.AcceptedEngineeringAsync(check, scope.ProjectId, scope.RunId, Token));
    }

    [Fact]
    public async Task Scope_substitution_legacy_and_candidate_leases_are_not_native_authority()
    {
        var scope = await SeedAsync();
        var native = await LeaseAsync(scope, native: true);
        var turn = new NativeAtlasTurn(native.Id, 1, 1, "atlas.find_symbols");
        foreach (var altered in new[]
        {
            scope with { ProjectId = ProjectId.New() },
            scope with { JobId = JobId.New() },
            scope with { WorkItemId = "notes-page" },
            scope with { SourceSha256 = Sha256Hex.Of("different").Value },
            scope with { PlanSha256 = Sha256Hex.Of("different plan").Value },
            scope with { Model = "other:7b" },
            scope with { ModelDigest = Sha256Hex.Of("other model").Value },
            scope with { InvocationId = HexId.New() },
        })
        {
            await Assert.ThrowsAsync<DomainException>(() => Authority.AdmitAtlasAsync(altered, turn, Token));
        }

        await Assert.ThrowsAsync<DomainException>(() => Authority.AdmitAtlasAsync(scope, turn with { Round = 2 }, Token));
        await Assert.ThrowsAsync<DomainException>(() => Authority.AdmitAtlasAsync(scope,
            turn with { Operation = "atlas.source_excerpt" }, Token));
        var legacy = await LeaseAsync(scope, native: false);
        await Assert.ThrowsAsync<DomainException>(() => Authority.AdmitAtlasAsync(scope, turn with { LeaseId = legacy.Id }, Token));
        await Assert.ThrowsAsync<DomainException>(() => Authority.AdmitAtlasAsync(scope, turn with { LeaseId = HexId.New() }, Token));
        var loaded = await Store.LoadAsync(scope.ProjectId, scope.RunId, Token);
        Assert.DoesNotContain(loaded.Events, e => e.Kind == EngineeringRunState.NativeAtlasAdmitted);
        await Authority.AdmitAtlasAsync(scope, turn, Token);
        await using var check = await db.Contexts.CreateDbContextAsync(Token);
        var eligible = await EfInferenceLeaseStore.AcceptedEngineeringAsync(check, scope.ProjectId, scope.RunId, Token);
        Assert.Equal(legacy.Id, Assert.Single(eligible).LeaseId);
    }

    [Fact]
    public async Task Qualified_commit_uses_exact_validated_candidate_not_an_alternative_lease_or_changeset()
    {
        var scope = await SeedAsync();
        var native = await LeaseAsync(scope, native: true);
        var turn = new NativeAtlasTurn(native.Id, 1, 1, "atlas.find_symbols");
        await Authority.AdmitAtlasAsync(scope, turn, Token);
        var result = await CandidateAsync(scope);
        var proof = result.QualifiedCandidate!;
        var commit = (IQualifiedEngineerCommit)Store;
        var ledger = new NoGraphLedger();
        // An incomplete lookup cannot be skipped by even an otherwise exact candidate.
        await Assert.ThrowsAsync<DomainException>(() => commit.CommitAsync(result, ledger, Now, Token));
        await Authority.CompleteAtlasAsync(scope, turn, new AtlasInspection(turn.Operation, scope.SourceSha256, 1), Token);
        var legacy = await LeaseAsync(scope, native: false);
        await Assert.ThrowsAsync<DomainException>(() => commit.CommitAsync(result with
        {
            QualifiedCandidate = proof with { LeaseId = legacy.Id },
        }, ledger, Now, Token));
        await Assert.ThrowsAsync<DomainException>(() => commit.CommitAsync(result with
        {
            QualifiedCandidate = proof with { LeaseId = native.Id },
        }, ledger, Now, Token));
        await Assert.ThrowsAsync<DomainException>(() => commit.CommitAsync(result with
        {
            QualifiedCandidate = proof with { Scope = scope with { InvocationId = HexId.New() } },
        }, ledger, Now, Token));
        await Assert.ThrowsAsync<DomainException>(() => commit.CommitAsync(result with
        {
            Changes = result.Changes with { Summary = "Substituted otherwise valid changeset." },
        }, ledger, Now, Token));
        await using (var before = await db.Contexts.CreateDbContextAsync(Token))
        {
            Assert.Single(await before.EngineeringSourceWrites.Where(w => w.RunId == scope.RunId).ToListAsync(Token));
            Assert.Empty(await before.EngineeringSourceProvenance.Where(p => p.RunId == scope.RunId).ToListAsync(Token));
        }

        await commit.CommitAsync(result, ledger, Now, Token);
        await Assert.ThrowsAsync<DomainException>(() => commit.CommitAsync(result, ledger, Now, Token));
        await using var after = await db.Contexts.CreateDbContextAsync(Token);
        var provenance = await after.EngineeringSourceProvenance.SingleAsync(p => p.RunId == scope.RunId, Token);
        Assert.Equal(proof.LeaseId, provenance.LeaseId);
        Assert.Equal(2, await after.EngineeringSourceWrites.CountAsync(w => w.RunId == scope.RunId, Token));
        Assert.Equal(2, await after.EngineeringRunFiles.CountAsync(f => f.RunId == scope.RunId, Token));
    }

    [Fact]
    public async Task Qualified_candidate_cannot_commit_after_job_is_cancelled()
    {
        var scope = await SeedAsync();
        var result = await CandidateAsync(scope);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            var job = await context.Jobs.SingleAsync(j => j.Id == scope.JobId, Token);
            job.Cancel(Now);
            await context.SaveChangesAsync(Token);
        }

        await Assert.ThrowsAsync<DomainException>(() =>
            ((IQualifiedEngineerCommit)Store).CommitAsync(result, new NoGraphLedger(), Now, Token));
        await using var check = await db.Contexts.CreateDbContextAsync(Token);
        Assert.Single(await check.EngineeringSourceWrites.Where(w => w.RunId == scope.RunId).ToListAsync(Token));
        Assert.Empty(await check.EngineeringSourceProvenance.Where(p => p.RunId == scope.RunId).ToListAsync(Token));
    }

    private async Task<EngineeringResult> CandidateAsync(NativeEngineerScope scope)
    {
        var lease = InferenceLease.Start(scope.ProjectId, AgentRole.SoftwareEngineer, scope.ReferenceId,
            scope.SourceSha256, scope.Model, Now);
        var changes = ChangeSetRules.Validate(new EngineeringChangeSet("Adds a browser storage helper.",
            [new EngineeringFileChange("app.js", "Browser storage helper", "const storage = [];")], []));
        var response = Sha256Hex.Of("candidate").Value;
        var proof = new QualifiedEngineerCandidate(scope, lease.Id, 2, response, CanonicalJson.Hash(changes).Value);
        var details = new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "OllamaRequest",
            ReferenceId: lease.Id, SourceSha256: scope.SourceSha256, Model: scope.Model);
        var store = db.Get<IInferenceLeaseStore>();
        await store.StartAsync(lease, ActivityEvent.Create(scope.ProjectId, "OllamaRequestStarted", Now, details), Token);
        lease.Observe(new ResponseObservation(scope.ModelDigest, scope.ModelDigest, response));
        lease.Finish(InferenceLeaseState.ResponseAccepted, Now);
        Assert.True(await store.FinishAsync(lease, ActivityEvent.Create(scope.ProjectId, "OllamaResponseAccepted", Now,
            details with { PayloadJson = proof.CompletionPayload() }), Token));
        return new EngineeringResult(changes, response) { QualifiedCandidate = proof };
    }

    private sealed class NoGraphLedger : IAtlasLedger
    {
        public AtlasLedgerEntry? Next(string runId, int sequence, string workItemId, IReadOnlyList<EngineeringSourceFile> before,
            IReadOnlyList<EngineeringSourceFile> after, DateTimeOffset now) => null;
    }

    private async Task<NativeEngineerScope> SeedAsync()
    {
        var project = Project.Create(HexId.New(), "Native", "objective", Now);
        var interview = PlanningScenario.ApprovedInterview(project.Id, Now);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        PlanningScenario.ApprovedPlan(planning, Now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            context.AddRange(interview.Added);
            context.AddRange(planning.Added);
            await context.SaveChangesAsync(Token);
        }

        var run = await Store.AdmitAsync(project.Id, admission => Task.FromResult(
            EngineeringRunState.Admit(admission.Planning, PlanningScenario.Model, Now)), Token);
        var job = Job.Create(EngineeringService.JobKind, project.Id,
            JsonSerializer.Serialize(new EngineeringRunJob(project.Id.Value, run.Run.Id), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            Sha256Hex.Parse(run.Run.PlanSha256), 1, Now);
        job.Admit(Now);
        job.Start(Now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Jobs.Add(job);
            await context.SaveChangesAsync(Token);
        }

        var state = await Store.UpdateAsync(project.Id, run.Run.Id, (current, _) =>
        {
            current.AttachJob(job.Id);
            current.StartTask("notes-page", Now);
            current.CompleteTask("notes-page", new EngineeringChangeSet("Creates the notes page entry point.",
                [new EngineeringFileChange("index.html", "Browser entry point", "<!doctype html>")], []), Now);
            current.StartTask("note-storage", Now);
            return (current, (AtlasLedgerEntry?)null);
        }, Token);
        return new NativeEngineerScope(project.Id, state.Run.Id, job.Id, "note-storage", state.Run.Model,
            Sha256Hex.Of("digest").Value, state.Run.PlanRevision, state.Run.PlanSha256, state.Run.SpecificationVersion,
            state.Run.SpecificationSha256, state.Run.ArchitectureSha256, state.SourceFingerprint(), HexId.New())
        {
            Qualification = new EngineerProtocolQualification(state.Run.Model, Sha256Hex.Of("digest").Value, "0.99.0", true, true,
                EngineerProtocolQualification.CurrentContractRevision, Sha256Hex.Of("fixture only").Value),
        };
    }

    private async Task<InferenceLease> LeaseAsync(NativeEngineerScope scope, bool native,
        int round = 1, int ordinal = 1, string operation = "atlas.find_symbols")
    {
        var lease = InferenceLease.Start(scope.ProjectId, AgentRole.SoftwareEngineer, scope.ReferenceId,
            scope.SourceSha256, scope.Model, Now);
        var store = db.Get<IInferenceLeaseStore>();
        var details = new ActivityDetails(ActivityActor.SoftwareEngineer, ReferenceType: "OllamaRequest",
            ReferenceId: lease.Id, SourceSha256: scope.SourceSha256, Model: scope.Model);
        await store.StartAsync(lease, ActivityEvent.Create(scope.ProjectId, "OllamaRequestStarted", Now, details), Token);
        if (native)
        {
            lease.ObserveNativeTool(scope.ModelDigest, scope.ModelDigest);
        }
        else
        {
            lease.Observe(new ResponseObservation(scope.ModelDigest, scope.ModelDigest, Sha256Hex.Of("candidate").Value));
        }

        lease.Finish(InferenceLeaseState.ResponseAccepted, Now);
        Assert.True(await store.FinishAsync(lease, ActivityEvent.Create(scope.ProjectId,
            native ? "OllamaNativeToolResponseAccepted" : "OllamaResponseAccepted", Now,
            native ? details with { PayloadJson = new NativeAtlasTurn(lease.Id, round, ordinal, operation).CompletionPayload(scope) } : details), Token));
        return lease;
    }
}
