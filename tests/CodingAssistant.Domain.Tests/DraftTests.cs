using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class DraftTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static ErrorCode ErrorOf(Action action) => Assert.Throws<DomainException>(action).Error;

    private static PlannedProjectFile File(string path) => new(path, "Source file for the draft");

    /// <summary>A draft admitted against an approved (static-web) architecture.</summary>
    private static ProjectDraftState Admitted()
    {
        var planning = PlanningScenario.WithApprovedPlan(Now);
        var spec = planning.Specification!;
        return ProjectDraftState.Admit(planning, spec.Version, spec.Sha256, planning.Architecture.Sha256, Now);
    }

    public static TheoryData<PlannedProjectFile[], ErrorCode> InvalidPlans => new()
    {
        { [], ErrorCode.InvalidProjectPlan },
        { [.. Enumerable.Range(1, 6).Select(i => File($"f{i}.js"))], ErrorCode.InvalidProjectPlan },
        { [File("a.js"), File("A.js")], ErrorCode.InvalidProjectPlan },
        { [new PlannedProjectFile("a.js", "x")], ErrorCode.InvalidProjectPlan },
        { [File("../a.js")], ErrorCode.InvalidProjectPath },
        { [File("run.sh")], ErrorCode.InvalidProjectPath },
    };

    [Theory]
    [MemberData(nameof(InvalidPlans))]
    public void File_manifests_follow_the_v1_rules(PlannedProjectFile[] plan, ErrorCode expected) =>
        Assert.Equal(expected, ErrorOf(() => DraftRules.ValidatePlan(plan)));

    [Fact]
    public void Admission_binds_the_approved_spec_and_exact_architecture()
    {
        var state = Admitted();
        var planning = state.Planning;
        var spec = planning.Specification!;

        Assert.Equal(planning.Architecture.Sha256, state.Draft.ArchitectureSha256);
        Assert.Equal("Queued", state.Draft.Phase);
        Assert.Equal(["BuildAccepted", "ArchitectureBound"], state.Events.Select(e => e.Kind));
        Assert.Contains("OWNER-APPROVED ARCHITECTURE BINDING", state.SourceSpecification, StringComparison.Ordinal);
        Assert.Equal(ErrorCode.ArchitectureConflict, ErrorOf(() => ProjectDraftState.Admit(planning, spec.Version, spec.Sha256, null, Now)));
        Assert.Equal(ErrorCode.SpecificationConflict, ErrorOf(() =>
            ProjectDraftState.Admit(planning, spec.Version, Sha256Hex.Of("x").Value, planning.Architecture.Sha256, Now)));
    }

    [Fact]
    public void Spec_only_drafts_are_allowed_only_before_any_decision_exists()
    {
        var projectId = ProjectId.New();
        var spec = PlanningScenario.ApprovedInterview(projectId, Now).ApprovedSpecification!;
        var none = new PlanningState(projectId, spec, [], []);
        var partial = new PlanningState(projectId, spec, [], []);
        partial.ProposeDecision(PlanningScenario.Proposal(spec, "technology-stack"), ErrorCode.InvalidInput, Now);

        var legacy = ProjectDraftState.Admit(none, spec.Version, spec.Sha256, null, Now);

        Assert.Null(legacy.Draft.ArchitectureSha256);
        Assert.Equal("Legacy spec-only draft; no architecture decisions approved", legacy.Events[0].Detail);
        Assert.Equal(ErrorCode.ArchitectureNotReady, ErrorOf(() => ProjectDraftState.Admit(partial, spec.Version, spec.Sha256, null, Now)));
    }

    [Fact]
    public void Saves_respect_the_draft_limits_and_the_static_web_stack()
    {
        var state = Admitted();

        Assert.Equal(ErrorCode.ArchitecturePlanConflict, ErrorOf(() => state.SaveFile(File("app.ts"), "export const a = 1;", Now)));
        for (var i = 1; i <= 3; i++)
        {
            state.SaveFile(File($"part{i}.js"), new string('x', 15000), Now);
        }

        Assert.Equal(ErrorCode.ProjectSizeLimit, ErrorOf(() => state.SaveFile(File("part4.js"), new string('x', 15001), Now)));
        state.SaveFile(File("index.html"), "<!doctype html>", Now);
        state.SaveFile(File("notes.md"), "# Notes", Now);
        Assert.Equal(ErrorCode.ProjectSizeLimit, ErrorOf(() => state.SaveFile(File("extra.js"), "let a;", Now)));
        Assert.Equal("FileSaved", state.Draft.Phase);
    }

    [Fact]
    public void A_success_after_the_approvals_changed_is_recorded_as_a_failure()
    {
        var state = Admitted();
        state.SaveFile(File("index.html"), "<!doctype html>", Now);
        var spec = state.Planning.Specification!;

        // The owner reopens a decision while the draft runs.
        state.Planning.ProposeDecision(PlanningScenario.Proposal(spec, "architecture-style", 1), ErrorCode.InvalidInput, Now);
        state.Finish(success: true, null, Now);

        Assert.Equal((ProjectDraftStatus.Failed, "ARCHITECTURE_CONFLICT"), (state.Draft.Status, state.Draft.ErrorCode));
        Assert.Equal("Approved inputs changed; stale output is not a completed build", state.Events[^1].Detail);
        Assert.Equal(ErrorCode.BuildNotComplete, ErrorOf(() => state.DownloadableFiles()));
    }

    [Fact]
    public void Failure_reasons_are_kept_only_when_code_shaped()
    {
        var odd = Admitted();
        var coded = Admitted();

        odd.Finish(success: false, "model said: no", Now);
        coded.Finish(success: false, "MODEL_OUTPUT_REJECTED", Now);
        coded.Interrupt(Now); // No-op once concluded.

        Assert.Equal("GENERATION_FAILED", odd.Draft.ErrorCode);
        Assert.Equal((ProjectDraftStatus.Failed, "MODEL_OUTPUT_REJECTED"), (coded.Draft.Status, coded.Draft.ErrorCode));
    }

    [Fact]
    public void A_completed_draft_can_be_downloaded()
    {
        var state = Admitted();
        state.SaveFile(File("index.html"), "<!doctype html>", Now);

        state.Finish(success: true, null, Now);

        Assert.Equal((ProjectDraftStatus.Generated, "DraftGenerated"), (state.Draft.Status, state.Draft.Phase));
        Assert.Equal("index.html", Assert.Single(state.DownloadableFiles()).Path);
    }
}

public sealed class HtmlArtifactTests
{
    private const string Page = "<!DOCTYPE html><html><body><h1>Hello notes</h1></body></html>";

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<a href=\"https://x\">x</a>")]
    [InlineData("<img alt=x>")]
    [InlineData("<p onclick=\"x()\">x</p>")]
    [InlineData("<p style=\"background:url(x)\">x</p>")]
    [InlineData("<form></form>")]
    public void Active_or_linked_content_is_rejected(string fragment) =>
        Assert.Equal(ErrorCode.ModelOutputRejected,
            Assert.Throws<DomainException>(() => HtmlArtifact.Validate(Page.Replace("<h1>", fragment + "<h1>", StringComparison.Ordinal))).Error);

    [Fact]
    public void A_fenced_static_page_is_accepted_and_only_allowed_models_may_write_it()
    {
        Assert.Equal(Page + "\n", HtmlArtifact.Validate("```html\n" + Page + "\n```"));
        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => HtmlArtifact.Create(ProjectId.New(), "qwen3-coder:30b", Page, DateTimeOffset.UtcNow)).Error);
    }
}
