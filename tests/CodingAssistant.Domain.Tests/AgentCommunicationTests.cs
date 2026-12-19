using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class AgentCommunicationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static (EngineeringRunState Run, DelegationState Policy, CommunicationContext Context) Ready()
    {
        var planning = PlanningScenario.WithApprovedPlan(Now);
        var run = EngineeringRunState.Admit(planning, PlanningScenario.Model, Now);
        run.StartTask("notes-page", Now);
        var delegation = new DelegationState(planning, []);
        var policy = delegation.Propose(0, run.Run.PlanSha256, ["SendMessage"], Now);
        delegation.Approve(policy.Revision, policy.PolicySha256, "APPROVE " + policy.PolicySha256, Now);
        return (run, delegation, new CommunicationContext(run.Run.ProjectId, run.Run.Id, "notes-page", 1,
            AgentRole.SoftwareEngineer, run.Run.PlanSha256, run.SourceFingerprint(), policy.Revision, policy.PolicySha256,
            HexId.New()));
    }

    private static CommunicationDraft Recommendation() =>
        new("ProductOwner", "Recommendation", "Inspect the listing logic.");

    private static ErrorCode ErrorOf(Action action) => Assert.Throws<DomainException>(action).Error;

    [Fact]
    public void Exact_current_policy_authorizes_message_only()
    {
        var (run, policy, context) = Ready();
        var proposal = AgentCommunication.Validate(context, Recommendation());

        AgentCommunication.RequireCurrent(proposal, policy, run, run.Run.Id);

        Assert.Equal(AgentRole.ProductOwner, proposal.To);
        Assert.Equal(ErrorCode.DelegationNotAuthorized, ErrorOf(() =>
            policy.Authorize(AgentRole.SoftwareEngineer, DelegatedOperation.WriteSource, context.PolicyRevision, context.PolicySha256)));
    }

    [Theory]
    [InlineData("TaskAssignment")]
    [InlineData("TaskCompleted")]
    [InlineData("Verified")]
    [InlineData("FindingRaised")]
    [InlineData("RepairRequested")]
    [InlineData("CompletionRequested")]
    public void Model_cannot_emit_host_receipts_or_other_roles_actions(string kind)
    {
        var (_, _, context) = Ready();
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            AgentCommunication.Validate(context, Recommendation() with { Kind = kind })));
    }

    [Theory]
    [InlineData("SoftwareEngineer")]
    [InlineData("1")]
    [InlineData("technicallead")]
    [InlineData("Unknown")]
    public void Recipient_must_be_the_hub_or_reject_invalid_roles(string to)
    {
        var (_, _, context) = Ready();
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            AgentCommunication.Validate(context, Recommendation() with { ToAgent = to })));
    }

    [Theory]
    [InlineData(AgentRole.TechnicalLead, AgentRole.ProductOwner)]
    [InlineData(AgentRole.ProductOwner, AgentRole.QaEngineer)]
    public void Explicit_messages_use_only_hub_spoke_routes(AgentRole from, AgentRole to)
    {
        var (_, _, context) = Ready();
        var proposal = AgentCommunication.Validate(context with { From = from },
            Recommendation() with { ToAgent = to.ToString() });
        Assert.Equal(to, proposal.To);
    }

    [Fact]
    public void Explicit_spoke_to_spoke_messages_are_rejected()
    {
        var (_, _, context) = Ready();
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() => AgentCommunication.Validate(
            context with { From = AgentRole.TechnicalLead },
            Recommendation() with { ToAgent = AgentRole.QaEngineer.ToString() })));
    }

    [Fact]
    public void Challenge_requires_exact_issue_and_architecture_references()
    {
        var (_, _, context) = Ready();
        var challenge = Recommendation() with { Kind = "FindingChallenged" };
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() => AgentCommunication.Validate(context, challenge)));
        var evidence = challenge with
        {
            IssueId = Sha256Hex.Of("issue").Value,
            ArchitectureChoiceSha256 = Sha256Hex.Of("choice").Value,
        };
        Assert.Equal(evidence, AgentCommunication.Validate(context, evidence).Draft);
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            AgentCommunication.Validate(context, evidence with { Kind = "Recommendation" })));
    }

    [Fact]
    public void Revoked_policy_stale_source_and_foreign_project_are_refused()
    {
        var (run, policy, context) = Ready();
        var proposal = AgentCommunication.Validate(context, Recommendation());
        Assert.Equal(ErrorCode.StaleSourceRun, ErrorOf(() =>
            AgentCommunication.RequireCurrent(proposal, policy, run, HexId.New())));
        var wrongSource = AgentCommunication.Validate(context with { SourceSha256 = Sha256Hex.Of("stale").Value }, Recommendation());
        Assert.Equal(ErrorCode.StaleSourceRun, ErrorOf(() =>
            AgentCommunication.RequireCurrent(wrongSource, policy, run, run.Run.Id)));
        var foreign = AgentCommunication.Validate(context with { ProjectId = ProjectId.New() }, Recommendation());
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            AgentCommunication.RequireCurrent(foreign, policy, run, run.Run.Id)));
        policy.Revoke(context.PolicyRevision, context.PolicySha256, "REVOKE " + context.PolicySha256);
        Assert.Equal(ErrorCode.DelegationNotAuthorized, ErrorOf(() =>
            AgentCommunication.RequireCurrent(proposal, policy, run, run.Run.Id)));
    }

    [Fact]
    public void Reply_must_be_same_conversation_and_sender_a_participant()
    {
        var (_, _, context) = Ready();
        var first = AgentCommunication.Validate(context, Recommendation());
        var prior = new CommunicationReceipt(1, first, 0);
        var replyContext = context with { From = AgentRole.ProductOwner, MessageId = HexId.New() };
        var reply = AgentCommunication.Validate(replyContext,
            new CommunicationDraft("SoftwareEngineer", "ClarificationProvided", "Review the current source.", ReplyTo: 1));

        Assert.Equal(1, AgentCommunication.NewDepth(reply, 1, prior));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            AgentCommunication.NewDepth(reply with { Context = replyContext with { AssignmentSequence = 2 } }, 1, prior)));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            AgentCommunication.NewDepth(reply with { Context = replyContext with { From = AgentRole.TechnicalLead } }, 1, prior)));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            AgentCommunication.NewDepth(reply with { Context = replyContext with { PolicyRevision = 2 } }, 1, prior)));
        Assert.Equal(ErrorCode.ProjectSizeLimit, ErrorOf(() =>
            AgentCommunication.NewDepth(reply, AgentCommunication.MaxConversationMessages, prior)));
        Assert.Equal(ErrorCode.ProjectSizeLimit, ErrorOf(() =>
            AgentCommunication.NewDepth(reply, 1, prior with { Depth = AgentCommunication.MaxReplyDepth })));
    }

    [Fact]
    public void Replay_is_exact_and_summary_is_bounded()
    {
        var (_, _, context) = Ready();
        var proposal = AgentCommunication.Validate(context, Recommendation());
        var prior = new CommunicationReceipt(1, proposal, 0);
        Assert.False(AgentCommunication.IsExactReplay(proposal, null));
        Assert.True(AgentCommunication.IsExactReplay(proposal, prior));
        Assert.Equal(ErrorCode.IdempotencyConflict, ErrorOf(() =>
            AgentCommunication.IsExactReplay(proposal with { Draft = Recommendation() with { Summary = "Different message." } }, prior)));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            AgentCommunication.Validate(context, Recommendation() with { Summary = new string('x', AgentCommunication.MaxSummaryCharacters + 1) })));
        Assert.Equal(ErrorCode.InvalidInput, ErrorOf(() =>
            AgentCommunication.Validate(context, Recommendation() with { Summary = "line one\nline two" })));
    }
}
