using CodingAssistant.Agents.Atlas;
using CodingAssistant.Agents.Drafts;
using CodingAssistant.Agents.Engineering;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Agents.Planning;
using CodingAssistant.Agents.ProductOwner;
using CodingAssistant.Agents.Review;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Drafts;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.KnowledgeWorkflows;
using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Review;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodingAssistant.Agents;

public static class AgentServices
{
    /// <summary>Registers the separate qualified initial-engineering path. Does not enable a mode.</summary>
    public static IServiceCollection AddInitialEngineerProtocol(this IServiceCollection services)
    {
        services.TryAddSingleton<OllamaEngineerRoundTransport>();
        services.AddSingleton<NativeEngineerRoundInvoker>();
        services.AddSingleton<IQualifiedInitialEngineer, NativeEngineerLoop>();
        return services;
    }

    /// <summary>Registers the agent pipeline, the local Ollama transport and the agents.</summary>
    public static IServiceCollection AddAgents(this IServiceCollection services, OllamaTransportOptions? transport = null)
    {
        services.TryAddSingleton(transport ?? new OllamaTransportOptions());
        services.TryAddSingleton<IChatClientFactory, OllamaChatClientFactory>();
        services.TryAddSingleton<IKnowledgeEmbedding, OllamaKnowledgeEmbedding>();
        services.AddSingleton<IKnowledgeArchitect, KnowledgeArchitect>();
        services.AddSingleton<IRoleKnowledgePlanningAgent, RoleKnowledgePlanningAgent>();
        services.AddSingleton<AgentInvoker>();
        services.AddSingleton<IAgentInvoker>(provider => provider.GetRequiredService<AgentInvoker>());
        services.AddSingleton<IReceiptBoundAgentInvoker>(provider => provider.GetRequiredService<AgentInvoker>());
        services.AddSingleton<AgentPipeline>();
        services.AddSingleton<IProductOwner, ProductOwnerAgent>();
        services.AddSingleton<ISolutionArchitect, SolutionArchitectAgent>();
        services.AddSingleton<ITechnicalLead, TechnicalLeadAgent>();
        services.AddSingleton<ITechnicalLeadCommunication, TechnicalLeadCommunicationAgent>();
        services.AddSingleton<IDelegatedTriageAgent, DelegatedTriageAgent>();
        services.AddSingleton<ITechnicalLeadReorganizer, TechnicalLeadReorganizationAgent>();
        services.AddSingleton<ISoftwareEngineer, SoftwareEngineerAgent>();
        services.AddSingleton<ISoftwareRepairer, SoftwareRepairAgent>();
        services.AddSingleton<IRepairRechecker, RepairRecheckAgent>();
        services.AddSingleton<ILeadSourceReviewer, LeadSourceReviewer>();
        services.AddSingleton<IQaSourceReviewer, QaSourceReviewer>();
        services.AddSingleton<IProjectDrafter, ProjectDraftAgent>();
        services.AddSingleton<IProjectGuideWriter, ProjectGuideAgent>();
        services.AddSingleton<Application.Changes.IProjectChangeWriter, Changes.ProjectChangeAgent>();
        services.AddSingleton<Application.Reviews.IProjectReviewer, Review.ProjectReviewAgent>();
        services.AddSingleton<IWebTestListWriter, WebTestListAgent>();
        services.AddSingleton<IHtmlPreviewer, HtmlPreviewAgent>();
        return services;
    }
}
