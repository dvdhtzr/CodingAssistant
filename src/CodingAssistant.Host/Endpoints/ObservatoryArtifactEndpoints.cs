using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryArtifactEndpoints
{
    public static void MapObservatoryArtifacts(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/observatory/artifacts/{invocationId}/{leaseId}",
            async (string projectId, string invocationId, string leaseId, IObservatoryArtifactReader reader,
                CancellationToken cancellation) =>
            {
                var receipt = await reader.ReadAsync(ProjectId.Parse(projectId), invocationId, leaseId, cancellation);
                return receipt is null ? Results.NotFound() : Results.Ok(receipt);
            })
            .WithName("V9ObservationArtifact").Produces<ObservatoryArtifactReceipt>();
    }
}
