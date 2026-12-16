using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Inference;

/// <summary>Lists the models installed in the local Ollama server. Loopback only; never installs or substitutes.</summary>
public interface IModelCatalog
{
    Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation);

    /// <summary>
    /// The exact digest of one installed model, or null when it cannot be observed unambiguously. Missing evidence
    /// never blocks source-only work.
    /// </summary>
    Task<string?> DigestAsync(string model, CancellationToken cancellation);
}

/// <summary>
/// Fixed owner-local roster. Historical project choices are retained as history, not effective authority.
/// </summary>
public sealed class ModelDefaults
{
    /// <summary>Product Owner, Solution Architect and Technical Lead.</summary>
    public string Interview { get; set; } = "qwen3.5:9b";

    // Internal fixture seam; not bindable from owner HTTP or normal configuration.
    internal bool AllowFixtureProjectChoices { get; set; }

    /// <summary>Software Engineer.</summary>
    public string Coder { get; set; } = "qwen2.5-coder:14b";

    /// <summary>Owner-configured Lead Software Engineer model for new independent reviews.</summary>
    public string Reviewer { get; set; } = "qwen3.5:9b";

    /// <summary>Owner-configured local model for independent static QA.</summary>
    public string Qa { get; set; } = "qwen3.6:35b-a3b";
}

/// <summary>
/// The model a project's roles inherit: the latest specification's model, else the interview's
/// (implemented by Discovery).
/// </summary>
public interface IInheritedModelSource
{
    Task<(string? Interview, string? Inherited)> GetAsync(ProjectId projectId, CancellationToken cancellation);
}

/// <summary>Owner of the <c>agent_role_models</c> table.</summary>
public interface IRoleModelStore
{
    Task<IReadOnlyList<AgentRoleModel>> ListAsync(ProjectId projectId, CancellationToken cancellation);

    Task SetAsync(AgentRoleModel choice, CancellationToken cancellation);

    Task ClearAsync(ProjectId projectId, Domain.Agents.AgentRole role, CancellationToken cancellation);
}

/// <summary>Owner of the <c>inference_leases</c> table. Each call is one transaction with its activity event.</summary>
public interface IInferenceLeaseStore
{
    Task StartAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation);

    Task StartCoordinatedAsync(InferenceLease lease, ActivityEvent activity, CoordinationSourceRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);

    Task<bool> FinishCoordinatedAsync(InferenceLease lease, ActivityEvent activity, CoordinationSourceRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);

    Task StartCoordinatedLeadAsync(InferenceLease lease, ActivityEvent activity, CoordinationLeadRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);

    Task<bool> FinishCoordinatedLeadAsync(InferenceLease lease, ActivityEvent activity, CoordinationLeadRound round,
        IReadOnlyList<CoordinationModel> pins, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);

    /// <summary>Closes only the exact still-Active lease after a failed accepted-response finish.
    /// Never adopts a response. Returns false when the lease is no longer active.</summary>
    Task<bool> AbandonActiveAsync(InferenceLease lease, DateTimeOffset now, bool cancelled,
        CancellationToken cancellation) => throw new DomainException(ErrorCode.DelegationNotAuthorized);

    Task AbandonCoordinatedLeadAsync(InferenceLease lease, CoordinationLeadRound round, DateTimeOffset now,
        bool cancelled, CancellationToken cancellation) =>
        throw new DomainException(ErrorCode.DelegationNotAuthorized);

    /// <summary>Finishes an active lease. Returns false if it is no longer active (for example, interrupted).</summary>
    Task<bool> FinishAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation);

    Task<IReadOnlyList<InferenceLease>> ListAsync(ProjectId projectId, int limit, CancellationToken cancellation);

    /// <summary>Marks every active lease Interrupted with an activity event each. Called once at startup.</summary>
    Task<IReadOnlyList<InferenceLease>> InterruptActiveAsync(DateTimeOffset now, CancellationToken cancellation);
}
