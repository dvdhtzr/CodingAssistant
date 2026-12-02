using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class EngineeringStoreTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IEngineeringStore Store => db.Get<IEngineeringStore>();

    private async Task<ProjectId> SeedAsync()
    {
        var project = Project.Create(HexId.New(), "Engineering", "objective", Now);
        var interview = PlanningScenario.ApprovedInterview(project.Id, Now);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        PlanningScenario.ApprovedPlan(planning, Now);
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.Projects.Add(project);
        context.AddRange(interview.Added);
        context.AddRange(planning.Added);
        await context.SaveChangesAsync(Token);
        return project.Id;
    }

    private Task<EngineeringRunState> AdmitAsync(ProjectId id, int minutesLater = 0) =>
        Store.AdmitAsync(id, admission => Task.FromResult(
            EngineeringRunState.Admit(admission.Planning, PlanningScenario.Model, Now.AddMinutes(minutesLater))), Token);

    [Fact]
    public async Task Only_one_run_per_project_can_be_running()
    {
        var id = await SeedAsync();
        var first = await AdmitAsync(id);

        var busy = await Assert.ThrowsAsync<DomainException>(() => AdmitAsync(id));
        await Store.UpdateAsync(id, first.Run.Id, (s, _) =>
        {
            s.Interrupt(restart: false, Now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        var second = await AdmitAsync(id, minutesLater: 1); // "Latest" orders by admission time.

        Assert.Equal(ErrorCode.BuildBusy, busy.Error);
        Assert.Equal(second.Run.Id, (await Store.LatestAsync(id, Token))!.Run.Id);
    }

    [Fact]
    public async Task Saved_source_round_trips_and_only_the_latest_graphs_are_retained()
    {
        var id = await SeedAsync();
        var run = await AdmitAsync(id);
        await Store.UpdateAsync(id, run.Run.Id, (s, _) =>
        {
            s.StartTask(s.NextTask!.WorkItemId, Now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        for (var i = 0; i < AtlasLedgerEntry.RetainedGraphs + 2; i++)
        {
            await Store.UpdateAsync(id, run.Run.Id, (_, sequence) =>
                (true, AtlasLedgerEntry.Create(run.Run.Id, sequence, "notes-page", Sha256Hex.Of($"rev{sequence}").Value, "[]",
                    null, "{}", Now)), Token);
        }

        await Store.UpdateAsync(id, run.Run.Id, (s, _) =>
        {
            s.CompleteTask("notes-page", new EngineeringChangeSet("Creates the notes page entry point.",
                [new EngineeringFileChange("index.html", "Browser entry point", "<!doctype html>")], []), Now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        var loaded = await Store.LoadAsync(id, run.Run.Id, Token);
        var retained = await Store.RetainedGraphsAsync(run.Run.Id, Token);

        Assert.Equal(("index.html", "<!doctype html>\n"), (loaded.Files[0].Path, loaded.Files[0].Content));
        Assert.Equal(AtlasLedgerEntry.RetainedGraphs, retained.Count);
        Assert.Equal(3, retained[0].Sequence);
        Assert.Null(await Store.LedgerEntryAsync(run.Run.Id, 1, Token) is { GraphJson: not null } ? "kept" : null);
        Assert.Equal(AtlasLedgerEntry.RetainedGraphs + 2, await Store.LastLedgerSequenceAsync(run.Run.Id, Token));
        Assert.Equal(2, (await Store.MessagesAsync(id, 0, Token)).Count);
    }

    [Fact]
    public async Task Restart_recovery_interrupts_running_runs_with_a_receipt()
    {
        var id = await SeedAsync();
        var run = await AdmitAsync(id);

        var count = await Store.InterruptRunningAsync(Now, Token);
        var loaded = await Store.LoadAsync(id, run.Run.Id, Token);

        Assert.True(count >= 1);
        Assert.Equal(("PROCESS_INTERRUPTED", "EngineeringRunInterrupted"), (loaded.Run.ErrorCode, loaded.Events[^1].Kind));
    }

    [Fact]
    public async Task Provenance_and_resume_inheritance_are_persisted_against_real_leases()
    {
        var id = await SeedAsync();
        var run = await AdmitAsync(id);
        var reference = EngineeringRunState.ReferenceFor(run.Run.Id, "notes-page");
        var response = Sha256Hex.Of("accepted response").Value;
        var lease = Domain.Inference.InferenceLease.Start(id, Domain.Agents.AgentRole.SoftwareEngineer, reference,
            run.SourceFingerprint(), PlanningScenario.Model, Now);
        lease.Observe(new Domain.Inference.ResponseObservation(Sha256Hex.Of("d").Value, Sha256Hex.Of("d").Value, response));
        lease.Finish(Domain.Inference.InferenceLeaseState.ResponseAccepted, Now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.InferenceLeases.Add(lease);
            await context.SaveChangesAsync(Token);
        }

        await Store.UpdateAsync(id, run.Run.Id, (s, _) =>
        {
            s.StartTask("notes-page", Now);
            s.CompleteTask("notes-page", new EngineeringChangeSet("Creates the notes page entry point.",
                [new EngineeringFileChange("index.html", "Browser entry point", "<!doctype html>")], []), Now, response);
            s.StartTask("note-storage", Now);
            s.Finish(success: false, "MODEL_OUTPUT_REJECTED", Now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        var resumed = await Store.AdmitAsync(id, async admission => EngineeringRunState.Resume(
            await admission.LoadRunAsync(run.Run.Id), admission.LatestRunId, PlanningScenario.Model, Now.AddMinutes(1)), Token);

        await using var check = await db.Contexts.CreateDbContextAsync(Token);
        var provenance = await check.EngineeringSourceProvenance.SingleAsync(p => p.RunId == run.Run.Id, Token);
        var write = await check.EngineeringSourceWrites.SingleAsync(w => w.RunId == run.Run.Id, Token);
        var inheritance = await check.EngineeringSourceInheritance.SingleAsync(i => i.RunId == resumed.Run.Id, Token);
        Assert.Equal((lease.Id, lease.Id), (provenance.LeaseId, write.LeaseId));
        Assert.Equal(run.Run.Id, inheritance.ParentRunId);
        Assert.Equal("index.html", Assert.Single((await Store.LoadAsync(id, resumed.Run.Id, Token)).Files).Path);
        await Assert.ThrowsAsync<DomainException>(() => Store.AdmitAsync(id, async admission => EngineeringRunState.Resume(
            await admission.LoadRunAsync(run.Run.Id), admission.LatestRunId, PlanningScenario.Model, Now), Token));
    }
    [Fact]
    public async Task Resumed_lineage_requires_exact_parent_evidence_and_rejects_cycles()
    {
        var id = await SeedAsync();
        var parent = await AdmitAsync(id);
        var response = Sha256Hex.Of("parent response").Value;
        var modelDigest = Sha256Hex.Of("model digest").Value;
        var lease = Domain.Inference.InferenceLease.Start(id, Domain.Agents.AgentRole.SoftwareEngineer,
            EngineeringRunState.ReferenceFor(parent.Run.Id, "notes-page"), parent.SourceFingerprint(), PlanningScenario.Model, Now);
        lease.Observe(new Domain.Inference.ResponseObservation(modelDigest, modelDigest, response));
        lease.Finish(Domain.Inference.InferenceLeaseState.ResponseAccepted, Now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.InferenceLeases.Add(lease);
            await context.SaveChangesAsync(Token);
        }

        await Store.UpdateAsync(id, parent.Run.Id, (s, _) =>
        {
            s.StartTask("notes-page", Now);
            s.CompleteTask("notes-page", new EngineeringChangeSet("Creates browser entry.", 
                [new EngineeringFileChange("index.html", "Browser entry", "<!doctype html><html><body>Notes</body></html>")], []), Now, response);
            s.StartTask("note-storage", Now);
            s.Finish(false, "MODEL_OUTPUT_REJECTED", Now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        var child = await Store.AdmitAsync(id, async a => EngineeringRunState.Resume(await a.LoadRunAsync(parent.Run.Id),
            a.LatestRunId, PlanningScenario.Model, Now.AddMinutes(1)), Token);
        await Store.UpdateAsync(id, child.Run.Id, (s, _) =>
        {
            s.Interrupt(false, Now.AddMinutes(2));
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        var reader = db.Get<IEngineeringVerificationReader>();
        var original = await reader.ReadAsync(id, child.Run.Id, Token);
        Assert.True(Sha256Hex.IsValid(original.LineageSha256));
        Assert.Equal(original.LineageSha256, (await reader.ReadAsync(id, child.Run.Id, Token)).LineageSha256);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await context.EngineeringSourceInheritance.Where(i => i.RunId == child.Run.Id).ExecuteUpdateAsync(
                set => set.SetProperty(i => i.SourceSha256, Sha256Hex.Of("incorrect parent").Value), Token);
        }

        Assert.Null((await reader.ReadAsync(id, child.Run.Id, Token)).LineageSha256);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await context.EngineeringSourceInheritance.Where(i => i.RunId == child.Run.Id).ExecuteUpdateAsync(
                set => set.SetProperty(i => i.SourceSha256, child.SourceFingerprint())
                    .SetProperty(i => i.ParentRunId, child.Run.Id), Token);
        }

        Assert.Null((await reader.ReadAsync(id, child.Run.Id, Token)).LineageSha256);
    }

}
