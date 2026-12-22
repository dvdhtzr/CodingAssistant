using CodingAssistant.Domain.Agents;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Why the host, not the model, chose a Technical Lead step. Saved with the message.</summary>
public static class HostStepReasons
{
    /// <summary>The saved evidence allowed exactly one step, so no model was asked.</summary>
    public const string OnlyStep = "OnlyAllowedStep";

    /// <summary>Every model attempt was rejected.</summary>
    public const string RepliesRejected = "ModelRepliesRejected";

    /// <summary>The model gave no answer: it ran out of time, stopped, or could not be reached.</summary>
    public const string NoAnswer = "ModelDidNotAnswer";

    public static bool IsValid(string? reason) => reason is OnlyStep or RepliesRejected or NoAnswer;
}

/// <summary>What the saved reviews of one exact source say, as far as choosing a next step is concerned.</summary>
public enum ReviewStanding
{
    Needed,
    Running,
    Clean,
    HasFindings,
}

/// <summary>A finished review of the exact current source is final: asking for it again would only repeat it.
/// A changed source, or a review that failed or was stopped, still allows a request.</summary>
public static class FinishedReviews
{
    public static IReadOnlyList<AgentRole> Of(ReviewStanding lead, ReviewStanding qa) =>
    [
        .. new[] { (Role: AgentRole.LeadSoftwareEngineer, Standing: lead), (Role: AgentRole.QaEngineer, Standing: qa) }
            .Where(r => r.Standing is ReviewStanding.Clean or ReviewStanding.HasFindings).Select(r => r.Role),
    ];

    public static bool RequestedAgain(CommunicationDraft draft, IReadOnlyList<AgentRole> finished) =>
        draft.Kind == "ReviewRequested" && Enum.TryParse<AgentRole>(draft.RequestedRole, out var role) && finished.Contains(role);
}

/// <summary>
/// One next step the host may take on the Technical Lead's behalf. The host can ask for a missing independent
/// review or hand the work to the owner. It can never request a repair.
/// </summary>
public sealed record HostStep(string Kind, string Summary, string? RequestedRole = null)
{
    private static readonly HostStep AskOwner =
        new("BlockerRaised", "The Technical Lead model did not settle on a next step. The owner needs to decide how this work continues.");

    /// <summary>The allowed steps, safest first. Never empty.</summary>
    public static IReadOnlyList<HostStep> Allowed(ReviewStanding lead, ReviewStanding qa, bool continuation)
    {
        // A continuation decides on an authorized repair. Without a model decision, only the owner may continue it.
        if (continuation)
        {
            return [AskOwner];
        }

        var steps = new List<HostStep>();
        if (lead == ReviewStanding.Needed)
        {
            steps.Add(Review(AgentRole.LeadSoftwareEngineer, "Lead Software Engineer"));
        }

        if (qa == ReviewStanding.Needed)
        {
            steps.Add(Review(AgentRole.QaEngineer, "QA Engineer"));
        }

        if (lead == ReviewStanding.HasFindings || qa == ReviewStanding.HasFindings)
        {
            steps.Add(new("BlockerRaised", "The current independent reviews have open findings. The owner needs to decide how they are fixed."));
        }

        if (lead == ReviewStanding.Clean && qa == ReviewStanding.Clean)
        {
            steps.Add(new("CompletionRequested", "Both current static reviews finished without findings. Nothing has been executed or tested."));
        }

        return steps.Count > 0 ? steps : [AskOwner];
    }

    /// <summary>
    /// The step to take without asking the model, or null when there is a real choice. Findings always leave a
    /// choice, because the model may then request a repair, which the host may not.
    /// </summary>
    public static HostStep? Only(ReviewStanding lead, ReviewStanding qa, bool continuation) =>
        !continuation && lead is ReviewStanding.Needed or ReviewStanding.Clean && qa is ReviewStanding.Needed or ReviewStanding.Clean &&
        Allowed(lead, qa, continuation) is [var only] ? only : null;

    public CommunicationProposal Propose(CommunicationContext context, string reason)
    {
        if (!HostStepReasons.IsValid(reason))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var draft = new CommunicationDraft(nameof(AgentRole.ProductOwner), Kind, Summary, RequestedRole: RequestedRole);
        return AgentCommunication.Validate(context, draft) with { HostReason = reason };
    }

    private static HostStep Review(AgentRole role, string name) =>
        new("ReviewRequested", $"The current source has no finished {name} review.", role.ToString());
}
