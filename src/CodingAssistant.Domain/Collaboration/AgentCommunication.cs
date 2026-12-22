using System.Text.Json.Serialization;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Trusted invocation scope, never deserialized from a model reply or accepted from an HTTP caller.</summary>
public sealed record CommunicationContext(ProjectId ProjectId, string RunId, string WorkItemId, long AssignmentSequence,
    AgentRole From, string PlanSha256, string SourceSha256, int PolicyRevision, string PolicySha256, string MessageId);

/// <summary>Untrusted agent proposal. No sender, source, policy, approval, execution or completion fields.</summary>
public sealed record CommunicationDraft(string ToAgent, string Kind, string Summary, long? ReplyTo = null,
    long? EvidenceSequence = null, string? IssueId = null, string? ArchitectureChoiceSha256 = null,
    string? RequestedRole = null);

/// <summary>A proposal that passed the structural/role gate. It still has no dispatch or write authority.
/// <paramref name="HostReason"/> is set only when the host chose the step itself; a model reply can never set it.</summary>
public sealed record CommunicationProposal(CommunicationContext Context, AgentRole To, CommunicationDraft Draft,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HostReason = null)
{
    /// <summary>True when the saved content still passes every structural and role check.</summary>
    public bool IsValid() => (HostReason is null || HostStepReasons.IsValid(HostReason)) &&
        AgentCommunication.Validate(Context, Draft) with { HostReason = HostReason } == this;
}

/// <summary>One previously committed communication, supplied by the durable store for reply/idempotency checks.
/// A host-chosen step has no lease, because no model wrote it.</summary>
public sealed record CommunicationReceipt(long Sequence, CommunicationProposal Proposal, int Depth,
    string? SessionId = null, int SessionRevision = 0, string? LeaseId = null, DateTimeOffset? CreatedUtc = null);

public static class AgentCommunication
{
    public const int MaxConversationMessages = 64;
    public const int MaxReplyDepth = 8;
    public const int MaxSummaryCharacters = 1200;

    /// <summary>Every message kind. <see cref="Validate"/> decides which of them a given role may send.</summary>
    public static readonly IReadOnlyList<string> Kinds =
    [
        "ClarificationRequested", "ClarificationProvided", "Recommendation", "BlockerRaised", "ReviewRequested",
        "FindingRaised", "FindingChallenged", "RepairRequested", "CompletionRequested",
    ];

    public static CommunicationProposal Validate(CommunicationContext context, CommunicationDraft draft)
    {
        if (!HexId.IsValid(context.ProjectId.Value) || !HexId.IsValid(context.RunId) || !HexId.IsValid(context.MessageId) ||
            string.IsNullOrWhiteSpace(context.WorkItemId) || context.WorkItemId.Length > 80 ||
            context.WorkItemId.Any(char.IsControl) || context.AssignmentSequence < 1 || context.PolicyRevision < 1 ||
            !Sha256Hex.IsValid(context.PlanSha256) || !Sha256Hex.IsValid(context.SourceSha256) ||
            !Sha256Hex.IsValid(context.PolicySha256) || !Enum.IsDefined(context.From) ||
            !Enum.GetNames<AgentRole>().Contains(draft.ToAgent, StringComparer.Ordinal) ||
            !Enum.TryParse<AgentRole>(draft.ToAgent, out var to) || to == context.From ||
            // Product Owner is the coordination hub. Agent communications may only
            // travel between the hub and one spoke; spokes never address each other.
            (context.From != AgentRole.ProductOwner && to != AgentRole.ProductOwner) ||
            string.IsNullOrWhiteSpace(draft.Summary) || draft.Summary.Length > MaxSummaryCharacters ||
            draft.Summary.Any(char.IsControl) || draft.ReplyTo is <= 0 || draft.EvidenceSequence is <= 0 ||
            !KindAllowed(context.From, draft.Kind) ||
            !RequestedRoleAllowed(draft.Kind, draft.RequestedRole) ||
            (draft.Kind == "FindingChallenged"
                ? !Sha256Hex.IsValid(draft.IssueId) || !Sha256Hex.IsValid(draft.ArchitectureChoiceSha256)
                : draft.IssueId is not null || draft.ArchitectureChoiceSha256 is not null))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        AgentCapabilities.Require(context.From, AgentCapability.SendMessage);
        AgentCapabilities.Require(to, AgentCapability.SendMessage);
        return new CommunicationProposal(context, to, draft);
    }

    /// <summary>Recheck immediately before persistence, with source, latest run and policy read in the same
    /// transaction. The store must additionally prove the exact durable assignment, invocation, evidence and
    /// challenge references. This method alone cannot authorize publication or any other agent operation.</summary>
    public static void RequireCurrent(CommunicationProposal proposal, DelegationState delegation, EngineeringRunState source,
        string latestRunId)
    {
        var context = proposal.Context;
        if (!proposal.IsValid() || delegation.ProjectId != context.ProjectId ||
            source.Run.ProjectId != context.ProjectId || source.Run.Id != context.RunId)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        source.RequireBinding();
        if (latestRunId != context.RunId || source.Run.PlanSha256 != context.PlanSha256 ||
            source.SourceFingerprint() != context.SourceSha256)
        {
            throw new DomainException(ErrorCode.StaleSourceRun);
        }

        delegation.Authorize(context.From, DelegatedOperation.SendMessage, context.PolicyRevision, context.PolicySha256);
        if (delegation.CurrentPlan?.PlanSha256 != context.PlanSha256)
        {
            throw new DomainException(ErrorCode.StaleImplementationPlan);
        }
    }

    /// <summary>Exact replay is permitted only after current authority is rechecked; changed content conflicts.
    /// The repository must scope the message-ID lookup by project and commit the unique ID atomically.</summary>
    public static bool IsExactReplay(CommunicationProposal proposal, CommunicationReceipt? prior)
    {
        if (prior is null)
        {
            return false;
        }

        if (prior.Sequence < 1 || prior.Proposal != proposal)
        {
            throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        return true;
    }

    /// <summary>Checks bounded conversation depth and size for new messages. A reply must reference a participant's
    /// exact same project/run/assignment/source conversation. The count and prior receipt are store-derived.</summary>
    public static int NewDepth(CommunicationProposal proposal, int existingCount, CommunicationReceipt? parent)
    {
        if (existingCount < 0 || existingCount >= MaxConversationMessages)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        if (proposal.Draft.ReplyTo is null)
        {
            return parent is null ? 0 : throw new DomainException(ErrorCode.InvalidInput);
        }

        if (parent is null || parent.Sequence != proposal.Draft.ReplyTo ||
            !SameConversation(proposal.Context, parent.Proposal.Context) ||
            (parent.Proposal.Context.From != proposal.Context.From && parent.Proposal.To != proposal.Context.From) ||
            parent.Depth < 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (parent.Depth >= MaxReplyDepth)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return parent.Depth + 1;
    }

    private static bool SameConversation(CommunicationContext a, CommunicationContext b) =>
        a.ProjectId == b.ProjectId && a.RunId == b.RunId && a.WorkItemId == b.WorkItemId &&
        a.AssignmentSequence == b.AssignmentSequence && a.PlanSha256 == b.PlanSha256 &&
        a.SourceSha256 == b.SourceSha256 && a.PolicyRevision == b.PolicyRevision && a.PolicySha256 == b.PolicySha256;

    private static bool KindAllowed(AgentRole from, string kind) => kind switch
    {
        "ClarificationRequested" or "ClarificationProvided" or "Recommendation" or "BlockerRaised" => true,
        "ReviewRequested" => from is AgentRole.TechnicalLead or AgentRole.SoftwareEngineer,
        "FindingRaised" => from is AgentRole.LeadSoftwareEngineer or AgentRole.QaEngineer,
        "FindingChallenged" => from == AgentRole.SoftwareEngineer,
        "RepairRequested" => from is AgentRole.TechnicalLead or AgentRole.ProductOwner,
        "CompletionRequested" => from is AgentRole.TechnicalLead or AgentRole.ProductOwner,
        _ => false,
    };

    private static bool RequestedRoleAllowed(string kind, string? requestedRole) => kind switch
    {
        "ReviewRequested" => requestedRole is not null &&
            Enum.TryParse<AgentRole>(requestedRole, out _),
        "RepairRequested" => requestedRole == AgentRole.SoftwareEngineer.ToString(),
        _ => requestedRole is null,
    };
}
