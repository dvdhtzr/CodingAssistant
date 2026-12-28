using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Agents;

/// <summary>What an agent call is for. Selects the response format and generation limits.</summary>
public enum AgentPurpose
{
    Interview,
    Specification,
    Architecture,
    TechnicalLead,
    SoftwareEngineer,
    QaEngineer,
    LeadSoftwareEngineer,

    /// <summary>Draft file manifest (v1 legacy generator).</summary>
    DraftPlan,

    /// <summary>One draft file (v1 legacy generator).</summary>
    DraftFile,

    /// <summary>A static HTML preview page.</summary>
    HtmlPreview,

    /// <summary>Independent assessment of evaluator coverage, not source review or execution.</summary>
    BehavioralContractReview,

    /// <summary>Bounded selection of host-generated causal evidence; not semantic adjudication.</summary>
    CausalEvidenceSelection,

    /// <summary>Isolated AK2 qualification only; never source-producing.</summary>
    McpFixtureSelection,
    McpFixtureContinuation,

    /// <summary>One part of a guide to an imported commit. Read-only text; never source-producing.</summary>
    ProjectGuide,

    /// <summary>Proposed test steps for a simple web project. Plain data that the owner approves; never source-producing.</summary>
    WebTestList,

    /// <summary>Exact edits to an imported commit, kept as a patch for the owner. Nothing applies or runs them.</summary>
    ProjectChange,

    /// <summary>Where a review of a saved snapshot says things are. Read-only; never source-producing.</summary>
    ProjectReview,
}

/// <summary>Host-only diagnostic operation identity; never a capability or authority.</summary>
public enum AgentObservationOperation
{
    Unclassified,
    ProductOwnerInterview,
    ProductOwnerSpecification,
    ProductOwnerKnowledgeSpecification,
    SolutionArchitectRecommendation,
    SolutionArchitectKnowledgeRecommendation,
    TechnicalLeadPlan,
    TechnicalLeadKnowledgePlan,
    TechnicalLeadCommunication,
    TechnicalLeadReorganization,
    TechnicalLeadDelegatedTriage,
    SoftwareEngineerImplementation,
    SoftwareEngineerRepair,
    DraftManifest,
    DraftFile,
    HtmlPreview,
    McpFixtureSelection,
    McpFixtureContinuation,
    LeadFileReview,
    QaFileReview,
    RepairRecheck,
    LineageRecheck,
    IssueVerification,
    BehavioralContractReview,
}

public enum AgentObservationPath
{
    Pipeline,
    DirectRound,
}

public enum AgentSpeaker
{
    User,
    Assistant,
}

/// <summary>One message in the conversation an agent receives. All of it is untrusted data.</summary>
public sealed record AgentMessage(AgentSpeaker Speaker, string Text);

/// <summary>
/// One model round trip on behalf of a role. The host supplies every field; nothing here comes from a
/// model. The policy is appended to the role's identity instructions. Agents never receive tools.
/// </summary>
public sealed record AgentCall(
    ProjectId ProjectId,
    AgentRole Role,
    AgentPurpose Purpose,
    string Model,
    string ReferenceId,
    string? SourceSha256,
    string Policy,
    IReadOnlyList<AgentMessage> Messages)
{
    /// <summary>Host-owned JSON schema for this answer. It guides the provider only; the contract still decides.
    /// Null uses the purpose's own format, because one purpose serves answers of different shapes.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Text.Json.JsonElement? ResponseSchema { get; init; }

    /// <summary>Host-owned guard for delegated review calls; never included in provider messages.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Func<CancellationToken, Task>? RequireCurrentAsync { get; init; }

    /// <summary>Host-composed auxiliary knowledge identity; never changes canonical work/source identity.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? KnowledgeContextSha256 { get; init; }

    /// <summary>Optional exact provider digest for delegated work.</summary>
    public string? ExpectedModelDigest { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CoordinationPlanningInvocation? Coordination { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CoordinationSourceInvocation? SourceCoordination { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CoordinationLeadInvocation? LeadCoordination { get; init; }

    /// <summary>Optional host-owned direct-operation label; not admission authority or a provider input.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public AgentObservationOperation? ObservationOperation { get; init; }

    /// <summary>Exact host job identity for optional historical lineage receipt lookup; never provider input or authority.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ObservationJobId { get; init; }

    /// <summary>Host-owned optional transport metadata sink; never sent to the model.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Action<ObservedAcceptedTransport>? ObserveAcceptedTransport { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public Action<ObservedOrdinaryLease>? ObserveOrdinaryLease { get; init; }

    /// <summary>Optional host-owned metadata correlation; never sent to the model.</summary>
    public AgentTraceContext? Trace { get; init; }

    /// <summary>Optional host-side selection evidence, not a model instruction.</summary>
    public AgentContextManifest? ContextManifest { get; init; }

    /// <summary>Host-owned engineering work identity, not an instruction or authority receipt.</summary>
    public AgentWorkBinding? WorkBinding { get; init; }

    /// <summary>Host count of actual typed history when it cannot be represented as legacy AgentMessages.</summary>
    public int? TypedHistoryMessageCount { get; init; }
}

/// <summary>Exact run, assigned task and durable job associated with an initial engineering invocation.</summary>
public sealed record AgentWorkBinding(string RunId, string WorkItemId, string JobId);

/// <summary>Logical invocation and distinct round/correction attempt ordinals.</summary>
public sealed record AgentTraceContext(string InvocationId, int Round, int Attempt)
{
    public AgentObservationOperation? Operation { get; init; }

    public AgentObservationPath? Path { get; init; }

    public int? ContractMaxAttempts { get; init; }

    public int? ContractMaxConsultations { get; init; }

    public IReadOnlyList<string>? RoleContext { get; init; }

    // AO4 metadata-only adjacent-stage batching; never provider input or capture authority.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool BatchAdjacentObservations { get; init; }

    // A with-expression for a subsequent round shares the original invocation's health.
    public AgentObservationHealth ObservationHealth { get; } = new();
}

/// <summary>Invocation-local optional observation health, never an inference or source authority.</summary>
public sealed class AgentObservationHealth
{
    private int _writesSuppressed;
    private int _hintsSuppressed;
    private int _captureSuppressed;
    private RecordingPolicy? _capturePolicy;
    private CapturedRound? _lastCapturedRound;

    public bool WritesSuppressed => Volatile.Read(ref _writesSuppressed) != 0;
    public bool HintsSuppressed => Volatile.Read(ref _hintsSuppressed) != 0;

    public bool CaptureSuppressed => Volatile.Read(ref _captureSuppressed) != 0;

    public void SuppressCapture() => Interlocked.Exchange(ref _captureSuppressed, 1);

    /// <summary>First-round consent only; later opt-in must not record earlier context.</summary>
    public bool MatchCapturePolicy(RecordingPolicy policy, int round) =>
        round == 1
            ? Interlocked.CompareExchange(ref _capturePolicy, policy, null) is null
            : Volatile.Read(ref _capturePolicy) == policy;

    public sealed record CapturedRound(int Round, string LeaseId, RecordingPolicy Policy);

    public void MarkCapturedRound(int round, string leaseId, RecordingPolicy policy) =>
        Volatile.Write(ref _lastCapturedRound, new CapturedRound(round, leaseId, policy));

    public CapturedRound? CaptureForRound(int round) =>
        !CaptureSuppressed && Volatile.Read(ref _lastCapturedRound) is { } captured && captured.Round == round
            ? captured : null;

    public bool SuppressWrites() => Interlocked.Exchange(ref _writesSuppressed, 1) == 0;
    public bool SuppressHints() => Interlocked.Exchange(ref _hintsSuppressed, 1) == 0;
}

/// <summary>
/// Sends one <see cref="AgentCall"/> through the inference gate (capacity, lease, activity) to the
/// local model and returns the raw response text. Callers validate the text.
/// </summary>
public interface IAgentInvoker
{
    Task<string> InvokeAsync(AgentCall call, CancellationToken cancellation);
}

/// <summary>Transport acceptance with an exact observed model digest and response hash. Not a validated decision.</summary>
public sealed record AcceptedAgentReply(string Text, string LeaseId, string ModelDigest, string ResponseSha256);

/// <summary>Metadata only, for correlating the actual accepted round; no answer text or authority.</summary>
public sealed record ObservedAcceptedTransport(string LeaseId, string ModelDigest, string ResponseSha256);

/// <summary>Actual accepted lease identity; ordinary calls need not have a pinned digest.</summary>
public sealed record ObservedOrdinaryLease(string LeaseId, string? ModelDigest, string? ResponseSha256);

/// <summary>Host-only invocation requiring pinned provider identity and returning the exact durable lease.</summary>
public interface IReceiptBoundAgentInvoker
{
    Task<AcceptedAgentReply> InvokeBoundAsync(AgentCall call, string expectedModelDigest, CancellationToken cancellation,
        Func<CancellationToken, Task>? requireCurrent = null);
}

/// <summary>Everything the Product Owner receives for one interview turn or specification draft.</summary>
public sealed record ProductOwnerRequest(
    ProjectId ProjectId,
    string Model,
    string Objective,
    IReadOnlyList<InterviewMessage> Transcript,
    string ReferenceId,
    string? SkillInstructions = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public OrdinaryArtifactObservation? ArtifactObservation { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public CoordinationPlanningInvocation? Coordination { get; init; }
}

/// <summary>The Product Owner agent (implemented in the Agents project).</summary>
public interface IProductOwner
{
    Task<InterviewReply> AskAsync(ProductOwnerRequest request, CancellationToken cancellation);

    Task<string> DraftSpecificationAsync(ProductOwnerRequest request, CancellationToken cancellation);
}
