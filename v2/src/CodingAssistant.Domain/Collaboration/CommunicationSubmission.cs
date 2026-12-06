using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Host-only submission from a dedicated local role invocation. The raw reply is hashed and parsed,
/// never persisted or logged. A session revision is part of the inference reference, so old replies cannot
/// publish after cancellation, interruption or resume.</summary>
public sealed record CommunicationSubmission(string SessionId, int SessionRevision, CommunicationContext Context,
    string LeaseId, string RawReply)
{
    public static string ReferenceFor(string sessionId, int revision, CommunicationContext context) =>
        "collaboration-message:" + CanonicalJson.Hash(new { sessionId, revision, context }).Value;

    public CommunicationProposal Parse()
    {
        _ = HexId.Require(SessionId);
        _ = HexId.Require(LeaseId);
        if (SessionRevision < 1 || string.IsNullOrWhiteSpace(RawReply) || RawReply.Length > 16384)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        try
        {
            using var document = JsonDocument.Parse(RawReply, new JsonDocumentOptions { MaxDepth = 8 });
            // Reject duplicate members before deserializing; require exact wire names and no extra fields.
            _ = CanonicalJson.Canonicalize(document.RootElement);
            var draft = document.RootElement.Deserialize<CommunicationDraft>(new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            }) ?? throw new DomainException(ErrorCode.ModelOutputRejected);
            return AgentCommunication.Validate(Context, draft);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }
    }
}
