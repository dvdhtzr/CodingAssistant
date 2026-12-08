using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class EngineeringRunTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static ErrorCode ErrorOf(Action action) => Assert.Throws<DomainException>(action).Error;

    /// <summary>A planning state with an approved static-web plan of <paramref name="tasks"/> tasks.</summary>
    private static PlanningState Planned(int tasks = 2, bool linkedApp = false)
    {
        var projectId = ProjectId.New();
        var state = new PlanningState(projectId, PlanningScenario.ApprovedInterview(projectId, Now).ApprovedSpecification, [], []);
        PlanningScenario.Approved(state, Now);
        var outline = PlanningScenario.Outline with
        {
            TestStrategy = linkedApp ? [StaticWebTaskAssetContract.PlanMarker] : PlanningScenario.Outline.TestStrategy,
            Tasks = [.. Enumerable.Range(1, tasks).Select(i => new ImplementationWorkItem($"task-{i}", $"Task number {i}",
                "Implement this part of the notes app.", i == 1 ? [] : [$"task-{i - 1}"], ["Observable behaviour holds"]))],
        };
        var spec = state.Specification!;
        var plan = state.ProposePlan(0, spec.Version, spec.Sha256, state.Architecture.Sha256, PlanningScenario.Model, outline, Now);
        state.ApprovePlan(1, plan.PlanSha256, "APPROVE " + plan.PlanSha256, Now);
        return state;
    }

    private static EngineeringChangeSet Changes(params (string Path, string Content)[] files) =>
        new("Implements the assigned part of the app.", [.. files.Select(f => new EngineeringFileChange(f.Path, "Source for the task", f.Content))], []);

    private static EngineeringRunState Started(int tasks = 2)
    {
        var state = EngineeringRunState.Admit(Planned(tasks), PlanningScenario.Model, Now);
        state.StartTask("task-1", Now);
        return state;
    }

    [Fact]
    public void Admission_binds_the_approved_plan_and_queues_its_tasks_in_order()
    {
        var planning = Planned(3);

        var state = EngineeringRunState.Admit(planning, PlanningScenario.Model, Now);

        Assert.Equal((EngineeringRunStatus.Running, "Queued", planning.LatestPlan!.PlanSha256),
            (state.Run.Status, state.Run.Phase, state.Run.PlanSha256));
        Assert.Equal(["task-1", "task-2", "task-3"], state.Tasks.Select(t => t.WorkItemId));
        Assert.All(state.Tasks, t => Assert.Equal(EngineeringTaskStatus.Pending, t.Status));
        Assert.Equal("EngineeringRunAdmitted", Assert.Single(state.Activity).Kind);
        Assert.Equal(ErrorCode.PlanNotApproved, ErrorOf(() =>
            EngineeringRunState.Admit(new PlanningState(ProjectId.New(), null, [], []), PlanningScenario.Model, Now)));
    }

    [Fact]
    public void Tasks_start_in_plan_order_and_each_assignment_is_a_message()
    {
        var state = EngineeringRunState.Admit(Planned(), PlanningScenario.Model, Now);

        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() => state.StartTask("task-2", Now)));
        state.StartTask("task-1", Now);

        var message = Assert.IsType<EngineeringMessage>(state.Added.Last());
        Assert.Equal((EngineeringMessageKind.TaskAssignment, Agents.AgentRole.TechnicalLead, Agents.AgentRole.SoftwareEngineer),
            (message.Kind, message.From, message.To));
        Assert.Equal(["EngineeringRunAdmitted", "TaskAssignment"], state.Activity.Select(a => a.Kind));
        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() => state.StartTask("task-1", Now)));
    }

    [Fact]
    public void Completion_saves_complete_files_and_replaces_paths_ignoring_case()
    {
        var state = Started();

        var (before, after) = state.CompleteTask("task-1", Changes(("index.html", "<!doctype html><p>v1</p>")), Now);
        state.StartTask("task-2", Now);
        state.CompleteTask("task-2", Changes(("INDEX.html", "<!doctype html><p>v2</p>"), ("app.js", "console.log(1);")), Now);

        Assert.Empty(before);
        Assert.Single(after);
        Assert.Equal(["app.js", "index.html"], state.Files.Select(f => f.Path));
        Assert.Equal("<!doctype html><p>v2</p>\n", state.Files.Single(f => f.Path == "index.html").Content);
        Assert.All(state.Tasks, t => Assert.Equal(EngineeringTaskStatus.Completed, t.Status));
        Assert.Equal(2, state.Added.OfType<EngineeringMessage>().Count(m => m.Kind == EngineeringMessageKind.TaskCompleted));
        Assert.Equal(SourceFingerprints.OfAny(state.Sources), state.SourceFingerprint());
    }

    [Fact]
    public void Approved_static_web_stack_refuses_other_languages_and_needs_index_html()
    {
        var state = Started(1);

        Assert.Equal(ErrorCode.ArchitecturePlanConflict, ErrorOf(() =>
            state.CompleteTask("task-1", Changes(("app.ts", "export const x = 1;")), Now)));
        state.CompleteTask("task-1", Changes(("app.js", "console.log(1);")), Now);

        Assert.Equal(ErrorCode.ArchitecturePlanConflict, ErrorOf(() => state.Finish(success: true, null, Now)));
    }

    [Fact]
    public void Approved_linked_app_contract_rejects_missing_assets_before_any_source_write()
    {
        var state = EngineeringRunState.Admit(Planned(linkedApp: true), PlanningScenario.Model, Now);
        state.StartTask("task-1", Now);
        var initial = state.SourceFingerprint();
        var missing = Changes(("index.html", "<!doctype html><script src=\"app.js\"></script>"));
        Assert.Equal(ErrorCode.StaticValidationFailed, ErrorOf(() => state.CompleteTask("task-1", missing, Now)));
        Assert.Empty(state.Files);
        Assert.Equal(initial, state.SourceFingerprint());
        Assert.Equal(EngineeringTaskStatus.Running, state.Tasks[0].Status);
        state.RecordOutputRejection("task-1", 1, StaticWebTaskAssetContract.RejectionCategory, Now);
        state.CompleteTask("task-1", Changes(("index.html", "<!doctype html><script src=\"app.js\"></script>"),
            ("app.js", "let x = 1;")), Now);
        state.StartTask("task-2", Now);
        var saved = state.SourceFingerprint();
        Assert.Equal(ErrorCode.StaticValidationFailed, ErrorOf(() => state.CompleteTask("task-2",
            Changes(("index.html", "<!doctype html><script src=\"other.js\"></script>")), Now)));
        Assert.Equal(saved, state.SourceFingerprint());
        state.CompleteTask("task-2", Changes(("app.js", "let x = 2;")), Now);
        state.Finish(true, null, Now);
        Assert.Equal(EngineeringRunStatus.Generated, state.Run.Status);
    }

    [Theory]
    [InlineData("<script src=\"app.js\"></script>", true)]
    [InlineData("<script src=\"./app.js\"></script>", true)]
    [InlineData("<script src=\"/app.js\"></script>", true)]
    [InlineData("<script src=\"App.js\"></script>", false)]
    [InlineData("<script src=\"app.js\"></script><link rel=\"stylesheet\" href=\"missing.css\">", false)]
    [InlineData("<script src=\"https://example.invalid/app.js\"></script>", false)]
    [InlineData("<script src=\"app.js\">alert(1);</script>", false)]
    [InlineData("<script>let x=1;</script>", false)]
    [InlineData("<script src=\"app.js\"></script><script src=\"app.js\"></script>", false)]
    public void Linked_app_contract_checks_exact_projected_local_references(string markup, bool accepted)
    {
        Assert.Equal(accepted, StaticWebTaskAssetContract.Accepts([], Changes(("index.html", markup), ("app.js", "let x=1;"))));
    }

    [Theory]
    [InlineData("// Existing arithmetic logic remains unchanged", false)]
    [InlineData("// Existing logic for other buttons", false)]
    [InlineData("// Existing keyboard handling logic remains unchanged", false)]
    [InlineData("/* Previous implementation omitted */", false)]
    [InlineData("let result = 2 + 3;", true)]
    public void Complete_source_guard_detects_explicit_omissions(string script, bool expected)
    {
        Assert.Equal(expected, CompleteSourceGuard.Accepts(Changes(("app.js", script))));
    }

    [Fact]
    public void Linked_app_task_cannot_replace_saved_implementation_with_placeholder()
    {
        var state = EngineeringRunState.Admit(Planned(linkedApp: true), PlanningScenario.Model, Now);
        state.StartTask("task-1", Now);
        state.CompleteTask("task-1", Changes(("index.html", "<script src=\"app.js\"></script>"), ("app.js", "let result = 2 + 3;")), Now);
        state.StartTask("task-2", Now);
        var before = state.SourceFingerprint();
        Assert.Equal(ErrorCode.StaticValidationFailed, ErrorOf(() => state.CompleteTask("task-2",
            Changes(("app.js", "// Existing arithmetic logic remains unchanged")), Now)));
        Assert.Equal(before, state.SourceFingerprint());
        Assert.Equal(EngineeringTaskStatus.Running, state.Tasks[1].Status);
    }

    [Fact]
    public void Project_size_limits_are_enforced_before_saving()
    {
        var big = new string('x', 15000);
        var chars = Started(3);
        chars.CompleteTask("task-1", Changes(("a.js", big), ("b.js", big), ("c.js", big)), Now);
        chars.StartTask("task-2", Now);
        chars.CompleteTask("task-2", Changes(("d.js", big), ("e.js", big), ("f.js", big)), Now);
        chars.StartTask("task-3", Now);

        var files = Started(5);
        for (var i = 1; i <= 4; i++)
        {
            files.CompleteTask($"task-{i}", Changes(($"f{i}a.js", "let a;"), ($"f{i}b.js", "let b;"), ($"f{i}c.js", "let c;")), Now);
            files.StartTask($"task-{i + 1}", Now);
        }

        Assert.Equal(ErrorCode.ProjectSizeLimit, ErrorOf(() =>
            chars.CompleteTask("task-3", Changes(("g.js", big), ("h.js", big), ("i.js", big)), Now)));
        Assert.Equal(ErrorCode.ProjectSizeLimit, ErrorOf(() => files.CompleteTask("task-5", Changes(("extra.js", "let d;")), Now)));
        Assert.Equal(6, chars.Files.Count);
    }

    [Fact]
    public void Rejection_receipts_name_only_an_allowlisted_category_in_attempt_order()
    {
        var state = Started();

        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() => state.RecordOutputRejection("task-1", 1, "SECRET_TEXT", Now)));
        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() => state.RecordOutputRejection("task-1", 2, "JSON_SYNTAX", Now)));
        state.RecordOutputRejection("task-1", 1, "JSON_SYNTAX", Now);
        state.RecordOutputRejection("task-1", 2, "FILES_COUNT", Now);

        Assert.Equal("task-1: attempt 2/3, category FILES_COUNT; no source saved for this attempt", state.Events[^1].Detail);
        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() => state.RecordOutputRejection("task-2", 1, "JSON_SYNTAX", Now)));
    }

    [Fact]
    public void Atlas_inspection_receipts_carry_tool_revision_prefix_and_count_only()
    {
        var state = Started();
        var revision = Sha256Hex.Of("rev").Value;

        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() => state.RecordAtlasInspection("task-1", "shell", revision, 1, Now)));
        state.RecordAtlasInspection("task-1", "atlas.find_symbols", revision, 3, Now);

        Assert.Equal($"SoftwareEngineer used atlas.find_symbols on accepted source revision {revision[..12]} (3 results)",
            state.Events[^1].Detail);
    }

    [Fact]
    public void Finishing_needs_every_task_and_failing_marks_the_running_task()
    {
        var success = Started(1);
        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() => success.Finish(success: true, null, Now)));
        success.CompleteTask("task-1", Changes(("index.html", "<!doctype html><p>notes</p>")), Now);
        success.Finish(success: true, null, Now);

        var failure = Started(1);
        failure.Finish(success: false, "MODEL_OUTPUT_REJECTED", Now);

        Assert.Equal((EngineeringRunStatus.Generated, "SourceOnlyGenerated"), (success.Run.Status, success.Run.Phase));
        Assert.Equal((EngineeringRunStatus.Failed, "MODEL_OUTPUT_REJECTED", EngineeringTaskStatus.Failed),
            (failure.Run.Status, failure.Run.ErrorCode, failure.Tasks[0].Status));
        Assert.True(success.HasReviewableSource);
    }

    [Fact]
    public void Interruption_records_owner_or_restart_and_later_steps_are_refused()
    {
        var owner = Started();
        var restart = Started();

        owner.Interrupt(restart: false, Now);
        restart.Interrupt(restart: true, Now);
        owner.Finish(success: false, "LATE", Now); // No-op once stopped.

        Assert.Equal(("OWNER_CANCELLED", EngineeringTaskStatus.Interrupted), (owner.Run.ErrorCode, owner.Tasks[0].Status));
        Assert.Equal("PROCESS_INTERRUPTED", restart.Run.ErrorCode);
        Assert.Equal(EngineeringRunStatus.Interrupted, owner.Run.Status);
        Assert.Equal(ErrorCode.InvalidState, ErrorOf(() =>
            owner.CompleteTask("task-1", Changes(("index.html", "<!doctype html>")), Now)));
        Assert.Equal(ErrorCode.BuildNotComplete, ErrorOf(() => owner.DownloadableFiles()));
    }

    [Fact]
    public void A_newer_approved_plan_stops_further_work_on_the_run()
    {
        var state = Started();
        var planning = state.Planning;
        var spec = planning.Specification!;
        var next = planning.ProposePlan(1, spec.Version, spec.Sha256, planning.Architecture.Sha256, PlanningScenario.Model,
            PlanningScenario.Outline with { Summary = "A revised plan for the same notes application." }, Now);
        planning.ApprovePlan(2, next.PlanSha256, "APPROVE " + next.PlanSha256, Now);

        Assert.Equal(ErrorCode.StaleImplementationPlan, ErrorOf(() =>
            state.CompleteTask("task-1", Changes(("index.html", "<!doctype html>")), Now)));
        Assert.Empty(state.Files); // Refused before anything changed.
    }
}

public sealed class SourceRulesTests
{
    [Theory]
    [InlineData("index.html", true)]
    [InlineData("src/app.js", true)]
    [InlineData("/etc/passwd.txt", false)]
    [InlineData("../escape.js", false)]
    [InlineData("a\\b.js", false)]
    [InlineData(".hidden/x.js", false)]
    [InlineData("node_modules/x.js", false)]
    [InlineData("a/b/c/d/e.js", false)]
    [InlineData("tool.exe", false)]
    [InlineData("c:x.js", false)]
    public void Paths_follow_the_v1_rules(string path, bool safe) => Assert.Equal(safe, SourceRules.IsSafePath(path));

    [Fact]
    public void Source_is_unfenced_newline_terminated_and_json_must_parse()
    {
        Assert.Equal("let a = 1;\n", SourceRules.ValidateSource("a.js", "```js\nlet a = 1;\n```"));
        Assert.Equal(ErrorCode.StaticValidationFailed,
            Assert.Throws<DomainException>(() => SourceRules.ValidateSource("a.json", "{ not json")).Error);
        Assert.Equal(ErrorCode.ModelOutputRejected,
            Assert.Throws<DomainException>(() => SourceRules.ValidateSource("a.js", "x")).Error);
    }

    [Fact]
    public void Change_sets_refuse_reserved_or_duplicate_paths()
    {
        EngineeringChangeSet Set(params string[] paths) => new("A meaningful summary of changes.",
            [.. paths.Select(p => new EngineeringFileChange(p, "Source file", "let a = 1;"))], []);

        Assert.Equal(ErrorCode.ModelOutputRejected, Assert.Throws<DomainException>(() => ChangeSetRules.Validate(Set("SKILL.md"))).Error);
        Assert.Equal(ErrorCode.ModelOutputRejected, Assert.Throws<DomainException>(() => ChangeSetRules.Validate(Set("a.js", "A.js"))).Error);
        Assert.Equal(2, ChangeSetRules.Validate(Set("a.js", "b.js")).Files.Count);
    }
}
