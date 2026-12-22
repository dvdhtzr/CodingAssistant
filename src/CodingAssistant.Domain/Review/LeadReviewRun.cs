using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Review;

public enum LeadReviewState
{
    Running,
    Reviewed,
    Failed,
    Interrupted,
    Cancelled,
}

/// <summary>Exact coordination predecessor; never an owner approval or a review result.</summary>
public sealed record CoordinatedReviewOrigin(string GrantId, int GrantRevision, string GrantSha256,
    string SourceIntentId, string SourceJobId, string SourceResultSha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LeadIntentId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LeadJobId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LeadResultSha256 = null)
{
    [JsonIgnore]
    public string PredecessorSha256 => LeadResultSha256 ?? SourceResultSha256;

    public bool MatchesRole(AgentRole role) => role switch
    {
        AgentRole.LeadSoftwareEngineer => LeadIntentId is null && LeadJobId is null && LeadResultSha256 is null,
        AgentRole.QaEngineer => HexId.IsValid(LeadIntentId) && HexId.IsValid(LeadJobId) && Sha256Hex.IsValid(LeadResultSha256),
        _ => false,
    };
}

public sealed record LeadReviewBinding(string RunId, string PlanSha256, string SpecificationSha256,
    string ArchitectureSha256, string SourceSha256, string LineageSha256, string Model, string ModelDigest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DelegatedReviewOrigin? DelegatedOrigin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LineageChildReviewOrigin? LineageOrigin = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] KnowledgeJobGrant? KnowledgeGrant = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CoordinatedReviewOrigin? CoordinationOrigin = null)
{
    // Preserve the already-persisted Lead binding hash. QA is a distinct role-bound namespace.
    public string Digest(AgentRole role = AgentRole.LeadSoftwareEngineer) => role switch
    {
        AgentRole.LeadSoftwareEngineer => CanonicalJson.Hash(this).Value,
        AgentRole.QaEngineer => CanonicalJson.Hash(new { role = role.ToString(), binding = this }).Value,
        _ => throw new DomainException(ErrorCode.InvalidAgentRole),
    };
}

public interface ISourceReviewFile
{
    string Path { get; }

    string SourceSha256 { get; }

    string LeaseId { get; }

    string ResponseSha256 { get; }
}

public sealed record LeadReviewFile(string Path, string SourceSha256, string LeaseId, string ResponseSha256,
    LeadFileAssessment Assessment) : ISourceReviewFile;

public sealed record QaReviewFile(string Path, string SourceSha256, string LeaseId, string ResponseSha256,
    QaFileAssessment Assessment) : ISourceReviewFile;

/// <summary>Shared independent review ledger (historical table name). The durable job kind distinguishes Lead and QA.</summary>
public sealed class LeadReviewRun
{
    private LeadReviewRun()
    {
        RunId = Model = ModelDigest = SourceSha256 = PlanSha256 = LineageSha256 = BindingSha256 = "";
    }

    public JobId Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string RunId { get; private set; }

    public string Model { get; private set; }

    public string ModelDigest { get; private set; }

    public string SourceSha256 { get; private set; }

    public string PlanSha256 { get; private set; }

    public string LineageSha256 { get; private set; }

    public string BindingSha256 { get; private set; }

    public LeadReviewState State { get; private set; }

    public string? ReportsJson { get; private set; }

    public string? ReportsSha256 { get; private set; }

    public string? ErrorCode { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public static LeadReviewRun Admit(Job job, LeadReviewBinding binding, DateTimeOffset now,
        AgentRole role = AgentRole.LeadSoftwareEngineer)
    {
        if (job.ProjectId is not { } project || job.State != JobState.Queued || job.Kind != SourceReviewRoles.JobKind(role) ||
            job.BindingSha256 != binding.Digest(role) ||
            !HexId.IsValid(binding.RunId) || !ModelName.IsValidLocal(binding.Model) ||
            new[] { binding.SourceSha256, binding.LineageSha256, binding.PlanSha256, binding.SpecificationSha256,
                binding.ArchitectureSha256, binding.ModelDigest }.Any(hash => !Sha256Hex.IsValid(hash)))
        {
            throw new DomainException(Domain.ErrorCode.InvalidInput);
        }

        return new LeadReviewRun
        {
            Id = job.Id,
            ProjectId = project,
            RunId = binding.RunId,
            Model = binding.Model,
            ModelDigest = binding.ModelDigest,
            SourceSha256 = binding.SourceSha256,
            PlanSha256 = binding.PlanSha256,
            LineageSha256 = binding.LineageSha256,
            BindingSha256 = binding.Digest(role),
            State = LeadReviewState.Running,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
    }

    public bool Matches(LeadReviewBinding binding, AgentRole role = AgentRole.LeadSoftwareEngineer) =>
        BindingSha256 == binding.Digest(role) && RunId == binding.RunId && Model == binding.Model &&
        ModelDigest == binding.ModelDigest && SourceSha256 == binding.SourceSha256 &&
        LineageSha256 == binding.LineageSha256 && PlanSha256 == binding.PlanSha256;

    public void Complete(IReadOnlyList<LeadReviewFile> reports, IReadOnlyList<EngineeringSourceFile> files, DateTimeOffset now) =>
        CompleteCore(reports, files, now, (report, file) => _ = LeadReviewContract.Parse(JsonSerializer.Serialize(new
        {
            report.Assessment.Disposition,
            report.Assessment.Summary,
            report.Assessment.Findings,
        }), file));

    public void CompleteQa(IReadOnlyList<QaReviewFile> reports, EngineeringRunState source, DateTimeOffset now)
    {
        var files = source.Sources;
        CompleteCore(reports, files, now, (report, file) => _ = QaReviewContract.Parse(
            QaReviewContract.WireJson(report.Assessment), source.Planning.LatestPlan!, file,
            QaReviewContract.Companions(source.Planning.Architecture, file, files),
            // Unproven evidence was left out when the answer was accepted, so none may reach the saved report.
            evidenceLeftOut: _ => throw new DomainException(Domain.ErrorCode.InvalidInput)));
    }

    private void CompleteCore<T>(IReadOnlyList<T> reports, IReadOnlyList<EngineeringSourceFile> files, DateTimeOffset now,
        Action<T, EngineeringSourceFile> validate) where T : ISourceReviewFile
    {
        if (State != LeadReviewState.Running || reports.Count != files.Count ||
            reports.Count is < 1 or > EngineeringLimits.MaxDistinctFiles ||
            reports.Select(r => r.Path).Distinct(StringComparer.Ordinal).Count() != reports.Count ||
            reports.Select(r => r.LeaseId).Distinct(StringComparer.Ordinal).Count() != reports.Count ||
            SourceFingerprints.Of(files) != SourceSha256)
        {
            throw new DomainException(Domain.ErrorCode.InvalidState);
        }

        foreach (var report in reports)
        {
            var file = files.SingleOrDefault(f => f.Path == report.Path && f.Sha256 == report.SourceSha256)
                ?? throw new DomainException(Domain.ErrorCode.InvalidInput);
            if (!HexId.IsValid(report.LeaseId) || !Sha256Hex.IsValid(report.ResponseSha256))
            {
                throw new DomainException(Domain.ErrorCode.InvalidInput);
            }

            validate(report, file);
        }

        var json = JsonSerializer.Serialize(reports);
        if (json.Length > 800000)
        {
            throw new DomainException(Domain.ErrorCode.InvalidInput);
        }

        ReportsJson = json;
        ReportsSha256 = Sha256Hex.Of(json).Value;
        State = LeadReviewState.Reviewed;
        UpdatedUtc = now;
    }

    public IReadOnlyList<LeadReviewFile> Reports() => ReadReports<LeadReviewFile>();

    public IReadOnlyList<QaReviewFile> QaReports() => ReadReports<QaReviewFile>();

    private IReadOnlyList<T> ReadReports<T>() where T : ISourceReviewFile
    {
        if (State != LeadReviewState.Reviewed)
        {
            return [];
        }

        if (ReportsJson is null || ReportsJson.Length > 800000 || ReportsSha256 != Sha256Hex.Of(ReportsJson).Value)
        {
            throw new DomainException(Domain.ErrorCode.InvalidState);
        }

        return JsonSerializer.Deserialize<T[]>(ReportsJson) ??
            throw new DomainException(Domain.ErrorCode.InvalidState);
    }

    public bool Stop(LeadReviewState state, ErrorCode? error, DateTimeOffset now)
    {
        if (state is not (LeadReviewState.Failed or LeadReviewState.Interrupted or LeadReviewState.Cancelled))
        {
            throw new DomainException(Domain.ErrorCode.InvalidState);
        }

        if (State != LeadReviewState.Running)
        {
            return false;
        }

        State = state;
        ErrorCode = error?.Code;
        UpdatedUtc = now;
        return true;
    }
}
