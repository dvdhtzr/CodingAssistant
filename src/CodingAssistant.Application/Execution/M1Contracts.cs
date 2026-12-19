using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Execution;

public sealed record M1DraftPlanRequest(string? Summary, int ExpectedVersion);

public sealed record M1ApprovePlanRequest(int Version, string? Approval);

public sealed record M1CreateIntentRequest(int PlanVersion, string? PlanHash, string? RequestId);

public sealed record M1AuthorizeRequest(string? Approval);

public sealed record M1ControlPlanView(string TaskId, int Version, string Summary, string Model, string Scope, string PlanHash,
    string Status, DateTimeOffset? ApprovedUtc, bool ExecutionEnabled)
{
    public static M1ControlPlanView From(M1ControlPlan plan) => new(plan.ProjectId.Value, plan.Version, plan.Summary,
        plan.Model, M1ControlPlan.Scope, plan.PlanHash, plan.Status.ToString(), plan.ApprovedUtc, false);
}

public sealed record M1RunView(string Id, string TaskId, int PlanVersion, string PlanHash, string State, bool PlanCurrent,
    bool ExecutionEnabled, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, long LastSequence);

public sealed record M1ExecutionView(string RunId, string PlanHash, JsonElement Plan, string State,
    DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc)
{
    public static M1ExecutionView From(M1RunIntent run, DateTimeOffset createdUtc)
    {
        if (run.ExecutionHash is null || run.ExecutionJson is null)
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        using var doc = JsonDocument.Parse(run.ExecutionJson);
        M1ExecutablePlan.Validate(run, doc.RootElement, run.ExecutionHash);
        return new(run.Id, run.ExecutionHash, doc.RootElement.Clone(), run.State.ToString(), createdUtc, run.UpdatedUtc);
    }
}

public sealed record M1RunReceipt(string RunId, long Sequence, string Kind, string State, DateTimeOffset CreatedUtc)
{
    public static M1RunReceipt From(M1RunEvent e) => new(e.RunId, e.Sequence, e.Kind, e.State.ToString(), e.CreatedUtc);
}

public sealed record M1RunEventPage(IReadOnlyList<M1RunReceipt> Events, long NextCursor);

public sealed record M1ResultView(string RunId, string PlanHash, string State, bool Available, JsonElement? Result,
    bool ExecutionEnabled, bool RecoveryRequired);

public sealed record M1HostPreview(JsonElement Plan, string Hash);

/// <summary>Host-owned, model-free preview acquisition. No HTTP body can supply this value.</summary>
public interface IM1PreviewSource
{
    Task<M1HostPreview> ReadAsync(M1RunView run, CancellationToken cancellation);
}

/// <summary>Control-plane persistence only. All mutations recheck bindings in their own transaction.</summary>
public interface IM1IntentStore
{
    Task<M1ControlPlanView> DraftAsync(ProjectId projectId, M1DraftPlanRequest request, DateTimeOffset now, CancellationToken cancellation);

    Task<M1ControlPlanView> ApproveAsync(ProjectId projectId, M1ApprovePlanRequest request, DateTimeOffset now, CancellationToken cancellation);

    Task<M1RunView> CreateAsync(ProjectId projectId, M1CreateIntentRequest request, DateTimeOffset now, CancellationToken cancellation);

    Task<IReadOnlyList<M1RunView>> ListAsync(ProjectId projectId, int limit, CancellationToken cancellation);

    Task<M1RunView> GetAsync(string id, CancellationToken cancellation);

    Task<M1ExecutionView> GetExecutionAsync(string id, CancellationToken cancellation);

    Task<M1ExecutionView> PrepareAsync(string id, M1HostPreview preview, DateTimeOffset now, CancellationToken cancellation);

    Task<M1ExecutionView> AuthorizeAsync(string id, string? approval, DateTimeOffset now, CancellationToken cancellation);

    Task<M1RunView> CancelAsync(string id, bool executionOnly, DateTimeOffset now, CancellationToken cancellation);

    Task<M1RunEventPage> ReadEventsAsync(string id, long after, int limit, CancellationToken cancellation);

    Task StartClosedAsync(string id, CancellationToken cancellation);

    Task<M1ResultView> GetResultAsync(string id, CancellationToken cancellation);

    Task RecoverClosedAsync(string id, CancellationToken cancellation);

    Task RecoverInterruptedAsync(DateTimeOffset now, CancellationToken cancellation);
}
