using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Inference;

public enum InferenceLeaseState
{
    Active,

    /// <summary>The transport returned a response the caller accepted. Not proof the response was correct.</summary>
    ResponseAccepted,

    /// <summary>The request failed or its response was rejected.</summary>
    Stopped,
    Cancelled,

    /// <summary>The process stopped during the request. No response is assumed and nothing is replayed.</summary>
    Interrupted,
}

/// <summary>
/// Durable receipt of one local model request (v1 <c>engineering_inference_leases</c>). A lease
/// records who asked, for what work, with which model, and how it ended. It is never a
/// permission to write source or run anything.
/// </summary>
public sealed class InferenceLease
{
    public static readonly StateMachine<InferenceLeaseState> Transitions = new([
        (InferenceLeaseState.Active, InferenceLeaseState.ResponseAccepted),
        (InferenceLeaseState.Active, InferenceLeaseState.Stopped),
        (InferenceLeaseState.Active, InferenceLeaseState.Cancelled),
        (InferenceLeaseState.Active, InferenceLeaseState.Interrupted),
    ]);

    // For EF Core materialization only.
    private InferenceLease()
    {
        Id = "";
        ReferenceId = "";
        Model = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public AgentRole Role { get; private set; }

    /// <summary>The work this request served, for example a job or run ID.</summary>
    public string ReferenceId { get; private set; }

    public string? SourceSha256 { get; private set; }

    public string Model { get; private set; }

    public InferenceLeaseState State { get; private set; }

    public DateTimeOffset StartedUtc { get; private set; }

    public DateTimeOffset? FinishedUtc { get; private set; }

    /// <summary>
    /// The exact local model digest, observed identically before and after an accepted Software Engineer response
    /// (v1 digest observations). An inventory observation, never proof of execution or an authorization.
    /// </summary>
    public string? ModelDigest { get; private set; }

    /// <summary>SHA-256 of the accepted response text (set with <see cref="ModelDigest"/>).</summary>
    public string? ResponseSha256 { get; private set; }

    /// <summary>Records the observation only when both digests are valid and equal and the hash is valid.</summary>
    public void Observe(ResponseObservation observation)
    {
        if (Sha256Hex.IsValid(observation.DigestBefore) && observation.DigestBefore == observation.DigestAfter &&
            Sha256Hex.IsValid(observation.ResponseSha256))
        {
            ModelDigest = observation.DigestBefore;
            ResponseSha256 = observation.ResponseSha256;
        }
    }

    /// <summary>Observe a tool-only response without a source response hash; it cannot prove a source write.</summary>
    public void ObserveNativeTool(string digestBefore, string digestAfter) =>
        ObserveNonCandidate(digestBefore, digestAfter);

    /// <summary>Observed identity for a tool-only or otherwise non-source-producing qualified round.</summary>
    public void ObserveNonCandidate(string digestBefore, string digestAfter)
    {
        if (Role != AgentRole.SoftwareEngineer || State != InferenceLeaseState.Active ||
            ModelDigest is not null || ResponseSha256 is not null || !Sha256Hex.IsValid(digestBefore) ||
            digestBefore != digestAfter)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        ModelDigest = digestBefore;
    }

    public static InferenceLease Start(ProjectId projectId, AgentRole role, string referenceId, string? sourceSha256,
        string model, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(referenceId) || referenceId.Length > 200 ||
            (sourceSha256 is not null && !Sha256Hex.IsValid(sourceSha256)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return new InferenceLease
        {
            Id = HexId.New(),
            ProjectId = projectId,
            Role = role,
            ReferenceId = referenceId,
            SourceSha256 = sourceSha256,
            Model = ModelName.Require(model),
            State = InferenceLeaseState.Active,
            StartedUtc = now,
        };
    }

    public void Finish(InferenceLeaseState state, DateTimeOffset now)
    {
        State = Transitions.Move(State, state);
        FinishedUtc = now;
    }
}

/// <summary>The model digest observed before and after a response, and the response hash.</summary>
public sealed record ResponseObservation(string? DigestBefore, string? DigestAfter, string ResponseSha256);
