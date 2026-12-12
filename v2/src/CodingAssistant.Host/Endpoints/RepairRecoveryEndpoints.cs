using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

public static class RepairRecoveryEndpoints
{
    public sealed record RecoveryStopView(string Reason, string? JobState);

    public sealed record RecoveryDecisionView(string Action, string Reason);

    public sealed record RecoveryView(IReadOnlyList<string> Outcomes, bool AlternateStrategyUsed,
        IReadOnlyList<string> GroundedFindingPaths, bool CycleInFlight, RecoveryStopView? Stopped, RecoveryDecisionView Decision,
        string? LatestRunId, string? LatestSourceSha256);

    public static RouteGroupBuilder MapRepairRecoveryEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/repair-proposals/{proposalId}/recovery", async (string projectId, string proposalId,
            RepairRecoveryReadService service, CancellationToken cancellation) =>
        {
            var readback = await service.ReadAsync(ProjectId.Parse(projectId), proposalId, cancellation);
            return Results.Ok(new RecoveryView([.. readback.Outcomes.Select(o => o.ToString())],
                readback.AlternateStrategyUsed, readback.GroundedFindingPaths, readback.CycleInFlight,
                readback.Stopped is { } stop ? new RecoveryStopView(stop.Reason.ToString(), stop.JobState) : null,
                new RecoveryDecisionView(readback.Decision.Action.ToString(), readback.Decision.Reason.ToString()),
                readback.LatestRunId, readback.LatestSourceSha256));
        }).WithName("V9RepairRecovery").Produces<RecoveryView>();

        return api;
    }
}
