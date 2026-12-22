using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Agents.Planning;

/// <summary>
/// Tells the Technical Lead model what was wrong with its last reply. The domain parser alone decides whether a
/// reply is valid; these messages only explain. They are fixed host text and never repeat what the model wrote.
/// </summary>
internal static class TechnicalLeadCorrections
{
    private const string NotOneObject =
        "It was not exactly one JSON object that contains only the allowed fields, each used once, with no other text.";
    private const string TooLong = "It was too long. Keep every text field short.";

    /// <summary>The correction for a rejected message, or null when the reply is valid.</summary>
    internal static string? Communication(CommunicationContext scope, IReadOnlyList<AgentRole> finished, string reply)
    {
        CommunicationDraft? draft = null;
        try
        {
            draft = CommunicationSubmission.ReadDraft(reply);
            _ = AgentCommunication.Validate(scope, draft);
            // A new decision starts a conversation, so it cannot point at an earlier message.
            if (reply.Length <= CommunicationSubmission.MaxReplyCharacters && draft.ReplyTo is null && draft.EvidenceSequence is null)
            {
                return FinishedReviews.RequestedAgain(draft, finished) ? Compose([AlreadyFinished(finished)]) : null;
            }
        }
        catch (DomainException)
        {
            // Explained below.
        }

        return Compose(reply.Length > CommunicationSubmission.MaxReplyCharacters ? [TooLong]
            : draft is null ? [NotOneObject] : Problems(draft));
    }

    /// <summary>The correction for a rejected classification, or null when the reply is valid.</summary>
    internal static string? Triage(DelegatedTriageWork work, string reply)
    {
        DelegatedTriageDraft? draft = null;
        try
        {
            draft = DelegatedTriageReply.ReadDraft(reply);
            _ = DelegatedTriageReply.Parse(work.Job.Binding, work.Proposal, work.Source, reply);
            return null;
        }
        catch (DomainException rejected) when (rejected.Error != ErrorCode.SourceChanged)
        {
            return Compose(reply.Length > DelegatedTriageReply.MaxReplyCharacters ? [TooLong]
                : draft is null ? [NotOneObject] : Problems(draft));
        }
    }

    internal static string Transport(ErrorCode error) =>
        Compose([error == ErrorCode.ModelOutputTruncated ? TooLong
            : error == ErrorCode.ModelThinkingOnly ? "It contained only reasoning and no answer."
            : "It was empty or could not be read."]);

    private static string AlreadyFinished(IReadOnlyList<AgentRole> finished)
    {
        var open = TechnicalLeadCommunicationAgent.Reviewers.Except(finished).Select(r => $"\"ReviewRequested\" for \"{r}\", ");
        return "That review of this exact source is already finished, so it cannot be requested again. Decide from its findings: use " +
            string.Concat(open) + "\"BlockerRaised\", \"RepairRequested\" for \"SoftwareEngineer\", \"ClarificationRequested\", " +
            "\"Recommendation\" or \"CompletionRequested\".";
    }

    private static IEnumerable<string> Problems(CommunicationDraft draft)
    {
        if (draft.ToAgent != nameof(AgentRole.ProductOwner))
        {
            yield return "\"toAgent\" must be \"ProductOwner\".";
        }

        if (draft.Kind is not ("ClarificationRequested" or "ClarificationProvided" or "Recommendation" or "BlockerRaised" or
            "ReviewRequested" or "RepairRequested" or "CompletionRequested"))
        {
            yield return "\"kind\" must be one of the allowed kinds. To escalate, use \"BlockerRaised\".";
        }
        else if (draft.Kind == "ReviewRequested" && draft.RequestedRole is not ("LeadSoftwareEngineer" or "QaEngineer"))
        {
            yield return "\"ReviewRequested\" needs \"requestedRole\" set to \"LeadSoftwareEngineer\" or \"QaEngineer\".";
        }
        else if (draft.Kind == "RepairRequested" && draft.RequestedRole != nameof(AgentRole.SoftwareEngineer))
        {
            yield return "\"RepairRequested\" needs \"requestedRole\" set to \"SoftwareEngineer\".";
        }
        else if (draft.Kind is not ("ReviewRequested" or "RepairRequested") && draft.RequestedRole is not null)
        {
            yield return "Leave out \"requestedRole\" for this kind.";
        }

        if (string.IsNullOrWhiteSpace(draft.Summary) || draft.Summary.Length > AgentCommunication.MaxSummaryCharacters ||
            draft.Summary.Any(char.IsControl))
        {
            yield return "\"summary\" must be one line of 1 to 1200 characters.";
        }

        if (draft.ReplyTo is not null || draft.EvidenceSequence is not null || draft.IssueId is not null ||
            draft.ArchitectureChoiceSha256 is not null)
        {
            yield return "Use only the fields toAgent, kind, summary and, where needed, requestedRole.";
        }
    }

    private static IEnumerable<string> Problems(DelegatedTriageDraft draft)
    {
        if (!DelegatedTriageReply.Classifications.Contains(draft.Classification, StringComparer.Ordinal))
        {
            yield return "\"classification\" must be one of the allowed classifications.";
        }
        else if (draft.Classification == "ImplementationDefect")
        {
            yield return "\"ImplementationDefect\" is allowed only when the finding quotes text that is in the saved source.";
        }

        if (!ImplementationOutline.IsText(draft.Rationale, 12, 500) || !ImplementationOutline.IsText(draft.RootCauseHypothesis, 12, 500))
        {
            yield return "\"rationale\" and \"rootCauseHypothesis\" must each have 12 to 500 characters.";
        }
    }

    private static string Compose(IEnumerable<string> problems) =>
        "Your last reply was rejected. " + string.Join(' ', problems) + " Reply again with only the JSON object described in your instructions.";
}
