using CodingAssistant.Application.Agents;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Knowledge;

/// <summary>One host-owned invocation, with a current-work guard and the exact validated final-round receipt.
/// Never serialized to the job, model, ordinary activity or source result.</summary>
public sealed class RoleKnowledgeInvocation(RoleKnowledgeContext context, Func<CancellationToken, Task> requireCurrent)
{
    private AcceptedAgentReply? _accepted;

    public RoleKnowledgeContext Context { get; } = context;

    public async Task RequireCurrentAsync(CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(requireCurrent);
        await requireCurrent(cancellation);
        cancellation.ThrowIfCancellationRequested();
    }

    public AgentCall Compose(AgentCall call)
    {
        if (call.ExpectedModelDigest is { } pin && pin != Context.Scope.ModelDigest)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return Context.Compose(call) with
        {
            RequireCurrentAsync = async cancellation =>
            {
                if (call.RequireCurrentAsync is { } existing)
                {
                    await existing(cancellation);
                }

                await RequireCurrentAsync(cancellation);
            },
        };
    }

    public void Accept(AcceptedAgentReply receipt)
    {
        if (receipt.ModelDigest != Context.Scope.ModelDigest || !HexId.IsValid(receipt.LeaseId) ||
            receipt.ResponseSha256 != Sha256Hex.Of(receipt.Text).Value ||
            Interlocked.CompareExchange(ref _accepted, receipt, null) is not null)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    public RoleKnowledgeEvidence RequireEvidence(string responseSha256)
    {
        var receipt = Volatile.Read(ref _accepted);
        if (receipt is null || receipt.ResponseSha256 != responseSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return new(Context, receipt.LeaseId, receipt.ResponseSha256);
    }
}
