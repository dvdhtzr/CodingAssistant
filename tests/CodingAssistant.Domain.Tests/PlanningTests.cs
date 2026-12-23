using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class ArchitectureDecisionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static PlanningState NewState(out Specification specification)
    {
        var projectId = ProjectId.New();
        specification = PlanningScenario.ApprovedInterview(projectId, Now).ApprovedSpecification!;
        return new PlanningState(projectId, specification, [], []);
    }

    private static ErrorCode ErrorOf(Action action) => Assert.Throws<DomainException>(action).Error;

    public static TheoryData<ArchitectureOption[], ErrorCode> InvalidOptions => new()
    {
        { [PlanningScenario.Options[0]], ErrorCode.InvalidInput },
        { [.. Enumerable.Range(0, 7).Select(i => PlanningScenario.Options[1] with { Id = $"option-{i}" })], ErrorCode.InvalidInput },
        { [PlanningScenario.Options[0], PlanningScenario.Options[0]], ErrorCode.InvalidInput },
        { [PlanningScenario.Options[0], PlanningScenario.Options[1] with { Id = "Bad_Id" }], ErrorCode.InvalidInput },
        { [PlanningScenario.Options[0], PlanningScenario.Options[1] with { Label = "x" }], ErrorCode.InvalidInput },
        { [PlanningScenario.Options[0], PlanningScenario.Options[1] with { Benefit = "bell\u0007" }], ErrorCode.InvalidInput },
        { [PlanningScenario.Options[0], PlanningScenario.Options[1] with { Tradeoff = new string('t', 501) }], ErrorCode.InvalidInput },
        { [PlanningScenario.Options[0], PlanningScenario.Options[1] with { RuntimeProfileId = "cobol" }], ErrorCode.InvalidProfile },
    };

    [Theory]
    [MemberData(nameof(InvalidOptions))]
    public void Owner_proposals_follow_the_v1_option_rules(ArchitectureOption[] options, ErrorCode expected)
    {
        var state = NewState(out var spec);

        Assert.Equal(expected, ErrorOf(() => state.ProposeDecision(
            PlanningScenario.Proposal(spec, "technology-stack") with { Options = options }, ErrorCode.InvalidInput, Now)));
    }

    [Fact]
    public void Model_proposals_report_every_content_problem_as_rejected_output()
    {
        var state = NewState(out var spec);
        var proposal = PlanningScenario.Proposal(spec, "technology-stack");

        Assert.Equal(ErrorCode.ModelOutputRejected, ErrorOf(() => state.ProposeDecision(proposal with
        {
            Options = [PlanningScenario.Options[0], PlanningScenario.Options[1] with { RuntimeProfileId = "cobol" }],
        }, ErrorCode.ModelOutputRejected, Now)));
        Assert.Equal(ErrorCode.ModelOutputRejected, ErrorOf(() => state.ProposeDecision(proposal with
        {
            RecommendedOptionId = "not-offered",
        }, ErrorCode.ModelOutputRejected, Now)));
    }

    [Fact]
    public void Proposals_need_the_current_approved_specification_and_revision()
    {
        var state = NewState(out var spec);
        var unapproved = new PlanningState(ProjectId.New(), null, [], []);

        Assert.Equal(ErrorCode.SpecificationNotApproved, ErrorOf(() => unapproved.ProposeDecision(
            PlanningScenario.Proposal(spec, "technology-stack"), ErrorCode.InvalidInput, Now)));
        Assert.Equal(ErrorCode.SpecificationConflict, ErrorOf(() => state.ProposeDecision(
            PlanningScenario.Proposal(spec, "technology-stack") with { SpecificationSha256 = Sha256Hex.Of("other").Value },
            ErrorCode.InvalidInput, Now)));
        Assert.Equal(ErrorCode.StaleDecision, ErrorOf(() => state.ProposeDecision(
            PlanningScenario.Proposal(spec, "technology-stack", expectedRevision: 1), ErrorCode.InvalidInput, Now)));
    }

    [Fact]
    public void A_new_proposal_supersedes_the_previous_revision()
    {
        var state = NewState(out var spec);

        var first = state.ProposeDecision(PlanningScenario.Proposal(spec, "technology-stack"), ErrorCode.InvalidInput, Now);
        var second = state.ProposeDecision(PlanningScenario.Proposal(spec, "technology-stack", 1) with { Rationale = "Changed." },
            ErrorCode.InvalidInput, Now);

        Assert.Equal((ArchitectureDecisionStatus.Superseded, 2), (first.Status, second.Revision));
        Assert.NotEqual(first.ProposalSha256, second.ProposalSha256);
        Assert.Equal([first, second], state.History("technology-stack"));
        Assert.Same(second, Assert.Single(state.LatestDecisions));
    }

    [Fact]
    public void Review_needs_the_exact_phrase_hash_and_open_proposal()
    {
        var state = NewState(out var spec);
        var d = state.ProposeDecision(PlanningScenario.Proposal(spec, "technology-stack"), ErrorCode.InvalidInput, Now);
        var hash = d.ProposalSha256;
        var other = Sha256Hex.Of("other").Value;

        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() =>
            state.ReviewDecision(d.Topic, 1, hash, "Approve", "static-site", "DEFER " + hash, Now)));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            state.ReviewDecision(d.Topic, 1, hash, "Accept", "static-site", "APPROVE " + hash, Now)));
        Assert.Equal(ErrorCode.StaleDecision, ErrorOf(() =>
            state.ReviewDecision(d.Topic, 1, other, "Approve", "static-site", "APPROVE " + other, Now)));
        Assert.Equal(ErrorCode.NotFound, ErrorOf(() =>
            state.ReviewDecision("architecture-style", 1, hash, "Approve", "static-site", "APPROVE " + hash, Now)));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            state.ReviewDecision(d.Topic, 1, hash, "Approve", "not-offered", "APPROVE " + hash, Now)));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            state.ReviewDecision(d.Topic, 1, hash, "Defer", "static-site", "DEFER " + hash, Now)));

        state.ReviewDecision(d.Topic, 1, hash, "Approve", "static-site", "APPROVE " + hash, Now);

        Assert.Equal((ArchitectureDecisionStatus.Approved, "static-site", Now), (d.Status, d.SelectedOptionId, d.ReviewedUtc));
        Assert.Equal(ErrorCode.StaleDecision, ErrorOf(() =>
            state.ReviewDecision(d.Topic, 1, hash, "Defer", null, "DEFER " + hash, Now)));
    }

    [Theory]
    [InlineData("static-web", null, true, false)]
    [InlineData(null, "static-web", false, true)] // The model named the profile only on the approved style.
    [InlineData("dotnet", "static-web", false, false)]
    [InlineData(null, null, false, false)]
    public void A_static_web_style_counts_only_when_the_stack_names_no_other_runtime(string? stack, string? style, bool byStack, bool byStyle)
    {
        var hash = Sha256Hex.Of("choice").Value;
        var binding = new ArchitectureBinding(ArchitectureReadinessStatus.Ready, hash, [],
        [
            new("technology-stack", 1, hash, "one", "One", "b", "t", stack),
            new("architecture-style", 1, hash, "two", "Two", "b", "t", style),
        ]);

        Assert.Equal((byStack, byStyle), (binding.StaticWeb, binding.StaticWebByStyle));
    }

    [Fact]
    public void Readiness_needs_both_topics_approved_for_the_current_specification()
    {
        var projectId = ProjectId.New();
        var interview = PlanningScenario.ApprovedInterview(projectId, Now);
        var state = new PlanningState(projectId, interview.ApprovedSpecification, [], []);
        var spec = state.Specification!;

        Assert.Equal(ArchitectureReadinessStatus.SpecificationNotApproved,
            new PlanningState(projectId, null, [], []).Architecture.Status);
        Assert.Equal(ArchitectureReadinessStatus.NoDecisions, state.Architecture.Status);

        var stack = state.ProposeDecision(PlanningScenario.Proposal(spec, "technology-stack"), ErrorCode.InvalidInput, Now);
        state.ReviewDecision(stack.Topic, 1, stack.ProposalSha256, "Defer", null, "DEFER " + stack.ProposalSha256, Now);
        Assert.Equal((ArchitectureReadinessStatus.Incomplete, 2), (state.Architecture.Status, state.Architecture.BlockingTopics.Count));

        var ready = PlanningScenario.Approved(state = new PlanningState(projectId, spec, [], []), Now).Architecture;
        Assert.True(ready.Ready);
        Assert.Equal(["technology-stack", "architecture-style"], ready.ApprovedChoices.Select(c => c.Topic));
        Assert.True(Sha256Hex.IsValid(ready.Sha256));

        // A newer specification makes every decision stale.
        interview.CommitTurn(interview.LastSequence, "Actually, add tags.", PlanningScenario.Model,
            new InterviewReply("Which tags?", false), Now);
        var stale = new PlanningState(projectId, interview.LatestSpecification, state.LatestDecisions, []);
        Assert.Equal(ArchitectureReadinessStatus.SpecificationNotApproved, stale.Architecture.Status);
        Assert.All(stale.LatestDecisions, d => Assert.False(stale.IsCurrent(d)));
    }

    [Fact]
    public void Architecture_hash_is_frozen()
    {
        // Changing the binding hash breaks every stored plan; this golden value makes that visible.
        var projectId = new ProjectId("0123456789abcdef0123456789abcdef");
        var spec = PlanningScenario.ApprovedInterview(projectId, Now).ApprovedSpecification!;

        var binding = PlanningScenario.Approved(new PlanningState(projectId, spec, [], []), Now).Architecture;

        Assert.Equal("91ee7d78246cf21e68c0ea85a00457fad3c087aff75c8faf528a16e60df43905", binding.Sha256);
    }
}

public sealed class ImplementationPlanTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static ErrorCode ErrorOf(Action action) => Assert.Throws<DomainException>(action).Error;

    private static PlanningState Ready()
    {
        var projectId = ProjectId.New();
        var spec = PlanningScenario.ApprovedInterview(projectId, Now).ApprovedSpecification!;
        return PlanningScenario.Approved(new PlanningState(projectId, spec, [], []), Now);
    }

    private static ImplementationWorkItem Task(string id, params string[] dependsOn) =>
        new(id, "Task title", "Implement the described behaviour.", dependsOn, ["Observable behaviour holds"]);

    public static TheoryData<ImplementationOutline> InvalidOutlines => new()
    {
        PlanningScenario.Outline with { Tasks = [] },
        PlanningScenario.Outline with { Tasks = [.. Enumerable.Range(0, 9).Select(i => Task($"task-{i}"))] },
        PlanningScenario.Outline with { Tasks = [Task("first", "second"), Task("second")] },
        PlanningScenario.Outline with { Tasks = [Task("first", "first")] },
        PlanningScenario.Outline with { Tasks = [Task("first"), Task("second", "first", "first")] },
        PlanningScenario.Outline with { Tasks = [Task("first"), Task("first")] },
        PlanningScenario.Outline with { Tasks = [Task("First")] },
        PlanningScenario.Outline with { Tasks = [Task("first") with { AcceptanceCriteria = ["short"] }] },
        PlanningScenario.Outline with { Tasks = [Task("first") with { Description = "Has a\rcarriage return." }] },
        PlanningScenario.Outline with { TestStrategy = [] },
        PlanningScenario.Outline with { Summary = "Too short" },
        PlanningScenario.Outline with { Risks = [.. Enumerable.Repeat("A known risk here", 9)] },
    };

    [Theory]
    [MemberData(nameof(InvalidOutlines))]
    public void Outlines_follow_the_v1_bounds(ImplementationOutline outline) =>
        Assert.Equal(ErrorCode.ModelOutputRejected, ErrorOf(() => ImplementationOutline.Validate(outline)));

    [Fact]
    public void Valid_outline_is_trimmed() =>
        Assert.Equal("Task title", ImplementationOutline.Validate(PlanningScenario.Outline with
        {
            Tasks = [Task("first") with { Title = "  Task title  " }],
        }).Tasks[0].Title);

    [Fact]
    public void Plan_binds_the_exact_specification_and_architecture()
    {
        var state = Ready();
        var spec = state.Specification!;
        var arch = state.Architecture.Sha256;
        var outline = PlanningScenario.Outline;

        Assert.Equal(ErrorCode.ArchitectureConflict, ErrorOf(() =>
            state.ProposePlan(0, spec.Version, spec.Sha256, Sha256Hex.Of("x").Value, PlanningScenario.Model, outline, Now)));
        Assert.Equal(ErrorCode.SpecificationConflict, ErrorOf(() =>
            state.ProposePlan(0, spec.Version + 1, spec.Sha256, arch, PlanningScenario.Model, outline, Now)));
        Assert.Equal(ErrorCode.StaleImplementationPlan, ErrorOf(() =>
            state.ProposePlan(1, spec.Version, spec.Sha256, arch, PlanningScenario.Model, outline, Now)));

        var plan = state.ProposePlan(0, spec.Version, spec.Sha256, arch, PlanningScenario.Model, outline, Now);

        Assert.Equal((1, ImplementationPlanStatus.Proposed, arch), (plan.Revision, plan.Status, plan.ArchitectureSha256));
        Assert.Equal(outline.Tasks.Select(t => t.Id), plan.Outline.Tasks.Select(t => t.Id));
        Assert.True(state.IsCurrent(plan));
    }

    [Fact]
    public void Planning_without_approved_architecture_is_a_conflict()
    {
        var projectId = ProjectId.New();
        var spec = PlanningScenario.ApprovedInterview(projectId, Now).ApprovedSpecification!;
        var state = new PlanningState(projectId, spec, [], []);

        Assert.Equal(ErrorCode.ArchitectureConflict, ErrorOf(() => state.ProposePlan(0, spec.Version, spec.Sha256,
            Sha256Hex.Of("x").Value, PlanningScenario.Model, PlanningScenario.Outline, Now)));
        Assert.Equal(ErrorCode.PlanNotApproved, ErrorOf(() => state.RequireCurrentApprovedPlan()));
    }

    [Fact]
    public void Approval_needs_the_exact_phrase_and_current_approvals()
    {
        var state = Ready();
        var plan = PlanningScenario.Planned(state = new PlanningState(state.ProjectId, state.Specification, [], []), Now);
        var hash = plan.PlanSha256;

        Assert.Equal(ErrorCode.ApprovalMismatch, ErrorOf(() => state.ApprovePlan(1, hash, "APPROVE " + hash.ToUpperInvariant(), Now)));
        Assert.Equal(ErrorCode.StaleImplementationPlan, ErrorOf(() =>
            state.ApprovePlan(1, Sha256Hex.Of("x").Value, "APPROVE " + Sha256Hex.Of("x").Value, Now)));

        state.ApprovePlan(1, hash, "APPROVE " + hash, Now);

        Assert.Same(plan, state.RequireCurrentApprovedPlan());
        Assert.Equal(ErrorCode.StaleImplementationPlan, ErrorOf(() => state.ApprovePlan(1, hash, "APPROVE " + hash, Now)));
    }

    [Fact]
    public void Reopening_an_architecture_decision_makes_the_plan_stale()
    {
        var state = Ready();
        var plan = PlanningScenario.Planned(state = new PlanningState(state.ProjectId, state.Specification, [], []), Now);
        state.ApprovePlan(1, plan.PlanSha256, "APPROVE " + plan.PlanSha256, Now);

        state.ProposeDecision(PlanningScenario.Proposal(state.Specification!, "architecture-style", 1), ErrorCode.InvalidInput, Now);

        Assert.False(state.IsCurrent(plan));
        Assert.Equal(ErrorCode.ArchitectureConflict, ErrorOf(() => state.RequireCurrentApprovedPlan()));
    }
}
