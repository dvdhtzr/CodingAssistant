using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

internal static class ObservatorySourceWriteEndpoints
{
    public static void MapObservatorySourceWrites(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/observatory/source-writes/{leaseId}", async (string projectId, string leaseId,
            IObservatorySourceWriteReader reader, CancellationToken cancellation) =>
        {
            var receipt = await reader.ReadAsync(ProjectId.Parse(projectId), leaseId, cancellation);
            return receipt is null ? Results.NotFound() : Results.Ok(receipt);
        })
            .WithName("V9ObservationSourceWrite").Produces<ObservatorySourceWrite>();
    }
}
