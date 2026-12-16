using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Engineering;

/// <summary>Starts a run for the approved plan, or, with <see cref="ResumeRunId"/>, resumes the latest stopped run.</summary>
public sealed record StartEngineeringRunRequest(int PlanRevision, string? PlanSha256, string? ResumeRunId = null);

/// <summary>What admission sees, inside the admitting transaction.</summary>
public sealed record EngineeringAdmission(PlanningState Planning, string? LatestRunId,
    Func<string, Task<EngineeringRunState>> LoadRunAsync);

/// <summary>A host-verified, read-only atlas lookup the Software Engineer made: tool, revision and count only.</summary>
public sealed record AtlasInspection(string Name, string SourceRevision, int ResultCount);

/// <summary>Everything the Software Engineer receives for one approved task. All of it is untrusted data.</summary>
public sealed record SoftwareEngineerRequest(
    ProjectId ProjectId,
    string Model,
    string Objective,
    string ApprovedSpecification,
    ImplementationPlan Plan,
    ArchitectureBinding Architecture,
    ImplementationWorkItem WorkItem,
    IReadOnlyList<EngineeringSourceFile> ExistingFiles,
    string ReferenceId,
    Func<AtlasInspection, Task> OnAtlasInspection,
    Func<int, string, Task> OnOutputRejected)
{
    public AgentWorkBinding? WorkBinding { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public RoleKnowledgeInvocation? Knowledge { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CoordinationSourceInvocation? Coordination { get; init; }
}

/// <summary>An accepted change set and the SHA-256 of the exact response text it came from (for provenance).</summary>
public sealed record EngineeringResult(EngineeringChangeSet Changes, string ResponseSha256)
{
    public QualifiedEngineerCandidate? QualifiedCandidate { get; init; }
}

/// <summary>The Software Engineer agent (implemented in the Agents project). Source text only; no tools.</summary>
public interface ISoftwareEngineer
{
    Task<EngineeringResult> ImplementAsync(SoftwareEngineerRequest request, CancellationToken cancellation);
}

/// <summary>
/// Computes the atlas ledger entry for one committed source change (implemented in the CodeAtlas project).
/// Returns null when no file changed. Indexing failures never block the source save.
/// </summary>
public interface IAtlasLedger
{
    AtlasLedgerEntry? Next(string runId, int sequence, string workItemId, IReadOnlyList<EngineeringSourceFile> before,
        IReadOnlyList<EngineeringSourceFile> after, DateTimeOffset now);
}

/// <summary>
/// Owner of the engineering-run tables, engineering messages and the atlas ledger. The planning state is read
/// through the Planning module's own query on the same transaction.
/// </summary>
public interface IEngineeringStore
{
    Task<EngineeringRunState> LoadAsync(ProjectId projectId, string runId, CancellationToken cancellation);

    Task<EngineeringRunState?> LatestAsync(ProjectId projectId, CancellationToken cancellation);

    /// <summary>Saves a newly admitted run. A second running run for the project is BUILD_BUSY.</summary>
    Task<EngineeringRunState> AdmitAsync(ProjectId projectId, Func<EngineeringAdmission, Task<EngineeringRunState>> admit,
        CancellationToken cancellation, BoundedGenerationAdmission? boundedAdmission = null);

    // Preparation-only profiles fail closed unless the owner-local durable gate validates
    // the exact admitted job before the worker requests any inference.
    Task<bool> AdmitContractAwareJobAsync(ProjectId projectId, JobId jobId, EngineeringRunJob payload,
        CancellationToken cancellation) => Task.FromResult(false);

    /// <summary>
    /// Loads the run, applies <paramref name="change"/>, and saves it with its activity and, when returned, one
    /// atlas ledger entry. The change receives the next ledger sequence.
    /// </summary>
    Task<T> UpdateAsync<T>(ProjectId projectId, string runId,
        Func<EngineeringRunState, int, (T Result, AtlasLedgerEntry? Ledger)> change, CancellationToken cancellation);

    /// <summary>Marks every running run interrupted after a restart. Called once at startup.</summary>
    Task<int> InterruptRunningAsync(DateTimeOffset now, CancellationToken cancellation);

    Task<IReadOnlyList<EngineeringMessage>> MessagesAsync(ProjectId projectId, long after, CancellationToken cancellation);

    Task<IReadOnlyList<AtlasLedgerEntry>> LedgerAsync(string runId, int after, int limit, CancellationToken cancellation);

    Task<int> LastLedgerSequenceAsync(string runId, CancellationToken cancellation);

    /// <summary>Ledger entries that still hold a graph, without loading the graphs.</summary>
    Task<IReadOnlyList<AtlasLedgerEntry>> RetainedGraphsAsync(string runId, CancellationToken cancellation);

    /// <summary>One ledger entry with its graph, or null.</summary>
    Task<AtlasLedgerEntry?> LedgerEntryAsync(string runId, int sequence, CancellationToken cancellation);
}

/// <summary>Payload of the durable engineering-run job.</summary>
public sealed record EngineeringRunJob(string ProjectId, string RunId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? BoundedAdmissionSha256 = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    KnowledgeJobGrant? KnowledgeGrant = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? KnowledgePreviousRunId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? CoordinationAdmissionSha256 = null);

/// <summary>A host-executed atlas lookup: the receipt to record and the result to return to the model.</summary>
public sealed record AtlasInspectionReply(AtlasInspection Observation, string ResultJson);

/// <summary>
/// Read-only atlas inspection for the Software Engineer (implemented in the CodeAtlas project). Only the run's
/// already-saved files are searched; nothing is executed.
/// </summary>
public interface IAtlasInspector
{
    /// <summary>The most lookups one task may make (v1: two).</summary>
    int MaximumPerTask { get; }

    /// <summary>Whether <paramref name="text"/> is shaped as an inspection request (well-formed or not).</summary>
    bool IsRequest(string text);

    /// <summary>
    /// Null when <paramref name="text"/> is not an inspection request. A malformed request is MODEL_OUTPUT_REJECTED.
    /// </summary>
    AtlasInspectionReply? TryInspect(string text, string planSha256, IReadOnlyList<EngineeringSourceFile> files);
}
