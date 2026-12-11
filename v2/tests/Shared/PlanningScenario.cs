using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Tests.Shared;

/// <summary>Builds a project's planning history step by step: approved specification, decisions, plan.</summary>
internal static class PlanningScenario
{
    public const string Model = "qwen2.5-coder:14b";

    public static readonly ArchitectureOption[] Options =
    [
        new("static-site", "Static site", "Simple to host offline", "No server-side logic", "static-web"),
        new("small-api", "Small local API", "Room for server logic", "More moving parts", null),
    ];

    public static ImplementationOutline Outline { get; } = new("Build the notes app as one small vertical slice first.",
        [
            new ImplementationWorkItem("notes-page", "Notes page", "Write the notes page markup and script.", [],
                ["The page lists saved notes"]),
            new ImplementationWorkItem("note-storage", "Note storage", "Persist notes in browser local storage.", ["notes-page"],
                ["Notes survive a page reload"]),
        ],
        ["Open the page in a browser and add a note"], []);

    /// <summary>An interview with one approved specification (its entities are in <see cref="Interview.Added"/>).</summary>
    public static Interview ApprovedInterview(ProjectId projectId, DateTimeOffset now, string model = Model,
        string? specification = null)
    {
        var interview = new Interview(projectId, null, [], []);
        interview.CommitTurn(0, null, model, new InterviewReply("Who are the users?", false), now);
        interview.CommitTurn(1, "Me", model, new InterviewReply("What should it do?", false), now);
        var draft = interview.CommitDraft(3, model, specification ?? ("# Notes\n\n" + new string('s', 200)), now);
        interview.Approve(draft.Version, draft.Sha256, now);
        return interview;
    }

    public static ArchitectureProposal Proposal(Specification specification, string topic, int expectedRevision = 0) =>
        new(topic, expectedRevision, specification.Version, specification.Sha256, Options[0].Id, "Smallest thing that works.",
            Options);

    /// <summary>Proposes and approves both topics.</summary>
    public static PlanningState Approved(PlanningState state, DateTimeOffset now)
    {
        foreach (var topic in ArchitectureDecision.Topics)
        {
            var decision = state.ProposeDecision(Proposal(state.Specification!, topic), Domain.ErrorCode.InvalidInput, now);
            state.ReviewDecision(topic, decision.Revision, decision.ProposalSha256, "Approve", Options[0].Id,
                "APPROVE " + decision.ProposalSha256, now);
        }

        return state;
    }

    /// <summary>Approves both topics and proposes a plan.</summary>
    public static ImplementationPlan Planned(PlanningState state, DateTimeOffset now)
    {
        Approved(state, now);
        var spec = state.Specification!;
        return state.ProposePlan(0, spec.Version, spec.Sha256, state.Architecture.Sha256, Model, Outline, now);
    }

    /// <summary>Approves both topics, then proposes and approves a plan.</summary>
    public static ImplementationPlan ApprovedPlan(PlanningState state, DateTimeOffset now)
    {
        var plan = Planned(state, now);
        return state.ApprovePlan(plan.Revision, plan.PlanSha256, "APPROVE " + plan.PlanSha256, now);
    }

    /// <summary>A fresh project's planning state with an approved plan.</summary>
    public static PlanningState WithApprovedPlan(DateTimeOffset now)
    {
        var projectId = ProjectId.New();
        var state = new PlanningState(projectId, ApprovedInterview(projectId, now).ApprovedSpecification, [], []);
        ApprovedPlan(state, now);
        return state;
    }
}
