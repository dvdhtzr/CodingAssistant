using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Agents;

/// <summary>Bounded host decision metadata; never holds correction text, tool arguments or results.</summary>
internal sealed record OperationalDecision(string Phase, string Outcome, string? Code = null,
    string? Category = null, string? Tool = null, string? SourceRevision = null, int? ResultCount = null,
    int? ConsultationOrdinal = null, int? ConsultationLimit = null, bool? WillRetry = null)
{
    public static OperationalDecision Rejected(string phase, string? category, bool retry) =>
        new(phase, "Rejected", ErrorCode.ModelOutputRejected.Code,
            category is not null && EngineeringRunState.RejectionCategories.Contains(category) ? category : null,
            WillRetry: retry);

    public static OperationalDecision Transport(ErrorCode error, bool? retry) =>
        new("Transport", "Rejected", SafeCode(error), WillRetry: retry);

    public static OperationalDecision Consulted(AtlasInspection? inspection, int ordinal, int limit) =>
        inspection is not null &&
        inspection.Name is ("atlas.find_symbols" or "atlas.get_relationships" or "atlas.source_excerpt") &&
        Sha256Hex.IsValid(inspection.SourceRevision) && inspection.ResultCount is >= 0 and <= 16 &&
        ordinal is >= 1 and <= 2 && limit is >= 1 and <= 2 && ordinal <= limit
            ? new("Atlas", "Completed", Tool: inspection.Name, SourceRevision: inspection.SourceRevision,
                ResultCount: inspection.ResultCount, ConsultationOrdinal: ordinal, ConsultationLimit: limit)
            : new("Atlas", "Completed");

    // AO4 metadata-only terminal classification. The original AO2/AO3 contract
    // keeps its existing vocabulary when expanded role coverage is disabled.
    public static string RoleStopCode(ErrorCode error) =>
        error == ErrorCode.InferenceLeaseInterrupted ? "INFERENCE_LEASE_INTERRUPTED"
        : error == ErrorCode.DelegationNotAuthorized ? "DELEGATION_NOT_AUTHORIZED"
        : error == ErrorCode.AgentCapabilityDenied ? "AGENT_CAPABILITY_DENIED"
        : error == ErrorCode.StaleSourceRun ? "STALE_SOURCE_RUN"
        : error == ErrorCode.SourceChanged ? "SOURCE_CHANGED"
        : error == ErrorCode.SourceScopeChanged ? "SOURCE_SCOPE_CHANGED"
        : error == ErrorCode.StaleRevision ? "STALE_REVISION"
        : error == ErrorCode.StaleDelegationPolicy ? "STALE_DELEGATION_POLICY"
        : error == ErrorCode.ApprovalMismatch ? "APPROVAL_MISMATCH"
        : error == ErrorCode.InferenceQueueFull ? "INFERENCE_QUEUE_FULL"
        : error == ErrorCode.InferenceQueueTimeout ? "INFERENCE_QUEUE_TIMEOUT"
        : error == ErrorCode.RequestCancelled ? "REQUEST_CANCELLED"
        : SafeCode(error);

    public static string SafeCode(ErrorCode error) =>
        error == ErrorCode.ModelOutputRejected ? "MODEL_OUTPUT_REJECTED"
        : error == ErrorCode.ModelOutputTruncated ? "MODEL_OUTPUT_TRUNCATED"
        : error == ErrorCode.ModelOutputAborted ? "MODEL_OUTPUT_ABORTED"
        : error == ErrorCode.ModelThinkingOnly ? "MODEL_THINKING_ONLY"
        : error == ErrorCode.AtlasToolLimit ? "ATLAS_TOOL_LIMIT"
        : error == ErrorCode.LocalModelNotLoaded ? "LOCAL_MODEL_NOT_LOADED"
        : error == ErrorCode.LocalModelUnavailable ? "LOCAL_MODEL_UNAVAILABLE"
        : error == ErrorCode.ModelNotInstalled ? "MODEL_NOT_INSTALLED"
        : error == ErrorCode.InvalidState ? "INVALID_STATE"
        : error == ErrorCode.InvalidInput ? "INVALID_INPUT"
        : "OTHER";
}
