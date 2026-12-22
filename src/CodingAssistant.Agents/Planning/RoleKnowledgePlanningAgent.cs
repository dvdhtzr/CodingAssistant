using CodingAssistant.Agents.ProductOwner;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.KnowledgeWorkflows;
using CodingAssistant.Application.Planning;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Agents.Planning;

/// <summary>Reuses the ordinary role prompts and parsers; explicit knowledge variant is one receipt-bound
/// attempt. A failed reply is not saved and never automatically retried under this confirmation.</summary>
internal sealed partial class RoleKnowledgePlanningAgent(IReceiptBoundAgentInvoker invoker,
    ILogger<RoleKnowledgePlanningAgent> logger) : IRoleKnowledgePlanningAgent
{
    private const string PlanPolicy = """
        The knowledge question and excerpts provide context for the implementation plan only.
        Do not answer the question separately or change the response schema. Cite relevant K IDs
        within existing text fields, never as extra JSON fields. For a tiny static page, prefer a
        minimal source-only plan with concrete file authoring tasks and no execution tasks.
        Use exactly summary, tasks, testStrategy and risks. Summary: 20-1800 characters.
        Task IDs: 2-48 lowercase kebab-case characters; titles: 5-120; descriptions: 12-600.
        Each dependsOn is an array of unique earlier IDs, empty for the first task.
        Use 1-5 acceptance criteria per task, each 8-260 characters. Use 1-8 testStrategy
        items and 0-8 risks, each 8-300 characters. Supply all arrays even when empty.
        Use plain-text future independent checks in testStrategy, not invented structured
        Task source contract declarations, extra JSON objects, or verification claims.
        Return the complete plan JSON, not a knowledge summary or markdown.
        """;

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
            ObservationOperation = AgentObservationOperation.ProductOwnerKnowledgeSpecification,
        };
        var reply = await invoker.InvokeBoundAsync(context.Compose(original), context.Scope.ModelDigest, cancellation, requireCurrent);
        return new(InterviewText.ValidSpecification(reply.Text), reply);
    }

    public async Task<RoleKnowledgeAgentReply<ImplementationOutline>> PlanAsync(TechnicalLeadRequest request,
        RoleKnowledgeContext context, Func<CancellationToken, Task> requireCurrent, CancellationToken cancellation)
    {
        var call = TechnicalLeadAgent.Call(request);
        var original = call with
        {
            SourceSha256 = context.Scope.WorkSha256,
            ObservationOperation = AgentObservationOperation.TechnicalLeadKnowledgePlan,
            Policy = call.Policy + "\n" + PlanPolicy,
        };
        AcceptedAgentReply reply;
        try
        {
            reply = await invoker.InvokeBoundAsync(context.Compose(original), context.Scope.ModelDigest, cancellation, requireCurrent);
        }
        catch (DomainException error) when (error.Error == ErrorCode.ModelOutputRejected)
        {
            LogPlanRejected("INVOCATION_REJECTED: No usable response returned by the agent invoker.");
            throw;
        }

        if (!TechnicalLeadContracts.TryParse(reply.Text, out var outline, out var reason))
        {
            // The validator returns only fixed diagnostic strings, never model text or parser messages.
            LogPlanRejected(reason);
            throw new DomainException(ErrorCode.ModelOutputRejected);
        }

        return new(outline!, reply);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Knowledge TechnicalLead plan rejected: {Reason}")]
    private partial void LogPlanRejected(string reason);
}
