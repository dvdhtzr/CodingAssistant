using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class CoordinationPlanningTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);
    private static readonly string ModelDigest = Sha256Hex.Of("fixture-model").Value;

    private static CoordinationGrant Approve(Project project, Interview interview, PlanningState planning)
    {
        var grant = CoordinationGrant.Propose(new(1, project.Id.Value, HexId.New(), 1, CoordinationPhase.Planning,
            CoordinationPlanning.CaptureBaseline(project, interview, planning, null),
            [.. CoordinationOperations.For(CoordinationPhase.Planning)],
            [.. CoordinationOperations.ModelRoles(CoordinationPhase.Planning)
                .Select(role => new CoordinationModel(role, PlanningScenario.Model, ModelDigest))],
            CoordinationGrantBinding.OrdinaryContext, Now, Now.AddHours(1)));
        grant.Approve(1, grant.BindingSha256, "APPROVE COORDINATION " + grant.BindingSha256, Now);
        return grant;
    }

    private static CoordinationIntent Finish(CoordinationGrant grant, IReadOnlyList<CoordinationIntent> history,
        CoordinationPlanningInput input, string result)
    {
        var binding = new CoordinationIntentBinding(1, grant.ProjectId.Value, grant.Id, grant.Revision,
            grant.BindingSha256, input.Operation, input.PredecessorSha256, input.Digest(), HexId.New(),
            CoordinationOperations.Role(input.Operation), input.Model, input.ModelDigest, null);
        CoordinationHistory.RequireAvailable(grant, history, binding, Now);
        var intent = CoordinationIntent.Reserve(grant, binding, Now);
        intent.Succeed(grant, intent.JobId, 1, result, Now);
        return intent;
    }

    [Fact]
    public void Missing_proposals_progress_only_after_exact_saved_artifacts_and_owner_approvals()
    {
        var project = Project.Create(HexId.New(), "Notes", "Save notes offline", Now);
        var interview = new Interview(project.Id, null, [], []);
        var planning = new PlanningState(project.Id, null, [], []);
        var grant = Approve(project, interview, planning);
        List<CoordinationIntent> history = [];
        CoordinationPlanningSelection Select() => CoordinationPlanning.Select(grant, history, project, interview, planning, null, Now);

        Assert.Equal("ProductOwnerAnswers", Select().Reason);
        interview.CommitTurn(0, null, PlanningScenario.Model, new InterviewReply("Who uses the notes app?", false), Now);
        interview.CommitTurn(1, "Personal use", PlanningScenario.Model, new InterviewReply("Requirements are ready for review.", true), Now);
        var draftInput = Select().Input!;
        Assert.Equal(CoordinationOperation.DraftSpecification, draftInput.Operation);
        Assert.Equal(3, draftInput.InterviewSequence);

        var spec = interview.CommitDraft(3, PlanningScenario.Model, "# Notes\n" + new string('s', 200), Now);
        planning = new PlanningState(project.Id, spec, [], []);
        Assert.Equal(CoordinationPlanningDisposition.Blocked, Select().Disposition);
        history.Add(Finish(grant, history, draftInput, spec.Sha256));
        Assert.Equal("ApproveSpecification", Select().Reason);
        interview.Approve(spec.Version, spec.Sha256, Now);

        foreach (var topic in ArchitectureDecision.Topics)
        {
            var input = Select().Input!;
            Assert.Equal(topic, input.Topic);
            var decision = planning.ProposeDecision(PlanningScenario.Proposal(spec, topic), ErrorCode.InvalidInput, Now);
            history.Add(Finish(grant, history, input, decision.ProposalSha256));
            Assert.Equal(CoordinationPlanningDisposition.WaitingForOwner, Select().Disposition);
            planning.ReviewDecision(topic, decision.Revision, decision.ProposalSha256, "Approve",
                PlanningScenario.Options[0].Id, "APPROVE " + decision.ProposalSha256, Now);
        }

        var planInput = Select().Input!;
        Assert.Equal(CoordinationOperation.DraftPlan, planInput.Operation);
        var plan = planning.ProposePlan(0, spec.Version, spec.Sha256, planning.Architecture.Sha256,
            PlanningScenario.Model, PlanningScenario.Outline, Now);
        history.Add(Finish(grant, history, planInput, plan.PlanSha256));
        Assert.Equal("ApprovePlan", Select().Reason);
        planning.ApprovePlan(plan.Revision, plan.PlanSha256, "APPROVE " + plan.PlanSha256, Now);
        Assert.Equal(CoordinationPlanningDisposition.Completed, Select().Disposition);

        interview.CommitTurn(3, "Change the scope", PlanningScenario.Model, new InterviewReply("What scope changed?", false), Now);
        Assert.Equal(CoordinationPlanningDisposition.Blocked, Select().Disposition);
    }

    [Fact]
    public void Retained_proposal_is_exact_and_never_replaced_automatically()
    {
        var project = Project.Create(HexId.New(), "Notes", "Save notes offline", Now);
        var interview = PlanningScenario.ApprovedInterview(project.Id, Now);
        var spec = interview.ApprovedSpecification!;
        var planning = new PlanningState(project.Id, spec, [], []);
        var proposal = planning.ProposeDecision(PlanningScenario.Proposal(spec, "technology-stack"), ErrorCode.InvalidInput, Now);
        var grant = Approve(project, interview, planning);
        Assert.Equal(proposal.ProposalSha256, grant.Binding().Baseline.TechnologyProposalSha256);
        Assert.Equal("ApproveTechnologyStack", CoordinationPlanning.Select(grant, [], project, interview, planning, null, Now).Reason);
        planning.ReviewDecision(proposal.Topic, proposal.Revision, proposal.ProposalSha256, "Defer", null,
            "DEFER " + proposal.ProposalSha256, Now);
        Assert.Equal(CoordinationPlanningDisposition.Blocked,
            CoordinationPlanning.Select(grant, [], project, interview, planning, null, Now).Disposition);
    }
}
