using CodingAssistant.Agents.Ollama;
using CodingAssistant.Agents.ProductOwner;
using CodingAssistant.Application.Agents;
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
        return services;
    }
}
