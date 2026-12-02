using CodingAssistant.Agents.Engineering;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Agents.Planning;
using CodingAssistant.Agents.ProductOwner;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Planning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CodingAssistant.Agents;

public static class AgentServices
{
    /// <summary>Registers the agent pipeline, the local Ollama transport and the agents.</summary>
    public static IServiceCollection AddAgents(this IServiceCollection services)
    {
        services.TryAddSingleton<IChatClientFactory, OllamaChatClientFactory>();
        services.AddSingleton<IAgentInvoker, AgentInvoker>();
        services.AddSingleton<AgentPipeline>();
        services.AddSingleton<IProductOwner, ProductOwnerAgent>();
        services.AddSingleton<ISolutionArchitect, SolutionArchitectAgent>();
        services.AddSingleton<ITechnicalLead, TechnicalLeadAgent>();
        services.AddSingleton<ISoftwareEngineer, SoftwareEngineerAgent>();
        return services;
    }
}
