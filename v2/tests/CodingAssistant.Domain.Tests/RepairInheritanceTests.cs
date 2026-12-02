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

    [Fact]
    public void Repair_inherits_exact_source_and_preserves_parent_with_provenance()
    {
        var parent = Parent();
        var child = EngineeringRunState.AdmitRepair(parent, parent.Run.Id, parent.SourceFingerprint(), PlanningScenario.Model, Now);
        var inheritance = Assert.Single(child.Added.OfType<EngineeringSourceInheritance>());
        Assert.Equal(SourceInheritanceKind.Repair, inheritance.Kind);
        Assert.Equal(parent.Run.Id, inheritance.ParentRunId);
        Assert.Equal(parent.Sources, child.Sources);
        var lease = new AcceptedInference(HexId.New(), EngineeringRunState.ReferenceFor(child.Run.Id, "notes-page"),
            child.Run.Model, child.SourceFingerprint(), Digest, Response);
        var loaded = new EngineeringRunState(child.Planning, child.Run, child.Tasks, child.Events, child.Files, [lease]);
        loaded.CompleteRepair("notes-page", parent.SourceFingerprint(), ["index.html"],
            Change("index.html", "<!doctype html><p>new</p>"), lease.LeaseId, Digest, Response, Now);
        Assert.Equal(EngineeringRunStatus.Generated, loaded.Run.Status);
        Assert.Equal(parent.Sources.Single(f => f.Path == "app.js"), loaded.Sources.Single(f => f.Path == "app.js"));
        Assert.Contains("old", parent.Sources.Single(f => f.Path == "index.html").Content);
        Assert.Equal(lease.LeaseId, Assert.Single(loaded.Added.OfType<EngineeringSourceWrite>()).LeaseId);
        Assert.Equal(lease.LeaseId, Assert.Single(loaded.Added.OfType<EngineeringSourceProvenance>()).LeaseId);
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
        Assert.Throws<DomainException>(() => child.CompleteRepair("notes-page", parent.SourceFingerprint(), ["index.html"],
            Change("index.html", "<!doctype html><p>new</p>"), HexId.New(), Digest, Response, Now));
        Assert.Throws<DomainException>(() => child.Finish(true, null, Now));
        Assert.Equal(parent.SourceFingerprint(), child.SourceFingerprint());
        Assert.Equal(EngineeringRunStatus.Running, child.Run.Status);
    }
}
