using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Host-only submission from a dedicated local role invocation. The raw reply is hashed and parsed,
/// never persisted or logged. A session revision is part of the inference reference, so old replies cannot
/// publish after cancellation, interruption or resume.</summary>
public sealed record CommunicationSubmission(string SessionId, int SessionRevision, CommunicationContext Context,
    string LeaseId, string RawReply)
{
    public const int MaxReplyCharacters = 16384;

    public static string ReferenceFor(string sessionId, int revision, CommunicationContext context) =>
        "collaboration-message:" + CanonicalJson.Hash(new { sessionId, revision, context }).Value;

    public CommunicationProposal Parse()
    {
        _ = HexId.Require(SessionId);
        _ = HexId.Require(LeaseId);
        if (SessionRevision < 1 || string.IsNullOrWhiteSpace(RawReply) || RawReply.Length > MaxReplyCharacters)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return AgentCommunication.Validate(Context, ReadDraft(RawReply));
    }

    /// <summary>The model's fields with harmless formatting differences removed. Not yet validated.</summary>
    public static CommunicationDraft ReadDraft(string rawReply)
    {
        var draft = StructuredReply.Read<CommunicationDraft>(rawReply, maxDepth: 8);
        return draft with
        {
            ToAgent = StructuredReply.Name(draft.ToAgent, Enum.GetNames<AgentRole>())!,
            Kind = StructuredReply.Name(draft.Kind, AgentCommunication.Kinds)!,
            RequestedRole = StructuredReply.Name(draft.RequestedRole, Enum.GetNames<AgentRole>()),
        };
    }
}
