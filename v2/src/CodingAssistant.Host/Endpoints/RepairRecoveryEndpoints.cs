using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class RepairRecoveryEndpoints
{
    public static RouteGroupBuilder MapRepairRecoveryEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/repair-proposals/{proposalId}/recovery", async (string projectId, string proposalId,
            RepairRecoveryReadService service, CancellationToken cancellation) =>
        {
            var readback = await service.ReadAsync(ProjectId.Parse(projectId), proposalId, cancellation);
            return Results.Ok(new
            {
                outcomes = readback.Outcomes.Select(o => o.ToString()),
                alternateStrategyUsed = readback.AlternateStrategyUsed,
                groundedFindingPaths = readback.GroundedFindingPaths,
                cycleInFlight = readback.CycleInFlight,
                stopped = readback.Stopped is { } stop ? new { reason = stop.Reason.ToString(), jobState = stop.JobState } : null,
                decision = new { action = readback.Decision.Action.ToString(), reason = readback.Decision.Reason.ToString() },
            });
        });

        return api;
    }
}
