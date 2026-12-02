using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Engineering;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.CodeAtlas;

/// <summary>The v1 <c>AgentAtlasInspectionGateway</c> behind the Application contract.</summary>
public sealed class AtlasInspector : IAtlasInspector
{
    public int MaximumPerTask => AgentAtlasInspectionGateway.MaximumRequestsPerTask;

    public bool IsRequest(string text)
    {
        try
        {
            return AgentAtlasInspectionGateway.TryParseRequest(text, out _);
        }
        catch (Domain.DomainException)
        {
            return true; // A malformed request is still a request; TryInspect reports it.
        }
    }

    public AtlasInspectionReply? TryInspect(string text, string planSha256, IReadOnlyList<EngineeringSourceFile> files)
    {
        if (!AgentAtlasInspectionGateway.TryParseRequest(text, out var request))
        {
            return null;
        }

        var result = AgentAtlasInspectionGateway.Execute(planSha256, files, request!);
        return new AtlasInspectionReply(new AtlasInspection(result.Name, result.SourceRevision, result.ResultCount),
            JsonSerializer.Serialize(result));
    }
}

public static class AtlasServices
{
    /// <summary>Registers the atlas ledger and the read-only inspector.</summary>
    public static IServiceCollection AddCodeAtlas(this IServiceCollection services)
    {
        services.AddSingleton<IAtlasLedger, AtlasLedger>();
        services.AddSingleton<IAtlasInspector, AtlasInspector>();
        return services;
    }
}
