using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Coordination;

/// <summary>Request-local authority and mandatory accepted-candidate receipt for one
/// source task. Never part of an HTTP request or the model prompt.</summary>
public sealed class CoordinationSourceInvocation(CoordinationSourceRound round, CoordinationSourceAuthorityService authority)
{
    private ObservedAcceptedTransport? _accepted;

    public CoordinationSourceRound Round { get; } = round;

    public Task RequireCurrentAsync(CancellationToken cancellation) =>
        authority.RequireRoundAsync(Round, cancellation);

    public Task<CoordinationModel[]> ResolvePinsAsync(CancellationToken cancellation) =>
        authority.ResolvePinsAsync(Round.Job.ProjectId ?? throw new DomainException(ErrorCode.DelegationNotAuthorized),
            cancellation);

    public void RequireNativeScope(NativeEngineerScope scope)
    {
        scope.Validate();
        if (Round.Job.Attempt != 1 || Round.Job.ProjectId != scope.ProjectId || Round.Job.Id != scope.JobId ||
            Round.Authority.JobId != scope.JobId.Value || Round.Authority.RunId != scope.RunId ||
            Round.WorkItemId != scope.WorkItemId || Round.SourceSha256 != scope.SourceSha256 ||
            Round.Authority.Model != scope.Model || Round.Authority.ModelDigest != scope.ModelDigest)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    public AgentCall Bind(AgentCall call)
    {
        if (call.Coordination is not null || call.SourceCoordination is not null ||
            call.KnowledgeContextSha256 is not null || call.RequireCurrentAsync is not null ||
            call.ExpectedModelDigest is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var bound = call with
        {
            SourceCoordination = this,
            ExpectedModelDigest = Round.Authority.ModelDigest,
            RequireCurrentAsync = RequireCurrentAsync,
        };
        RequireCall(bound);
        return bound;
    }

    public void RequireCall(AgentCall call)
    {
        if (Round.Job.Attempt != 1 || Round.Job.Id.Value != Round.Authority.JobId ||
            call.ProjectId != Round.Job.ProjectId || call.Role != AgentRole.SoftwareEngineer ||
            call.Purpose != AgentPurpose.SoftwareEngineer || call.Model != Round.Authority.Model ||
            call.ReferenceId != Round.ReferenceId || call.SourceSha256 != Round.SourceSha256 ||
            call.SourceCoordination != this || call.Coordination is not null ||
            call.KnowledgeContextSha256 is not null ||
            call.ExpectedModelDigest != Round.Authority.ModelDigest || !Sha256Hex.IsValid(Round.Authority.ModelDigest))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    public void Accept(AcceptedAgentReply receipt)
    {
        if (_accepted is not null || !HexId.IsValid(receipt.LeaseId) ||
            receipt.ModelDigest != Round.Authority.ModelDigest || !Sha256Hex.IsValid(receipt.ResponseSha256) ||
            Sha256Hex.Of(receipt.Text).Value != receipt.ResponseSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        _accepted = new(receipt.LeaseId, receipt.ModelDigest, receipt.ResponseSha256);
    }

    public ObservedAcceptedTransport RequireAccepted() =>
        _accepted ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
}
