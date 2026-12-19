using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Collaboration;

public enum CollaborationSessionState
{
    AwaitingDecision,
    Interrupted,
    Cancelled,
    Continued,
}

/// <summary>Immutable, exact-source coordination scope. This is not repair or runtime authority.</summary>
public sealed record CollaborationBinding(ProjectId ProjectId, string RunId, string PlanSha256, string SourceSha256,
    string LineageSha256, int PolicyRevision, string PolicySha256)
{
    public string Digest() => CanonicalJson.Hash(this).Value;

    public static CollaborationBinding Capture(EngineeringRunState source, string? lineage, bool latest,
        DelegationState delegation)
    {
        source.RequireBinding();
        if (!latest || source.Run.Status != EngineeringRunStatus.Generated || !source.HasReviewableSource ||
            !Sha256Hex.IsValid(lineage))
        {
            throw new DomainException(ErrorCode.BuildNotComplete);
        }

        if (delegation.ProjectId != source.Run.ProjectId || delegation.CurrentPlan?.PlanSha256 != source.Run.PlanSha256 ||
            delegation.Latest is not { } policy || !policy.HasValidBinding())
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.ScheduleWork, policy.Revision, policy.PolicySha256);
        delegation.Authorize(AgentRole.TechnicalLead, DelegatedOperation.SendMessage, policy.Revision, policy.PolicySha256);
        delegation.Authorize(AgentRole.LeadSoftwareEngineer, DelegatedOperation.ReviewCode, policy.Revision, policy.PolicySha256);
        delegation.Authorize(AgentRole.QaEngineer, DelegatedOperation.ReviewAcceptance, policy.Revision, policy.PolicySha256);
        return new(source.Run.ProjectId, source.Run.Id, source.Run.PlanSha256, source.SourceFingerprint(), lineage!,
            policy.Revision, policy.PolicySha256);
    }
}

/// <summary>Durable coordination checkpoint. No dispatch is implied by AwaitingDecision.
/// Explicit stop or restart invalidates the session epoch before any later publication.</summary>
public sealed class CollaborationSession
{
    private CollaborationSession()
    {
        Id = RunId = PlanSha256 = SourceSha256 = LineageSha256 = PolicySha256 = BindingSha256 = "";
    }

    public string Id { get; private set; }
    public ProjectId ProjectId { get; private set; }
    public string RunId { get; private set; }
    public string PlanSha256 { get; private set; }
    public string SourceSha256 { get; private set; }
    public string LineageSha256 { get; private set; }
    public int PolicyRevision { get; private set; }
    public string PolicySha256 { get; private set; }
    public string BindingSha256 { get; private set; }
    public int Revision { get; private set; }
    public CollaborationSessionState State { get; private set; }
    public DateTimeOffset CreatedUtc { get; private set; }
    public DateTimeOffset UpdatedUtc { get; private set; }

    public CollaborationBinding Binding() =>
        new(ProjectId, RunId, PlanSha256, SourceSha256, LineageSha256, PolicyRevision, PolicySha256);

    public static CollaborationSession Admit(string requestId, CollaborationBinding binding, string? hash,
        string? confirmation, DateTimeOffset now)
    {
        _ = HexId.Require(requestId);
        if (hash != binding.Digest() || confirmation != "START " + hash)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        return Create(requestId, binding, now);
    }

    /// <summary>Retire the exact epoch and create its child only from store-reconstructed lineage evidence.</summary>
    public CollaborationSession Continue(LineageCoordinationHandoff handoff, DateTimeOffset now)
    {
        RequireAwaitingDecision(handoff.PreviousSessionRevision);
        RequireCurrent(handoff.Parent);
        if (Id != handoff.PreviousSessionId || !HexId.IsValid(handoff.ChildSessionId) ||
            handoff.ChildSessionId == Id || handoff.Child.ProjectId != ProjectId ||
            handoff.Child.RunId == RunId || handoff.Child.PlanSha256 != PlanSha256 ||
            handoff.Child.PolicyRevision != PolicyRevision || handoff.Child.PolicySha256 != PolicySha256 ||
            !Sha256Hex.IsValid(handoff.Child.SourceSha256) || !Sha256Hex.IsValid(handoff.Child.LineageSha256) ||
            handoff.Child.LineageSha256 == LineageSha256 || now < UpdatedUtc)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var child = Create(handoff.ChildSessionId, handoff.Child, now);
        Move(CollaborationSessionState.Continued, now);
        return child;
    }

    private static CollaborationSession Create(string requestId, CollaborationBinding binding, DateTimeOffset now) =>
        new()
        {
            Id = requestId,
            ProjectId = binding.ProjectId,
            RunId = binding.RunId,
            PlanSha256 = binding.PlanSha256,
            SourceSha256 = binding.SourceSha256,
            LineageSha256 = binding.LineageSha256,
            PolicyRevision = binding.PolicyRevision,
            PolicySha256 = binding.PolicySha256,
            BindingSha256 = binding.Digest(),
            Revision = 1,
            State = CollaborationSessionState.AwaitingDecision,
            CreatedUtc = now,
            UpdatedUtc = now,
        };

    public void RequireCurrent(CollaborationBinding current)
    {
        if (Binding().Digest() != BindingSha256 || current != Binding())
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    public void RequireAwaitingDecision(int revision)
    {
        if (Revision != revision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (State != CollaborationSessionState.AwaitingDecision)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
    }

    public void Cancel(int revision, string? hash, string? confirmation, DateTimeOffset now)
    {
        RequireExact(revision, hash, confirmation, "CANCEL ");
        if (State == CollaborationSessionState.Cancelled)
        {
            return;
        }

        Move(CollaborationSessionState.Cancelled, now);
    }

    public void Interrupt(DateTimeOffset now)
    {
        if (State == CollaborationSessionState.AwaitingDecision)
        {
            Move(CollaborationSessionState.Interrupted, now);
        }
    }

    public void Resume(int revision, string? hash, string? confirmation, CollaborationBinding current, DateTimeOffset now)
    {
        RequireExact(revision, hash, confirmation, "RESUME ");
        if (State != CollaborationSessionState.Interrupted)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        RequireCurrent(current);
        Move(CollaborationSessionState.AwaitingDecision, now);
    }

    private void RequireExact(int revision, string? hash, string? confirmation, string prefix)
    {
        if (Revision != revision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (hash != BindingSha256 || Binding().Digest() != BindingSha256 || confirmation != prefix + hash)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }

    private void Move(CollaborationSessionState state, DateTimeOffset now)
    {
        State = state;
        Revision = checked(Revision + 1);
        UpdatedUtc = now;
    }
}
