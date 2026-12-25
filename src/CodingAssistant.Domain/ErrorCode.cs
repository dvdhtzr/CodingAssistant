using System.Reflection;
using System.Text;

namespace CodingAssistant.Domain;

/// <summary>How an error is reported to the caller. The Host maps each category to one HTTP status.</summary>
public enum ErrorCategory
{
    /// <summary>The request is malformed or violates a rule the caller can fix (400).</summary>
    Validation,

    /// <summary>The addressed resource does not exist (404).</summary>
    NotFound,

    /// <summary>The request conflicts with current state, revision or a running operation (409).</summary>
    Conflict,

    /// <summary>A local dependency is unavailable: database, model, inference capacity, execution (503).</summary>
    Unavailable,

    /// <summary>A model or external tool returned output that failed validation (502).</summary>
    Provider,

    /// <summary>The caller cancelled the request (499).</summary>
    Cancelled,

    /// <summary>An unexpected failure; details are logged, never returned (500).</summary>
    Internal,
}

/// <summary>
/// The single catalogue of error codes. Every <see cref="DomainException"/> carries one of these;
/// a test fails if a code is used without being declared here.
/// </summary>
public sealed record ErrorCode(string Code, ErrorCategory Category)
{
    public static readonly ErrorCode InvalidInput = new("INVALID_INPUT", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidId = new("INVALID_ID", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidModel = new("INVALID_MODEL", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidAgentRole = new("INVALID_AGENT_ROLE", ErrorCategory.Validation);
    public static readonly ErrorCode NotFound = new("NOT_FOUND", ErrorCategory.NotFound);
    public static readonly ErrorCode InvalidState = new("INVALID_STATE", ErrorCategory.Conflict);
    public static readonly ErrorCode StaleRevision = new("STALE_REVISION", ErrorCategory.Conflict);
    public static readonly ErrorCode IdempotencyConflict = new("IDEMPOTENCY_CONFLICT", ErrorCategory.Conflict);
    public static readonly ErrorCode Busy = new("BUSY", ErrorCategory.Conflict);
    public static readonly ErrorCode ResetConfirmationRequired = new("RESET_CONFIRMATION_REQUIRED", ErrorCategory.Validation);
    public static readonly ErrorCode StaleInterview = new("STALE_INTERVIEW", ErrorCategory.Conflict);
    public static readonly ErrorCode SpecificationNotFound = new("SPECIFICATION_NOT_FOUND", ErrorCategory.NotFound);
    public static readonly ErrorCode SpecificationConflict = new("SPECIFICATION_CONFLICT", ErrorCategory.Conflict);
    public static readonly ErrorCode SpecificationNotApproved = new("SPECIFICATION_NOT_APPROVED", ErrorCategory.Conflict);
    public static readonly ErrorCode StaleSkillReview = new("STALE_SKILL_REVIEW", ErrorCategory.Conflict);
    public static readonly ErrorCode ApprovalMismatch = new("APPROVAL_MISMATCH", ErrorCategory.Conflict);
    public static readonly ErrorCode SkillReviewLimit = new("SKILL_REVIEW_LIMIT", ErrorCategory.Conflict);
    public static readonly ErrorCode SkillUseLimit = new("SKILL_USE_LIMIT", ErrorCategory.Conflict);
    public static readonly ErrorCode SkillScopeDenied = new("SKILL_SCOPE_DENIED", ErrorCategory.Validation);
    public static readonly ErrorCode StaleDecision = new("STALE_DECISION", ErrorCategory.Conflict);
    public static readonly ErrorCode InvalidProfile = new("INVALID_PROFILE", ErrorCategory.Validation);
    public static readonly ErrorCode ArchitectureConflict = new("ARCHITECTURE_CONFLICT", ErrorCategory.Conflict);
    public static readonly ErrorCode ArchitectureNotReady = new("ARCHITECTURE_NOT_READY", ErrorCategory.Conflict);
    public static readonly ErrorCode ArchitecturePlanConflict = new("ARCHITECTURE_PLAN_CONFLICT", ErrorCategory.Conflict);
    public static readonly ErrorCode StaleImplementationPlan = new("STALE_IMPLEMENTATION_PLAN", ErrorCategory.Conflict);
    public static readonly ErrorCode PlanNotApproved = new("PLAN_NOT_APPROVED", ErrorCategory.Conflict);
    public static readonly ErrorCode StaleDelegationPolicy = new("STALE_DELEGATION_POLICY", ErrorCategory.Conflict);
    public static readonly ErrorCode DelegationNotAuthorized = new("DELEGATION_NOT_AUTHORIZED", ErrorCategory.Conflict);
    public static readonly ErrorCode AtlasArchiveDuplicatePath = new("ATLAS_ARCHIVE_DUPLICATE_PATH", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasArchiveEntryInvalid = new("ATLAS_ARCHIVE_ENTRY_INVALID", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasArchiveEntryLimit = new("ATLAS_ARCHIVE_ENTRY_LIMIT", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasArchiveExpansionLimit = new("ATLAS_ARCHIVE_EXPANSION_LIMIT", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasArchivePathInvalid = new("ATLAS_ARCHIVE_PATH_INVALID", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasArchiveRootMismatch = new("ATLAS_ARCHIVE_ROOT_MISMATCH", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasArchiveSizeInvalid = new("ATLAS_ARCHIVE_SIZE_INVALID", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasArchiveSymlinkRejected = new("ATLAS_ARCHIVE_SYMLINK_REJECTED", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasImportDriftInvalid = new("ATLAS_IMPORT_DRIFT_INVALID", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasSnapshotCorrupt = new("ATLAS_SNAPSHOT_CORRUPT", ErrorCategory.Internal);
    public static readonly ErrorCode AtlasImportInputInvalid = new("ATLAS_IMPORT_INPUT_INVALID", ErrorCategory.Validation);
    public static readonly ErrorCode AtlasImportLimit = new("ATLAS_IMPORT_LIMIT", ErrorCategory.Conflict);
    public static readonly ErrorCode AtlasGraphSizeLimit = new("ATLAS_GRAPH_SIZE_LIMIT", ErrorCategory.Conflict);
    public static readonly ErrorCode DocumentationFetchDisabled = new("DOCUMENTATION_FETCH_DISABLED", ErrorCategory.Conflict);
    public static readonly ErrorCode DocumentationFetchFailed = new("DOCUMENTATION_FETCH_FAILED", ErrorCategory.Unavailable);
    public static readonly ErrorCode DocumentationContentRejected = new("DOCUMENTATION_CONTENT_REJECTED", ErrorCategory.Validation);
    public static readonly ErrorCode DocumentationSelectionEmpty = new("DOCUMENTATION_SELECTION_EMPTY", ErrorCategory.Conflict);
    public static readonly ErrorCode AtlasRepositoryNotAccessible = new("ATLAS_REPOSITORY_NOT_ACCESSIBLE", ErrorCategory.Unavailable);
    public static readonly ErrorCode AtlasNewestCommitUnknown = new("ATLAS_NEWEST_COMMIT_UNKNOWN", ErrorCategory.Unavailable);
    public static readonly ErrorCode AtlasRepositoryDownloadFailed = new("ATLAS_REPOSITORY_DOWNLOAD_FAILED", ErrorCategory.Unavailable);
    public static readonly ErrorCode InvalidProjectPath = new("INVALID_PROJECT_PATH", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidProjectPlan = new("INVALID_PROJECT_PLAN", ErrorCategory.Conflict);
    public static readonly ErrorCode StaticValidationFailed = new("STATIC_VALIDATION_FAILED", ErrorCategory.Provider);
    public static readonly ErrorCode ProjectSizeLimit = new("PROJECT_SIZE_LIMIT", ErrorCategory.Conflict);
    public static readonly ErrorCode BuildBusy = new("BUILD_BUSY", ErrorCategory.Conflict);
    public static readonly ErrorCode BuildNotComplete = new("BUILD_NOT_COMPLETE", ErrorCategory.Conflict);
    public static readonly ErrorCode ModelNotQualified = new("MODEL_NOT_QUALIFIED", ErrorCategory.Validation);
    public static readonly ErrorCode TaskProfileUnsupported = new("TASK_PROFILE_UNSUPPORTED", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidExecutionPlan = new("INVALID_EXECUTION_PLAN", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidLimit = new("INVALID_LIMIT", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidCursor = new("INVALID_CURSOR", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidVersion = new("INVALID_VERSION", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidRequestId = new("INVALID_REQUEST_ID", ErrorCategory.Validation);
    public static readonly ErrorCode InvalidPlanHash = new("INVALID_PLAN_HASH", ErrorCategory.Validation);
    public static readonly ErrorCode StaleVersion = new("STALE_VERSION", ErrorCategory.Conflict);
    public static readonly ErrorCode ExecutionPlanConflict = new("EXECUTION_PLAN_CONFLICT", ErrorCategory.Conflict);
    public static readonly ErrorCode AtlasToolLimit = new("ATLAS_TOOL_LIMIT", ErrorCategory.Provider);
    public static readonly ErrorCode ResumeNotAvailable = new("RESUME_NOT_AVAILABLE", ErrorCategory.Conflict);
    public static readonly ErrorCode StaleSourceRun = new("STALE_SOURCE_RUN", ErrorCategory.Conflict);
    public static readonly ErrorCode SmokeIsolationAckRequired = new("SMOKE_ISOLATION_ACK_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode DockerCheckRequired = new("DOCKER_CHECK_REQUIRED", ErrorCategory.Unavailable);
    public static readonly ErrorCode SmokeBusy = new("SMOKE_BUSY", ErrorCategory.Conflict);
    public static readonly ErrorCode SmokeEvidenceMismatch = new("SMOKE_EVIDENCE_MISMATCH", ErrorCategory.Conflict);
    public static readonly ErrorCode SourceScopeChanged = new("SOURCE_SCOPE_CHANGED", ErrorCategory.Conflict);
    public static readonly ErrorCode SourceChanged = new("SOURCE_CHANGED", ErrorCategory.Conflict);
    public static readonly ErrorCode EngineeringFailed = new("ENGINEERING_FAILED", ErrorCategory.Internal);
    public static readonly ErrorCode AgentCapabilityDenied = new("AGENT_CAPABILITY_DENIED", ErrorCategory.Conflict);
    public static readonly ErrorCode DatabaseUnavailable = new("DATABASE_UNAVAILABLE", ErrorCategory.Unavailable);
    public static readonly ErrorCode PrivateDataUnavailable = new("PRIVATE_DATA_UNAVAILABLE", ErrorCategory.Unavailable);
    public static readonly ErrorCode LocalModelUnavailable = new("LOCAL_MODEL_UNAVAILABLE", ErrorCategory.Unavailable);
    public static readonly ErrorCode ModelNotInstalled = new("MODEL_NOT_INSTALLED", ErrorCategory.Unavailable);
    public static readonly ErrorCode LocalModelNotLoaded = new("LOCAL_MODEL_NOT_LOADED", ErrorCategory.Unavailable);
    public static readonly ErrorCode InferenceQueueFull = new("INFERENCE_QUEUE_FULL", ErrorCategory.Unavailable);
    public static readonly ErrorCode InferenceQueueTimeout = new("INFERENCE_QUEUE_TIMEOUT", ErrorCategory.Unavailable);
    public static readonly ErrorCode InferenceLeaseInterrupted = new("INFERENCE_LEASE_INTERRUPTED", ErrorCategory.Unavailable);
    public static readonly ErrorCode EvaluationCriteriaInvalid = new("EVALUATION_CRITERIA_INVALID", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationContractNotCurrent = new("EVALUATION_CONTRACT_NOT_CURRENT", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationContractCoverageInvalid = new("EVALUATION_CONTRACT_COVERAGE_INVALID", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationMandatoryCaseMissing = new("EVALUATION_MANDATORY_CASE_MISSING", ErrorCategory.Conflict);
    public static readonly ErrorCode BehavioralContractReviewRequired = new("BEHAVIORAL_CONTRACT_REVIEW_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationDescriptorNotCurrent = new("EVALUATION_DESCRIPTOR_NOT_CURRENT", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationPlanConfirmationRequired = new("EVALUATION_PLAN_CONFIRMATION_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationPlanReviewRequired = new("EVALUATION_PLAN_REVIEW_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationExecutionProposalNotCurrent = new("EVALUATION_EXECUTION_PROPOSAL_NOT_CURRENT", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationExecutionConfirmationRequired = new("EVALUATION_EXECUTION_CONFIRMATION_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationBinderProvenanceRequired = new("EVALUATION_BINDER_PROVENANCE_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationBinderProvenanceInvalid = new("EVALUATION_BINDER_PROVENANCE_INVALID", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationBinderModulePinsRequired = new("EVALUATION_BINDER_MODULE_PINS_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotHostFilePinsRequired = new("PILOT_HOST_FILE_PINS_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationBinderUnavailable = new("EVALUATION_BINDER_UNAVAILABLE", ErrorCategory.Unavailable);
    public static readonly ErrorCode EvaluationBinderTimeout = new("EVALUATION_BINDER_TIMEOUT", ErrorCategory.Unavailable);
    public static readonly ErrorCode EvaluationBinderResponseInvalid = new("EVALUATION_BINDER_RESPONSE_INVALID", ErrorCategory.Provider);
    public static readonly ErrorCode PilotReceiptSelectionInvalid = new("PILOT_RECEIPT_SELECTION_INVALID", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotLocalWindowsOnly = new("PILOT_LOCAL_WINDOWS_ONLY", ErrorCategory.Unavailable);
    public static readonly ErrorCode PilotJobOwnershipUnconfirmed = new("PILOT_JOB_OWNERSHIP_UNCONFIRMED", ErrorCategory.Unavailable);
    public static readonly ErrorCode PilotJobIoUnconfirmed = new("PILOT_JOB_IO_UNCONFIRMED", ErrorCategory.Unavailable);
    public static readonly ErrorCode PilotDispatchBindingChanged = new("PILOT_DISPATCH_BINDING_CHANGED", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotJobIoBindingChanged = new("PILOT_JOB_IO_BINDING_CHANGED", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotHostResponseInvalid = new("PILOT_HOST_RESPONSE_INVALID", ErrorCategory.Provider);
    public static readonly ErrorCode PilotBuildEvidenceRequired = new("PILOT_BUILD_EVIDENCE_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotDispatchEvidenceRequired = new("PILOT_DISPATCH_EVIDENCE_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotJobIoEvidenceRequired = new("PILOT_JOB_IO_EVIDENCE_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotAdmissionAttemptReused = new("PILOT_ADMISSION_ATTEMPT_REUSED", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotNativeCleanupPending = new("PILOT_NATIVE_CLEANUP_PENDING", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotNativeRecoveryIdentityInvalid = new("PILOT_NATIVE_RECOVERY_IDENTITY_INVALID", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotNativeCleanupNotTerminal = new("PILOT_NATIVE_CLEANUP_NOT_TERMINAL", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotNativeCleanupResponseInvalid = new("PILOT_NATIVE_CLEANUP_RESPONSE_INVALID", ErrorCategory.Provider);
    public static readonly ErrorCode PilotNativeOwnerLeaseUnavailable = new("PILOT_NATIVE_OWNER_LEASE_UNAVAILABLE", ErrorCategory.Unavailable);
    public static readonly ErrorCode PilotNativeOwnerDirectoryInvalid = new("PILOT_NATIVE_OWNER_DIRECTORY_INVALID", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotTransportResponseInvalid = new("PILOT_TRANSPORT_RESPONSE_INVALID", ErrorCategory.Provider);
    public static readonly ErrorCode PilotAdmissionNotCurrent = new("PILOT_ADMISSION_NOT_CURRENT", ErrorCategory.Conflict);
    public static readonly ErrorCode PilotAdmissionConfirmationRequired = new("PILOT_ADMISSION_CONFIRMATION_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode EvaluationRuntimeUnqualified = new("EVALUATION_RUNTIME_UNQUALIFIED", ErrorCategory.Unavailable);
    public static readonly ErrorCode EvaluationExecutionAdapterNotQualified = new("EVALUATION_EXECUTION_ADAPTER_NOT_QUALIFIED", ErrorCategory.Unavailable);
    public static readonly ErrorCode GeneratedExecutionAuthorizationRequired = new("GENERATED_EXECUTION_AUTHORIZATION_REQUIRED", ErrorCategory.Conflict);
    public static readonly ErrorCode GeneratedExecutionAuthorizationSpent = new("GENERATED_EXECUTION_AUTHORIZATION_SPENT", ErrorCategory.Conflict);
    public static readonly ErrorCode VerificationHostProvenanceUnestablished = new("VERIFICATION_HOST_PROVENANCE_UNESTABLISHED", ErrorCategory.Conflict);
    public static readonly ErrorCode ExecutionUnavailable = new("EXECUTION_UNAVAILABLE", ErrorCategory.Unavailable);
    public static readonly ErrorCode ModelOutputRejected = new("MODEL_OUTPUT_REJECTED", ErrorCategory.Provider);
    public static readonly ErrorCode ModelOutputTruncated = new("MODEL_OUTPUT_TRUNCATED", ErrorCategory.Provider);
    public static readonly ErrorCode ModelOutputAborted = new("MODEL_OUTPUT_ABORTED", ErrorCategory.Provider);
    public static readonly ErrorCode ModelThinkingOnly = new("MODEL_THINKING_ONLY", ErrorCategory.Provider);
    public static readonly ErrorCode SkillContentInvalid = new("SKILL_CONTENT_INVALID", ErrorCategory.Internal);
    public static readonly ErrorCode RequestCancelled = new("REQUEST_CANCELLED", ErrorCategory.Cancelled);
    public static readonly ErrorCode InternalError = new("INTERNAL_ERROR", ErrorCategory.Internal);

    /// <summary>Every declared code, for catalogue tests and API documentation.</summary>
    public static IReadOnlyList<ErrorCode> All { get; } =
        [.. typeof(ErrorCode)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(ErrorCode))
            .Select(f => (ErrorCode)f.GetValue(null)!)];

    public override string ToString() => Code;
}

/// <summary>An expected, reportable failure carrying a catalogued <see cref="ErrorCode"/>.</summary>
/// <param name="error">What the caller is told.</param>
/// <param name="cause">The failure this one replaces. Log it only through <see cref="CauseOf"/>.</param>
public sealed class DomainException(ErrorCode error, Exception? cause = null) : Exception(error.Code, cause)
{
    public ErrorCode Error { get; } = error;

    /// <summary>
    /// The types of an exception and of the ones inside it, outermost first. Their messages can hold addresses,
    /// paths or parsed content, which the logging policy keeps out of logs and records.
    /// </summary>
    public static string CauseOf(Exception exception)
    {
        var types = new List<string>();
        for (var current = exception; current is not null && types.Count < 4; current = current.InnerException)
        {
            types.Add(current.GetType().Name);
        }

        return string.Join(" < ", types);
    }

    /// <summary>
    /// What a logger prints when it is given this exception: the code, the types of the causes and where each was
    /// thrown, without the messages of the causes.
    /// </summary>
    public override string ToString()
    {
        var text = new StringBuilder().Append(nameof(DomainException)).Append(": ").Append(Error.Code);
        for (Exception? current = this; current is not null; current = current.InnerException)
        {
            if (current != this)
            {
                text.AppendLine().Append("caused by ").Append(current.GetType().Name);
            }

            if (current.StackTrace is { } trace)
            {
                text.AppendLine().Append(trace);
            }
        }

        return text.ToString();
    }
}
