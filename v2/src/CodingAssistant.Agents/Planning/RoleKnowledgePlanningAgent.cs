using CodingAssistant.Agents.ProductOwner;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Planning;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Agents.Planning;

/// <summary>Reuses the ordinary role prompts and parsers; explicit knowledge variant is one receipt-bound
/// attempt. A failed reply is not saved and never automatically retried under this confirmation.</summary>
internal sealed class RoleKnowledgePlanningAgent(IReceiptBoundAgentInvoker invoker) : IRoleKnowledgePlanningAgent
{
    public async Task<RoleKnowledgeAgentReply<string>> DraftAsync(ProductOwnerRequest request, RoleKnowledgeContext context,
        Func<CancellationToken, Task> requireCurrent, CancellationToken cancellation)
    {
        if (request.SkillInstructions is not null)
        {
            throw new DomainException(ErrorCode.SkillScopeDenied);
        }

        var original = ProductOwnerAgent.Call(request, AgentPurpose.Specification, ProductOwnerContracts.SpecificationPolicy,
            [new AgentMessage(AgentSpeaker.User, ProductOwnerContracts.DraftRequest)]) with
        {
            SourceSha256 = context.Scope.WorkSha256,
        };
        var reply = await invoker.InvokeBoundAsync(context.Compose(original), context.Scope.ModelDigest, cancellation, requireCurrent);
        return new(InterviewText.ValidSpecification(reply.Text), reply);
    }

    public async Task<RoleKnowledgeAgentReply<ImplementationOutline>> PlanAsync(TechnicalLeadRequest request,
        RoleKnowledgeContext context, Func<CancellationToken, Task> requireCurrent, CancellationToken cancellation)
    {
        var original = TechnicalLeadAgent.Call(request) with { SourceSha256 = context.Scope.WorkSha256 };
        var reply = await invoker.InvokeBoundAsync(context.Compose(original), context.Scope.ModelDigest, cancellation, requireCurrent);
        if (!TechnicalLeadContracts.TryParse(reply.Text, out var outline, out _))
        {
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        return new(outline!, reply);
    }
}
