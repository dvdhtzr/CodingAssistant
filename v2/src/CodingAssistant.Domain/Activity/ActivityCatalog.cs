namespace CodingAssistant.Domain.Activity;

public enum ActivityCategory
{
    Team,
    Engineering,
    Diagnostics,
    System,
}

/// <summary>
/// The closed set of activity kinds with their category and display label. Labels are host
/// constants, never model text. The v1 kinds and labels are carried over unchanged
/// (v1 <c>EngineeringActivityStore.Describe</c>); recording an unknown kind is a bug and throws.
/// </summary>
public static class ActivityCatalog
{
    private static readonly Dictionary<string, (ActivityCategory Category, string Label)> Kinds = new(StringComparer.Ordinal)
    {
        ["SpecificationHandoff"] = (ActivityCategory.Team, "Approved specification handed to architect"),
        ["ArchitectureProposalSaved"] = (ActivityCategory.Team, "Architecture proposal saved for owner"),
        ["KnowledgeArchitectureContextUsed"] = (ActivityCategory.Team, "Knowledge context supplied to architecture recommendation"),
        ["RoleKnowledgeJobAdmitted"] = (ActivityCategory.Team, "Owner admitted exact role knowledge for one job"),
        ["RoleKnowledgeContextUsed"] = (ActivityCategory.Team, "Role knowledge context supplied; not semantic verification"),
        ["RoleKnowledgeCitation"] = (ActivityCategory.Team, "Role knowledge citation supplied as reference data"),
        ["KnowledgeArchitectureCitation"] = (ActivityCategory.Team, "Knowledge citation supplied to architect"),
        ["McpFixtureGrantApproved"] = (ActivityCategory.System, "Owner approved isolated MCP fixture grant"),
        ["McpFixtureGrantRevoked"] = (ActivityCategory.System, "Owner revoked isolated MCP fixture grant"),
        ["McpFixtureInvocationAdmitted"] = (ActivityCategory.Engineering, "Owner admitted exact MCP fixture invocation"),
        ["McpFixtureDispatchAdmitted"] = (ActivityCategory.Engineering, "Single-use read-only MCP fixture dispatch admitted"),
        ["McpFixtureResultRecorded"] = (ActivityCategory.Engineering, "MCP fixture result metadata recorded"),
        ["McpFixtureInvocationCompleted"] = (ActivityCategory.Engineering, "MCP fixture continuation recorded; no source or execution authority"),
        ["McpFixtureInvocationStopped"] = (ActivityCategory.Diagnostics, "MCP fixture invocation stopped without replay"),
        ["McpFixtureInvocationInterrupted"] = (ActivityCategory.Diagnostics, "MCP fixture invocation interrupted; no replay"),
        ["PlanProposed"] = (ActivityCategory.Team, "Implementation plan proposed"),
        ["PlanApproved"] = (ActivityCategory.Team, "Exact implementation plan approved"),
        ["DelegationProposed"] = (ActivityCategory.Team, "Delegation proposed; not approved"),
        ["DelegationApproved"] = (ActivityCategory.Team, "Exact delegation policy approved"),
        ["DelegationRevoked"] = (ActivityCategory.Team, "Delegation revoked"),
        ["TaskAssignment"] = (ActivityCategory.Team, "Approved assignment dispatched"),
        ["TaskCompleted"] = (ActivityCategory.Team, "Source saved; not tested"),
        ["EngineeringRunAdmitted"] = (ActivityCategory.Engineering, "Source-only engineering run admitted"),
        ["EngineeringRunResumed"] = (ActivityCategory.Engineering, "Owner-authorized source run resumed"),
        ["EngineeringRunCompleted"] = (ActivityCategory.Engineering, "Source generation completed; not tested"),
        ["EngineeringSubpackageStarted"] = (ActivityCategory.Team, "Software Engineer received bounded child package"),
        ["EngineeringSubpackageCompleted"] = (ActivityCategory.Engineering, "Child package source committed; not tested"),
        ["EngineeringRunFailed"] = (ActivityCategory.Diagnostics, "Engineering run stopped safely"),
        ["EngineeringRunInterrupted"] = (ActivityCategory.Diagnostics, "Engineering run interrupted"),
        ["EngineerNativeAtlasAdmitted"] = (ActivityCategory.Engineering, "Native read-only Atlas call admitted; result pending"),
        ["EngineerNativeAtlasCompleted"] = (ActivityCategory.Engineering, "Native read-only Atlas result recorded"),
        ["OllamaNativeToolResponseAccepted"] = (ActivityCategory.Engineering, "Native tool request accepted by transport; not a source candidate"),
        ["EngineerAtlasInspected"] = (ActivityCategory.Engineering, "Read-only Code Atlas inspection recorded"),
        ["ObservatoryProtectedExportAdmitted"] = (ActivityCategory.System, "Protected diagnostic export admitted; delivery not attested"),
        ["ObservatoryProtectedPurge"] = (ActivityCategory.System, "Owner purged optional Observatory diagnostics"),
        ["ObservatoryRecordingPolicyChanged"] = (ActivityCategory.System, "Owner changed protected recording consent"),
        ["ObservatoryProtectedReadAdmitted"] = (ActivityCategory.System, "Protected read admitted; delivery not attested"),
        ["ObservatoryInvocationObserved"] = (ActivityCategory.Diagnostics, "Operational invocation observation; not source verification"),
        ["ObservatoryArtifactSaved"] = (ActivityCategory.Diagnostics, "Observed artifact saved; not source verification"),
        ["EngineerOutputRejected"] = (ActivityCategory.Diagnostics, "Engineer output rejected; source unchanged"),
        ["OllamaRequestQueued"] = (ActivityCategory.Engineering, "Waiting for local inference capacity"),
        ["OllamaRequestStarted"] = (ActivityCategory.Engineering, "Local Ollama request started"),
        ["OllamaResponseAccepted"] = (ActivityCategory.Engineering, "Local response accepted by transport; not source verification"),
        ["OllamaRequestCancelled"] = (ActivityCategory.Diagnostics, "Local Ollama request cancelled"),
        ["OllamaRequestStopped"] = (ActivityCategory.Diagnostics, "Local Ollama request failed or response rejected"),
        ["OllamaRequestInterrupted"] = (ActivityCategory.Diagnostics, "Previous provider lease interrupted at startup; no response assumed"),
        ["LeadReviewAdmitted"] = (ActivityCategory.Engineering, "Independent lead source review admitted"),
        ["LeadFileReviewed"] = (ActivityCategory.Engineering, "Independent architecture review saved; not tested"),
        ["LeadAtlasInspected"] = (ActivityCategory.Engineering, "Lead reviewer read-only Code Atlas inspection"),
        ["LeadReviewCompleted"] = (ActivityCategory.Engineering, "Lead static review completed; not tested"),
        ["LeadReviewFailed"] = (ActivityCategory.Diagnostics, "Lead static review stopped safely"),
        ["LeadReviewInterrupted"] = (ActivityCategory.Diagnostics, "Lead static review interrupted"),
        ["LeadReviewCancelled"] = (ActivityCategory.Diagnostics, "Lead static review cancelled by owner"),
        ["QaReviewAdmitted"] = (ActivityCategory.Engineering, "Independent static QA admitted"),
        ["QaReceivedEngineerInspectionEvidence"] = (ActivityCategory.Team, "QA received recorded inspection evidence"),
        ["QaFileReviewed"] = (ActivityCategory.Engineering, "Static file review saved; not tested"),
        ["QaAtlasInspected"] = (ActivityCategory.Engineering, "QA Code Atlas inspection recorded"),
        ["QaReviewCompleted"] = (ActivityCategory.Engineering, "Static QA completed; no tests executed"),
        ["QaReviewFailed"] = (ActivityCategory.Diagnostics, "Static QA stopped safely"),
        ["QaReviewInterrupted"] = (ActivityCategory.Diagnostics, "Static QA interrupted"),
        ["QaReviewCancelled"] = (ActivityCategory.Diagnostics, "Static QA cancelled by owner"),
        ["RepairRunAdmitted"] = (ActivityCategory.Team, "Owner-authorized repair admitted"),
        ["RepairGenerated"] = (ActivityCategory.Engineering, "Repair source generated; not tested"),
        ["RepairQaRunning"] = (ActivityCategory.Team, "Independent static QA of repair started"),
        ["RepairQaReviewed"] = (ActivityCategory.Engineering, "Repair statically reviewed; not tested"),
        ["RepairFailed"] = (ActivityCategory.Diagnostics, "Repair stopped safely"),
        ["RepairInterrupted"] = (ActivityCategory.Diagnostics, "Repair interrupted"),
        ["ClarificationRequested"] = (ActivityCategory.Team, "Clarification requested"),
        ["ClarificationProvided"] = (ActivityCategory.Team, "Clarification proposed"),
        ["Recommendation"] = (ActivityCategory.Team, "Agent recommendation recorded"),
        ["BlockerRaised"] = (ActivityCategory.Diagnostics, "Agent blocker reported"),
        ["ReviewRequested"] = (ActivityCategory.Team, "Agent requested review"),
        ["FindingRaised"] = (ActivityCategory.Team, "Agent proposed a finding"),
        ["FindingChallenged"] = (ActivityCategory.Team, "Agent challenged a finding"),
        ["IssueDecisionRecorded"] = (ActivityCategory.Team, "Technical Lead recorded issue classification; no execution authorized"),
        ["WorkPlanRevised"] = (ActivityCategory.Team, "Technical Lead revised operational work schedule within approved scope"),
        ["CollaborationStarted"] = (ActivityCategory.Team, "Owner admitted delegated engineering coordination"),
        ["CollaborationResumed"] = (ActivityCategory.Team, "Owner resumed exact interrupted collaboration checkpoint"),
        ["SourceSmokeAdmitted"] = (ActivityCategory.Engineering, "Owner admitted exact container-only smoke scope"),
        ["SourceSmokeRecorded"] = (ActivityCategory.Engineering, "Smoke evidence saved; not functional verification"),
        ["SourceSmokeInterrupted"] = (ActivityCategory.Diagnostics, "Smoke evidence interrupted; no pass assumed"),
        ["CollaborationDecisionRecorded"] = (ActivityCategory.Team, "Technical Lead selected an evidence-bound next action"),
        ["CollaborationStopped"] = (ActivityCategory.Engineering, "Coordination session ended; inspect recorded outcome"),
        ["RootCauseInvestigationAdmitted"] = (ActivityCategory.Team, "Technical Lead investigating recurring findings across saved files"),
        ["RootCauseInvestigationRecorded"] = (ActivityCategory.Team, "Root cause proposal recorded; independent review required"),
        ["RootCauseInvestigationStopped"] = (ActivityCategory.Diagnostics, "Root cause investigation stopped; source unchanged"),
        ["RootCauseReviewAdmitted"] = (ActivityCategory.Team, "Lead Software Engineer independently assessing root cause proposal"),
        ["RootCauseReviewRecorded"] = (ActivityCategory.Team, "Independent root cause assessment recorded; no repair admitted"),
        ["RootCauseReviewStopped"] = (ActivityCategory.Diagnostics, "Independent root cause review stopped; source unchanged"),
        ["RootCauseRefinementAdmitted"] = (ActivityCategory.Team, "Technical Lead responding to independent root cause critique"),
        ["RootCauseRefinementProposed"] = (ActivityCategory.Team, "Revised root cause proposal recorded; source unchanged"),
        ["RootCauseRefinementReviewed"] = (ActivityCategory.Team, "Independent assessment of revised diagnosis recorded"),
        ["RootCauseRefinementStopped"] = (ActivityCategory.Diagnostics, "Bounded root cause refinement stopped; source unchanged"),
        ["BehavioralCriterionReviewed"] = (ActivityCategory.Engineering, "Independent behavioral criterion coverage assessed; not tested"),
        ["BoundedGenerationAdmitted"] = (ActivityCategory.Engineering, "Bounded source-only generation admitted"),
        ["BoundedSourceDiagnosticRecorded"] = (ActivityCategory.Engineering, "Exact source diagnostic recorded; not behaviorally tested"),
        ["BehavioralMappingApproved"] = (ActivityCategory.Engineering, "Owner approved exact typed behavioral mapping; not tested"),
        ["BehavioralMappingCriterionBound"] = (ActivityCategory.Engineering, "Exact static criterion match bound to owner mapping"),
        ["NativeQualificationSuccessorApproved"] = (ActivityCategory.Engineering, "Owner approved exact pre-launch successor review; not execution"),
        ["NativeQualificationExecutionAuthorized"] = (ActivityCategory.Engineering, "Owner authorized exact qualification-only attempt; not production execution"),
        ["NativeQualificationClaimRehearsed"] = (ActivityCategory.Engineering, "Qualification claim rehearsed; no execution authorized"),
        ["BehavioralCoverageSealed"] = (ActivityCategory.Engineering, "Exact behavioral coverage evidence sealed; not tested"),
        ["BehavioralDiscrepancyResolved"] = (ActivityCategory.Engineering, "Owner accepted exact static evidence despite QA disagreement; not tested"),
        ["BehavioralMappingRevoked"] = (ActivityCategory.Engineering, "Owner revoked typed behavioral mapping"),
        ["BehavioralReviewRevoked"] = (ActivityCategory.Engineering, "Owner revoked behavioral contract review"),
        ["IssueStaticRecheckRecorded"] = (ActivityCategory.Engineering, "Independent finding recheck recorded; no functional tests executed"),
        ["RepairRequested"] = (ActivityCategory.Team, "Repair requested; no write authorization"),
        ["RepairFindingClassified"] = (ActivityCategory.Team, "Owner classified a repair finding; no write authorization"),
        ["RepairStrategyChanged"] = (ActivityCategory.Team, "Repair changed to an alternate strategy within its approved scope; no write authorization"),
        ["RepairEscalated"] = (ActivityCategory.Diagnostics, "Repair stopped without progress and escalated to the owner"),
        ["RepairRecoveryRefused"] = (ActivityCategory.Diagnostics, "Repair recovery was refused after a completed review or recheck; the owner must act"),
        ["CompletionRequested"] = (ActivityCategory.Team, "Agent requested completion assessment"),
        ["CoordinationArtifactCommitted"] = (ActivityCategory.Engineering, "Coordinated proposal saved with exact accepted local response; awaiting owner decision"),
        ["JobQueued"] = (ActivityCategory.System, "Background job queued"),
        ["JobAdmitted"] = (ActivityCategory.System, "Background job admitted"),
        ["JobRunning"] = (ActivityCategory.System, "Background job running"),
        ["JobSucceeded"] = (ActivityCategory.System, "Background job succeeded"),
        ["JobFailed"] = (ActivityCategory.System, "Background job failed"),
        ["JobInterrupted"] = (ActivityCategory.System, "Background job interrupted by a restart"),
        ["JobCancelled"] = (ActivityCategory.System, "Background job cancelled"),
    };

    public static IReadOnlyCollection<string> All => Kinds.Keys;

    /// <summary>Kinds that record one agent handing work to another (the v1 "agent handoffs" view).</summary>
    public static IReadOnlyList<string> HandoffKinds { get; } =
        ["SpecificationHandoff", "ArchitectureProposalSaved", "PlanProposed", "PlanApproved", "TaskAssignment"];

    public static bool IsKnown(string kind) => Kinds.ContainsKey(kind);

    public static ActivityCategory CategoryOf(string kind) =>
        Kinds.TryGetValue(kind, out var entry) ? entry.Category : throw new DomainException(ErrorCode.InvalidInput);

    public static string LabelOf(string kind) =>
        Kinds.TryGetValue(kind, out var entry) ? entry.Label : throw new DomainException(ErrorCode.InvalidInput);
}
