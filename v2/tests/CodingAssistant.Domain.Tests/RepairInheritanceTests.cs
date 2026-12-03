using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class RepairInheritanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Response = Sha256Hex.Of("repair response").Value;
    private static readonly string Digest = Sha256Hex.Of("model digest").Value;

    private static EngineeringChangeSet Change(string path, string content) =>
        new("Repairs the existing implementation.", [new EngineeringFileChange(path, "Repair source", content)], []);

    private static EngineeringRunState Parent()
    {
        var state = EngineeringRunState.Admit(PlanningScenario.WithApprovedPlan(Now), PlanningScenario.Model, Now);
        state.StartTask("notes-page", Now);
        state.CompleteTask("notes-page", Change("index.html", "<!doctype html><p>old</p>"), Now);
        state.StartTask("note-storage", Now);
        state.CompleteTask("note-storage", Change("app.js", "let x = 1;"), Now);
        state.Finish(true, null, Now);
        return state;
    }

    /// <summary>A repair's inference is bound to its own repair work identity, never to an ordinary task.</summary>
    private static string RepairWorkItem(string proposalId) => "repair:" + proposalId;

    [Fact]
    public void Repair_inherits_exact_source_and_preserves_parent_with_provenance()
    {
        var parent = Parent();
        var child = EngineeringRunState.AdmitRepair(parent, parent.Run.Id, parent.SourceFingerprint(), PlanningScenario.Model, Now);
        var inheritance = Assert.Single(child.Added.OfType<EngineeringSourceInheritance>());
        Assert.Equal(SourceInheritanceKind.Repair, inheritance.Kind);
        Assert.Equal(parent.Run.Id, inheritance.ParentRunId);
        Assert.Equal(parent.Sources, child.Sources);
        var work = RepairWorkItem(HexId.New());
        var lease = new AcceptedInference(HexId.New(), EngineeringRunState.ReferenceFor(child.Run.Id, work),
            child.Run.Model, child.SourceFingerprint(), Digest, Response);
        var loaded = new EngineeringRunState(child.Planning, child.Run, child.Tasks, child.Events, child.Files, [lease]);
        loaded.CompleteRepair(work, parent.SourceFingerprint(), ["index.html"],
            Change("index.html", "<!doctype html><p>new</p>"), lease, Now);
        Assert.Equal(EngineeringRunStatus.Generated, loaded.Run.Status);
        Assert.Equal("RepairSourceGenerated", loaded.Run.Phase);
        Assert.Equal(parent.Sources.Single(f => f.Path == "app.js"), loaded.Sources.Single(f => f.Path == "app.js"));
        Assert.Contains("old", parent.Sources.Single(f => f.Path == "index.html").Content);
        Assert.Equal(lease.LeaseId, Assert.Single(loaded.Added.OfType<EngineeringSourceWrite>()).LeaseId);
        Assert.Equal(lease.LeaseId, Assert.Single(loaded.Added.OfType<EngineeringSourceProvenance>()).LeaseId);
        Assert.True(loaded.HasReviewableSource);
    }

    [Fact]
    public void Repair_rejects_stale_parent()
    {
        var parent = Parent();
        Assert.Throws<DomainException>(() => EngineeringRunState.AdmitRepair(parent, HexId.New(),
            parent.SourceFingerprint(), PlanningScenario.Model, Now));
    }

    [Fact]
    public void Repair_without_exact_lease_cannot_save_or_finish_as_ordinary_generation()
    {
        var parent = Parent();
        var child = EngineeringRunState.AdmitRepair(parent, parent.Run.Id, parent.SourceFingerprint(), PlanningScenario.Model, Now);
        var work = RepairWorkItem(HexId.New());
        var unrelated = new AcceptedInference(HexId.New(), EngineeringRunState.ReferenceFor(child.Run.Id, "notes-page"),
            child.Run.Model, child.SourceFingerprint(), Digest, Response);
        var loaded = new EngineeringRunState(child.Planning, child.Run, child.Tasks, child.Events, child.Files, [unrelated]);
        Assert.Throws<DomainException>(() => loaded.CompleteRepair(work, parent.SourceFingerprint(), ["index.html"],
            Change("index.html", "<!doctype html><p>new</p>"), unrelated, Now));
        Assert.Throws<DomainException>(() => child.Finish(true, null, Now));
        Assert.Equal(parent.SourceFingerprint(), child.SourceFingerprint());
        Assert.Equal(EngineeringRunStatus.Running, child.Run.Status);
    }

    [Fact]
    public void Repair_lease_for_a_different_model_or_source_cannot_authorize_a_save()
    {
        var parent = Parent();
        var child = EngineeringRunState.AdmitRepair(parent, parent.Run.Id, parent.SourceFingerprint(), PlanningScenario.Model, Now);
        var work = RepairWorkItem(HexId.New());
        var wrongModel = new AcceptedInference(HexId.New(), EngineeringRunState.ReferenceFor(child.Run.Id, work),
            "another-model:latest", child.SourceFingerprint(), Digest, Response);
        var loaded = new EngineeringRunState(child.Planning, child.Run, child.Tasks, child.Events, child.Files, [wrongModel]);
        Assert.Throws<DomainException>(() => loaded.CompleteRepair(work, parent.SourceFingerprint(), ["index.html"],
            Change("index.html", "<!doctype html><p>new</p>"), wrongModel, Now));
    }

    [Fact]
    public void Repair_out_of_scope_or_unchanged_replacement_is_rejected_before_any_save()
    {
        var parent = Parent();
        var child = EngineeringRunState.AdmitRepair(parent, parent.Run.Id, parent.SourceFingerprint(), PlanningScenario.Model, Now);
        var work = RepairWorkItem(HexId.New());
        var lease = new AcceptedInference(HexId.New(), EngineeringRunState.ReferenceFor(child.Run.Id, work),
            child.Run.Model, child.SourceFingerprint(), Digest, Response);
        var loaded = new EngineeringRunState(child.Planning, child.Run, child.Tasks, child.Events, child.Files, [lease]);
        Assert.Throws<DomainException>(() => loaded.CompleteRepair(work, parent.SourceFingerprint(), ["index.html"],
            Change("app.js", "let x = 2;"), lease, Now));
        Assert.Throws<DomainException>(() => loaded.CompleteRepair(work, parent.SourceFingerprint(), ["index.html"],
            Change("index.html", parent.Sources.Single(f => f.Path == "index.html").Content), lease, Now));
        Assert.Equal(parent.SourceFingerprint(), loaded.SourceFingerprint());
        Assert.Empty(loaded.Added.OfType<EngineeringSourceWrite>());
    }

    [Fact]
    public void Failed_or_interrupted_repair_child_is_never_reviewable_or_resumable()
    {
        var parent = Parent();
        var failed = EngineeringRunState.AdmitRepair(parent, parent.Run.Id, parent.SourceFingerprint(), PlanningScenario.Model, Now);
        failed.Finish(false, "MODEL_OUTPUT_REJECTED", Now);
        Assert.Equal("RepairFailed", failed.Run.Phase);
        Assert.False(failed.HasReviewableSource);
        Assert.Throws<DomainException>(() => EngineeringRunState.Resume(failed, failed.Run.Id, PlanningScenario.Model, Now));

        var interrupted = EngineeringRunState.AdmitRepair(parent, parent.Run.Id, parent.SourceFingerprint(), PlanningScenario.Model, Now);
        interrupted.Interrupt(restart: true, Now);
        Assert.Equal("RepairInterrupted", interrupted.Run.Phase);
        Assert.False(interrupted.HasReviewableSource);
    }
}
