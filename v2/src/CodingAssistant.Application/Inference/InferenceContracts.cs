using CodingAssistant.Domain.Activity;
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
/// Default model per role, from configuration (ADR V2-001 §6.9). The values are only the
/// pre-selected defaults; the owner may choose any installed model per project.
/// </summary>
public sealed class ModelDefaults
{
    /// <summary>Interview model, also inherited by the Solution Architect and Technical Lead.</summary>
    public string Interview { get; set; } = "qwen2.5-coder:14b";

    /// <summary>Software Engineer and QA Engineer.</summary>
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

    /// <summary>Finishes an active lease. Returns false if it is no longer active (for example, interrupted).</summary>
    Task<bool> FinishAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation);

    Task<IReadOnlyList<InferenceLease>> ListAsync(ProjectId projectId, int limit, CancellationToken cancellation);

    /// <summary>Marks every active lease Interrupted with an activity event each. Called once at startup.</summary>
    Task<IReadOnlyList<InferenceLease>> InterruptActiveAsync(DateTimeOffset now, CancellationToken cancellation);
}
