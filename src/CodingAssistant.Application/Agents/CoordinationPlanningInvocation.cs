using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Agents;

/// <summary>Request-local, Host-created guard and mandatory validated candidate receipt.
/// Not an HTTP request member, capability grant, or optional Observatory observation.</summary>
public sealed class CoordinationPlanningInvocation(JobContext job, CoordinationPlanningInput input,
    Func<CancellationToken, Task> requireCurrent)
{
    private ObservedAcceptedTransport? _accepted;

    public JobContext Job { get; } = job;

    public CoordinationPlanningInput Input { get; } = input;

    public string ReferenceId => "coordination:" + Job.Id.Value;

    public Task RequireCurrentAsync(CancellationToken cancellation) => requireCurrent(cancellation);

    public AgentCall Bind(AgentCall call)
    {
        var purpose = Input.Operation switch
        {
            CoordinationOperation.DraftSpecification => AgentPurpose.Specification,
            CoordinationOperation.RecommendTechnologyStack or CoordinationOperation.RecommendArchitectureStyle => AgentPurpose.Architecture,
            CoordinationOperation.DraftPlan => AgentPurpose.TechnicalLead,
            _ => throw new DomainException(ErrorCode.DelegationNotAuthorized),
        };
        if (Job.Kind != CoordinationPlanningJob.JobKind || Job.Attempt != 1 ||
            Job.ProjectId != call.ProjectId || call.Role != CoordinationOperations.Role(Input.Operation) ||
            call.Purpose != purpose || call.Model != Input.Model || !Sha256Hex.IsValid(Input.ModelDigest) ||
            call.KnowledgeContextSha256 is not null || call.RequireCurrentAsync is not null ||
            call.ExpectedModelDigest is not null || call.Coordination is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return call with
        {
            ReferenceId = ReferenceId,
            SourceSha256 = Input.Digest(),
            ExpectedModelDigest = Input.ModelDigest,
            RequireCurrentAsync = RequireCurrentAsync,
            Coordination = this,
        };
    }

    public void Accept(AcceptedAgentReply receipt)
    {
        if (_accepted is not null || !HexId.IsValid(receipt.LeaseId) ||
            receipt.ModelDigest != Input.ModelDigest || !Sha256Hex.IsValid(receipt.ResponseSha256) ||
            Sha256Hex.Of(receipt.Text).Value != receipt.ResponseSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        _accepted = new(receipt.LeaseId, receipt.ModelDigest, receipt.ResponseSha256);
    }

    public ObservedAcceptedTransport RequireAccepted() =>
        _accepted ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
}
