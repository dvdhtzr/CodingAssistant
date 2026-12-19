using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class EngineeringProvenanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly string Response = Sha256Hex.Of("the accepted response").Value;
    private static readonly string Digest = Sha256Hex.Of("model digest").Value;

    private static readonly EngineeringChangeSet Page = new("Creates the notes page entry point.",
        [new EngineeringFileChange("index.html", "Browser entry point", "<!doctype html><p>notes</p>")], []);

    /// <summary>A started first task whose run has the given accepted inferences.</summary>
    private static EngineeringRunState Started(Func<EngineeringRun, string, AcceptedInference[]> inferences)
    {
        var admitted = EngineeringRunState.Admit(PlanningScenario.WithApprovedPlan(Now), PlanningScenario.Model, Now);
        var empty = admitted.SourceFingerprint();
        var state = new EngineeringRunState(admitted.Planning, admitted.Run, admitted.Tasks, admitted.Events, admitted.Files,
            inferences(admitted.Run, empty));
        state.StartTask("notes-page", Now);
        return state;
    }

    private static AcceptedInference Lease(EngineeringRun run, string source, string? model = null, string? response = null) =>
        new(HexId.New(), EngineeringRunState.ReferenceFor(run.Id, "notes-page"), model ?? run.Model, source, Digest, response ?? Response);

    [Fact]
    public void A_save_from_a_proven_inference_records_provenance_and_the_write()
    {
        AcceptedInference? lease = null;
        var state = Started((run, source) => [lease = Lease(run, source)]);

        state.CompleteTask("notes-page", Page, Now, Response);

        var provenance = Assert.Single(state.Added.OfType<EngineeringSourceProvenance>());
        var write = Assert.Single(state.Added.OfType<EngineeringSourceWrite>());
        Assert.Equal((lease!.LeaseId, lease.SourceSha256, state.SourceFingerprint()),
            (provenance.LeaseId, provenance.BeforeSourceSha256, provenance.AfterSourceSha256));
        Assert.Equal((lease.LeaseId, provenance.AfterSourceSha256), (write.LeaseId, write.AfterSourceSha256));
        Assert.Equal(CanonicalJson.Hash(ChangeSetRules.Validate(Page)).Value, provenance.ChangesSha256);
    }

    public static TheoryData<string> Mismatches => new() { "model", "source", "response", "none" };

    [Theory]
    [MemberData(nameof(Mismatches))]
    public void An_unproven_save_is_still_recorded_but_without_provenance(string mismatch)
    {
        var state = Started((run, source) => mismatch switch
        {
            "model" => [Lease(run, source, model: "small:3b")],
            "source" => [Lease(run, Sha256Hex.Of("other source").Value)],
            "response" => [Lease(run, source, response: Sha256Hex.Of("another response").Value)],
            _ => [],
        });

        state.CompleteTask("notes-page", Page, Now, Response);

        Assert.Empty(state.Added.OfType<EngineeringSourceProvenance>());
        Assert.Null(Assert.Single(state.Added.OfType<EngineeringSourceWrite>()).LeaseId);
    }
}

public sealed class EngineeringResumeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static ErrorCode ErrorOf(Action action) => Assert.Throws<DomainException>(action).Error;

    private static EngineeringChangeSet Changes(string path, string content) =>
        new("Implements the assigned part of the app.", [new EngineeringFileChange(path, "Source for the task", content)], []);

    /// <summary>A two-task run that saved the first task and then failed on the second.</summary>
    private static EngineeringRunState FailedAfterFirstTask()
    {
        var state = EngineeringRunState.Admit(PlanningScenario.WithApprovedPlan(Now), PlanningScenario.Model, Now);
        state.StartTask("notes-page", Now);
        state.CompleteTask("notes-page", Changes("index.html", "<!doctype html><p>notes</p>"), Now);
        state.StartTask("note-storage", Now);
        state.Finish(success: false, "MODEL_OUTPUT_REJECTED", Now);
        return state;
    }

    [Fact]
    public void Resume_carries_the_completed_prefix_and_its_exact_source_into_a_new_run()
    {
        var failed = FailedAfterFirstTask();

        var resumed = EngineeringRunState.Resume(failed, failed.Run.Id, PlanningScenario.Model, Now.AddMinutes(1));
        resumed.StartTask("note-storage", Now);

        Assert.NotEqual(failed.Run.Id, resumed.Run.Id);
        Assert.Equal((EngineeringRunStatus.Running, failed.Run.PlanSha256), (resumed.Run.Status, resumed.Run.PlanSha256));
        Assert.Equal([EngineeringTaskStatus.Completed, EngineeringTaskStatus.Running], resumed.Tasks.Select(t => t.Status));
        Assert.Equal(failed.Tasks[0].Summary, resumed.Tasks[0].Summary);
        Assert.Equal(failed.SourceFingerprint(), resumed.SourceFingerprint());
        var inheritance = Assert.Single(resumed.Added.OfType<EngineeringSourceInheritance>());
        Assert.Equal((failed.Run.Id, failed.SourceFingerprint(), SourceInheritanceKind.Resume),
            (inheritance.ParentRunId, inheritance.SourceSha256, inheritance.Kind));
        Assert.StartsWith("Carried forward 1 approved task(s), 1 saved file(s) from run ", resumed.Events[0].Detail, StringComparison.Ordinal);
        Assert.Equal(EngineeringRunStatus.Failed, failed.Run.Status); // The source run is unchanged.
    }

    [Fact]
    public void Only_the_latest_stopped_run_with_saved_progress_can_be_resumed()
    {
        var failed = FailedAfterFirstTask();
        var running = EngineeringRunState.Admit(PlanningScenario.WithApprovedPlan(Now), PlanningScenario.Model, Now);
        var nothingSaved = EngineeringRunState.Admit(PlanningScenario.WithApprovedPlan(Now), PlanningScenario.Model, Now);
        nothingSaved.StartTask("notes-page", Now);
        nothingSaved.Interrupt(restart: false, Now);

        Assert.Equal(ErrorCode.StaleSourceRun, ErrorOf(() =>
            EngineeringRunState.Resume(failed, HexId.New(), PlanningScenario.Model, Now)));
        Assert.Equal(ErrorCode.ResumeNotAvailable, ErrorOf(() =>
            EngineeringRunState.Resume(running, running.Run.Id, PlanningScenario.Model, Now)));
        Assert.Equal(ErrorCode.ResumeNotAvailable, ErrorOf(() =>
            EngineeringRunState.Resume(nothingSaved, nothingSaved.Run.Id, PlanningScenario.Model, Now)));
    }

    [Fact]
    public void A_newer_approved_plan_makes_the_old_run_unresumable()
    {
        var failed = FailedAfterFirstTask();
        var planning = failed.Planning;
        var spec = planning.Specification!;
        var next = planning.ProposePlan(1, spec.Version, spec.Sha256, planning.Architecture.Sha256, PlanningScenario.Model,
            PlanningScenario.Outline with { Summary = "A revised plan for the same notes application." }, Now);
        planning.ApprovePlan(2, next.PlanSha256, "APPROVE " + next.PlanSha256, Now);

        Assert.Equal(ErrorCode.StaleImplementationPlan, ErrorOf(() =>
            EngineeringRunState.Resume(failed, failed.Run.Id, PlanningScenario.Model, Now)));
    }
}
