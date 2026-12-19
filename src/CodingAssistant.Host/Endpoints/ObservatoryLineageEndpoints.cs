using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatoryLineageEndpoints
{
    public static void MapObservatoryLineage(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/observatory/ordinary-rechecks/{jobId}/{leaseId}",
            async (string projectId, string jobId, string leaseId, IObservatoryLineageReader reader, CancellationToken cancellation) =>
            {
                var receipt = await reader.ReadOrdinaryAsync(ProjectId.Parse(projectId), JobId.Parse(jobId), leaseId, cancellation);
                return receipt is null ? Results.NotFound() : Results.Ok(receipt);
            })
            .WithName("V9ObservationOrdinaryRecheck").Produces<ObservatoryOrdinaryRecheckReceipt>();
        api.MapGet("/projects/{projectId}/observatory/lineage-rechecks/{jobId}/{leaseId}",
            async (string projectId, string jobId, string leaseId, IObservatoryLineageReader reader, CancellationToken cancellation) =>
            {
                var receipt = await reader.ReadAsync(ProjectId.Parse(projectId), JobId.Parse(jobId), leaseId, cancellation);
                return receipt is null ? Results.NotFound() : Results.Ok(receipt);
            })
            .WithName("V9ObservationLineageRecheck").Produces<ObservatoryLineageReceipt>();
    }
}
