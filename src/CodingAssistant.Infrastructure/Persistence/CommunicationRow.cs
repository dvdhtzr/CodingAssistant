using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Product conversation data, not Observatory capture or activity payload. Raw provider replies are not stored.</summary>
internal sealed class CommunicationRow
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private CommunicationRow()
    {
        MessageId = SessionId = LeaseId = SourceSha256 = ProposalJson = ProposalSha256 = "";
    }

    public long Sequence { get; private set; }
    public ProjectId ProjectId { get; private set; }
    public string MessageId { get; private set; }
    public string SessionId { get; private set; }
    public int SessionRevision { get; private set; }
    /// <summary>The accepted inference lease, or the message's own ID when the host chose the step without a model.</summary>
    public string LeaseId { get; private set; }
    public long AssignmentSequence { get; private set; }
    public string SourceSha256 { get; private set; }
    public AgentRole From { get; private set; }
    public AgentRole To { get; private set; }
    public int Depth { get; private set; }
    public string ProposalJson { get; private set; }
    public string ProposalSha256 { get; private set; }
    public DateTimeOffset CreatedUtc { get; private set; }

    public static CommunicationRow Create(string sessionId, int sessionRevision, string? leaseId, CommunicationProposal proposal,
        int depth, DateTimeOffset now) => new()
        {
            ProjectId = proposal.Context.ProjectId,
            MessageId = proposal.Context.MessageId,
            SessionId = sessionId,
            SessionRevision = sessionRevision,
            LeaseId = leaseId ?? proposal.Context.MessageId,
            AssignmentSequence = proposal.Context.AssignmentSequence,
            SourceSha256 = proposal.Context.SourceSha256,
            From = proposal.Context.From,
            To = proposal.To,
            Depth = depth,
            ProposalJson = JsonSerializer.Serialize(proposal, Json),
            ProposalSha256 = CanonicalJson.Hash(proposal).Value,
            CreatedUtc = now,
        };

    public CommunicationReceipt Receipt()
    {
        CommunicationProposal proposal;
        try
        {
            proposal = JsonSerializer.Deserialize<CommunicationProposal>(ProposalJson, Json)
                ?? throw new DomainException(ErrorCode.SourceChanged);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (CanonicalJson.Hash(proposal).Value != ProposalSha256 || !proposal.IsValid() ||
            (proposal.HostReason is not null) != (LeaseId == MessageId) ||
            proposal.Context.ProjectId != ProjectId || proposal.Context.MessageId != MessageId ||
            proposal.Context.AssignmentSequence != AssignmentSequence || proposal.Context.SourceSha256 != SourceSha256 ||
            proposal.Context.From != From || proposal.To != To || Depth is < 0 or > AgentCommunication.MaxReplyDepth)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return new(Sequence, proposal, Depth, SessionId, SessionRevision,
            proposal.HostReason is null ? LeaseId : null, CreatedUtc);
    }
}
