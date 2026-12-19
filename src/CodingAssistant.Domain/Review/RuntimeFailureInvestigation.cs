using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

/// <summary>Runtime observations are not source-review findings, model replies or repair authority.
/// The trusted host must reconstruct execution and cleanup receipts before projecting them here.</summary>
public sealed record RuntimeFailedCriterion(string CriterionId, string CaseName, string Observation,
    string Requirement);

public sealed record RuntimeFailureInvestigation(string Version, string ProjectId, string RunId,
    string SourceSha256, string LineageSha256, string PlanSha256, string ArchiveSha256,
    string EvaluatorSha256, string AttemptId, string ExecutionPlanSha256, string AuthorizationReceiptSha256,
    string ResponseSha256, string CleanupReceiptSha256, string JournalSha256,
    IReadOnlyList<RuntimeFailedCriterion> FailedCriteria, IReadOnlyList<string> AllowedPaths,
    int MaximumCorrectiveChildren)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
    public bool RepairAuthorized => false;
    public bool ExecutionEnabled => false;
    public bool Verified => false;

    // An actual runtime failure is a requirement-level observation, not a guessed
    // file/line defect. Existing Lead review + delegated TL triage must supply the
    // genuine source findings and classification before lineage authorization.
    public static RuntimeFailureInvestigation Prepare(NativeEvaluationIdentity identity,
        string attemptId, string executionPlanSha256, string authorizationReceiptSha256, string responseSha256,
        string cleanupReceiptSha256, string journalSha256, JsonElement cases,
        IReadOnlyList<EngineeringSourceFile> source)
    {
        identity.RequireValid();
        _ = HexId.Require(attemptId);
        if (!new[] { executionPlanSha256, authorizationReceiptSha256, responseSha256, cleanupReceiptSha256,
                journalSha256 }.All(Sha256Hex.IsValid) ||
            source.Count == 0 || source.Any(file => Sha256Hex.Of(file.Content).Value != file.Sha256) ||
            SourceFingerprints.Of(source) != identity.SourceFingerprint ||
            source.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != source.Count ||
            source.Any(file => file.Path is not ("app.js" or "index.html" or "styles.css")) ||
            !source.Any(file => file.Path == "app.js") || !source.Any(file => file.Path == "index.html") ||
            cases.ValueKind != JsonValueKind.Object)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        _ = CanonicalJson.Canonicalize(cases);
        var catalog = new (string Id, string Name, string Requirement)[]
        {
            ("arithmetic:1", "mouse_2_plus_3_equals_5", "From 0, click 2, Add, 3 and Equals; display 5."),
            ("arithmetic:2", "keyboard_12_5_divided_by_2", "From 0, type 12.5/2 and Enter; display 6.25."),
            ("arithmetic:3", "decimal_0_1_plus_0_2", "Type 0.1+0.2 and Enter; display 0.3."),
            ("arithmetic:4", "backspace_and_divide_by_zero", "Backspace removes one digit; Clear resets display; 9/0 reports Cannot divide by zero; 6/2 displays 3."),
            ("history:1", "back_and_history_recall", "Clear preserves Back recall; History lists two calculations and the exact earlier entry recalls 10."),
            ("history:2", "history_survives_page_reload", "The exact 2 + 3 = 5 entry survives reload and recalls 5."),
            ("history:3", "history_survives_browser_restart", "The exact entry survives a new browser process using the same private profile and recalls 5."),
        };
        if (!cases.EnumerateObject().Select(item => item.Name).ToHashSet(StringComparer.Ordinal)
                .SetEquals(catalog.Select(item => item.Name)) ||
            cases.EnumerateObject().Any(item => item.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var failures = catalog.Where(item => !cases.GetProperty(item.Name).GetBoolean())
            .Select(item => new RuntimeFailedCriterion(item.Id, item.Name, "Failed", item.Requirement)).ToArray();
        if (failures.Length == 0)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return new("runtime-failure-investigation-v1", identity.ProjectId, identity.RunId,
            identity.SourceFingerprint, identity.LineageSha256, identity.PlanSha256, identity.ArchiveSha256,
            identity.EvaluatorSha256, attemptId, executionPlanSha256, authorizationReceiptSha256, responseSha256,
            cleanupReceiptSha256, journalSha256, failures, source.Select(file => file.Path).Order(StringComparer.Ordinal).ToArray(), 2);
    }

    public string InvestigationPolicy => "Investigate every failed runtime criterion against the exact retained source. " +
        "Identify actual file, excerpt, causal path and remediation; distinguish hypotheses from observations. " +
        "Use independent LeadSoftwareEngineer source review, delegated TechnicalLead triage and an exact classified proposal. " +
        "Do not invent evaluator diagnostics, change the frozen contract, hard-code test answers or substitute a new application. " +
        "A separately approved existing lineage grant permits at most two source-only corrective children. " +
        "Independent static recheck is not runtime verification; each child needs fresh coverage and separate runtime consent.";

    public IReadOnlyList<AgentRole> InvestigationRoles => [AgentRole.LeadSoftwareEngineer, AgentRole.TechnicalLead];
    public AgentRole RepairRole => AgentRole.SoftwareEngineer;
}
