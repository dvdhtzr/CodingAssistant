using System.Text.Json.Serialization;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

/// <summary>
/// Everything one owner-authorized repair is bound to, persisted as the durable job payload. Its canonical SHA-256 is
/// the job's binding hash, so any later change to the proposal, triage, reviewed evidence, parent source, approved
/// planning, authorized paths or model makes the stored repair non-authoritative.
/// </summary>
public sealed record RepairCycleBinding(string ProjectId, string ProposalId, string ProposalSha256, string TriageSha256,
    int TriageRevision, string ReviewId, string ReviewReportsSha256, string ReviewBindingSha256, string Origin,
    string ParentRunId, string ParentSourceSha256, string ParentLineageSha256, string ChildRunId, string PlanSha256,
    string SpecificationSha256, string ArchitectureSha256, string[] AuthorizedPaths, string Model, string ModelDigest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DelegatedRepairOrigin? DelegatedOrigin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StagedProtocol = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StagedRepairSuccessor? Successor = null)
{
    /// <summary>The exact work identity of this repair's inference; a task identity can never collide with it.</summary>
    public static string WorkItemIdFor(string proposalId) => EngineeringRunState.RepairWorkPrefix + proposalId;

    public string Digest() => CanonicalJson.Hash(this).Value;
}

/// <summary>Exact durable owner grant and accepted decision that admitted a delegated repair.</summary>
public sealed record DelegatedRepairOrigin(string GrantId, string GrantSha256, string SessionId, int SessionRevision,
    string DecisionId, string AdmissionSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LineageRepairOrigin? Lineage = null);

public sealed record LineageRepairOrigin(string AuthoritySha256, int Admission);

/// <summary>One new authorization tied to a terminal, zero-write ordinary repair; never a replay grant.</summary>
public sealed record StagedRepairSuccessor(string FailedCycleId, string FailedChildRunId, string FailedBindingSha256,
    string FailedEvidenceSha256)
{
    public string Digest() => CanonicalJson.Hash(new { protocol = "staged-repair-successor-v1", evidence = this }).Value;

    public string Confirmation() => "AUTHORIZE STAGED REPAIR SUCCESSOR " + Digest();
}

/// <summary>Payload of the durable repair job.</summary>
public sealed record RepairCycleJob(RepairCycleBinding Binding);
