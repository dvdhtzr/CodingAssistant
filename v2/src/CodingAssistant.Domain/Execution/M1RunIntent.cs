using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

public enum M1RunState
{
    AwaitingExecutionAuthorization,
    Previewed,
    Authorized,
    Starting,
    Running,
    Cancelling,
    Succeeded,
    Failed,
    Cancelled,
    RecoveryBlocked,
    Interrupted,
}

/// <summary>Pure M1 admission state. This slice exposes no execution dispatch, even with exact approval.
/// Persistence, host-owned preview acquisition and actual lifecycle recovery follow separately.</summary>
public sealed class M1RunIntent
{
    public static readonly StateMachine<M1RunState> Transitions = new([
        (M1RunState.AwaitingExecutionAuthorization, M1RunState.Previewed),
        (M1RunState.AwaitingExecutionAuthorization, M1RunState.Cancelled),
        (M1RunState.Previewed, M1RunState.Authorized),
        (M1RunState.Previewed, M1RunState.Cancelled),
        (M1RunState.Authorized, M1RunState.Cancelled),
        // Future lifecycle transitions are explicit, but no dispatch method invokes them in this slice.
        (M1RunState.Authorized, M1RunState.Starting),
        (M1RunState.Starting, M1RunState.Running),
        (M1RunState.Starting, M1RunState.Cancelling),
        (M1RunState.Starting, M1RunState.RecoveryBlocked),
        (M1RunState.Running, M1RunState.Succeeded),
        (M1RunState.Running, M1RunState.Failed),
        (M1RunState.Running, M1RunState.Cancelling),
        (M1RunState.Running, M1RunState.RecoveryBlocked),
        (M1RunState.Cancelling, M1RunState.Cancelled),
        (M1RunState.Cancelling, M1RunState.RecoveryBlocked),
        (M1RunState.RecoveryBlocked, M1RunState.Interrupted),
    ]);

    private M1RunIntent()
    {
        Id = RequestId = PlanHash = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public int PlanVersion { get; private set; }

    public string PlanHash { get; private set; }

    public string RequestId { get; private set; }

    public M1RunState State { get; private set; }

    public string? ExecutionHash { get; private set; }

    public string? ExecutionJson { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public bool ExecutionEnabled => false;

    public static M1RunIntent Create(ProjectId projectId, int version, string? hash, string? requestId,
        M1ControlPlan? latest, DateTimeOffset now)
    {
        _ = ProjectId.Parse(projectId.Value);
        if (!HexId.IsValid(requestId))
        {
            throw new DomainException(ErrorCode.InvalidRequestId);
        }

        if (!Sha256Hex.IsValid(hash))
        {
            throw new DomainException(ErrorCode.InvalidPlanHash);
        }

        if (version < 1)
        {
            throw new DomainException(ErrorCode.InvalidVersion);
        }

        if (latest is not null && latest.ProjectId == projectId && latest.Version != version)
        {
            throw new DomainException(ErrorCode.StaleVersion);
        }

        if (latest is null || latest.ProjectId != projectId || latest.Status != M1ControlPlanStatus.Approved ||
            latest.PlanHash != hash)
        {
            throw new DomainException(ErrorCode.PlanNotApproved);
        }

        return new M1RunIntent
        {
            Id = HexId.New(),
            ProjectId = projectId,
            PlanVersion = version,
            PlanHash = hash!,
            RequestId = requestId!,
            State = M1RunState.AwaitingExecutionAuthorization,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
    }

    public bool Matches(ProjectId projectId, int version, string? hash, string? requestId) =>
        ProjectId == projectId && PlanVersion == version && PlanHash == hash && RequestId == requestId;

    /// <summary>Accepts only a verified shape of a host-supplied preview, with exact plan/run bindings.</summary>
    public bool Prepare(M1ControlPlan? latest, JsonElement plan, string? hash, DateTimeOffset now)
    {
        RequireCurrent(latest);
        if (State is not (M1RunState.AwaitingExecutionAuthorization or M1RunState.Previewed or M1RunState.Authorized))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        M1ExecutablePlan.Validate(this, plan, hash);
        if (ExecutionHash is not null)
        {
            RequireExactPreview(plan, hash);
            return false;
        }

        State = Transitions.Move(State, M1RunState.Previewed);
        ExecutionHash = hash;
        ExecutionJson = plan.GetRawText();
        UpdatedUtc = now;
        return true;
    }

    public bool Authorize(M1ControlPlan? latest, string? approval, DateTimeOffset now)
    {
        RequireCurrent(latest);
        if (ExecutionHash is null)
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        if (approval != "APPROVE " + ExecutionHash)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (State == M1RunState.Authorized)
        {
            return false;
        }

        State = Transitions.Move(State, M1RunState.Authorized);
        UpdatedUtc = now;
        return true;
    }

    /// <summary>Checks the current approved intent and fresh host fingerprint; always refuses actual start.
    /// This method must not be wired to an execution adapter until the separate qualification gates pass.</summary>
    public void Start(M1ControlPlan? latest, JsonElement? freshPlan, string? freshHash)
    {
        RequireCurrent(latest);
        if (State == M1RunState.Cancelled)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (ExecutionHash is null)
        {
            throw new DomainException(ErrorCode.NotFound);
        }

        if (State != M1RunState.Authorized)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (freshPlan is not { } plan)
        {
            throw new DomainException(ErrorCode.ExecutionUnavailable);
        }

        M1ExecutablePlan.Validate(this, plan, freshHash);
        RequireExactPreview(plan, freshHash);
        throw new DomainException(ErrorCode.ExecutionUnavailable);
    }

    public bool Cancel(DateTimeOffset now)
    {
        if (State == M1RunState.Cancelled)
        {
            return false;
        }

        // Only a pre-start intent may cancel here. A dispatched run needs independent cleanup evidence.
        if (State is not (M1RunState.AwaitingExecutionAuthorization or M1RunState.Previewed or M1RunState.Authorized))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        State = Transitions.Move(State, M1RunState.Cancelled);
        UpdatedUtc = now;
        return true;
    }

    /// <summary>Startup reconciliation never resumes execution or certifies cleanup.</summary>
    public bool MarkRecoveryBlocked(DateTimeOffset now)
    {
        if (State is not (M1RunState.Starting or M1RunState.Running or M1RunState.Cancelling))
        {
            return false;
        }

        State = Transitions.Move(State, M1RunState.RecoveryBlocked);
        UpdatedUtc = now;
        return true;
    }

    private void RequireCurrent(M1ControlPlan? latest)
    {
        if (latest is null || latest.ProjectId != ProjectId || latest.Version != PlanVersion ||
            latest.PlanHash != PlanHash || latest.Status != M1ControlPlanStatus.Approved)
        {
            throw new DomainException(ErrorCode.PlanNotApproved);
        }
    }

    private void RequireExactPreview(JsonElement plan, string? hash)
    {
        if (ExecutionHash != hash || ExecutionJson != plan.GetRawText())
        {
            throw new DomainException(ErrorCode.ExecutionPlanConflict);
        }
    }
}
