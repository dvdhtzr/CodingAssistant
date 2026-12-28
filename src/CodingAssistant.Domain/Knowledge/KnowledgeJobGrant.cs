using System.Text;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

public sealed record KnowledgeJobSourcePin(string SourceId, int Version, string ApprovalSha256, string IndexSha256);

/// <summary>Exact owner-selected knowledge scope for one ordinary source-only job.
/// Does not authorize source generation, independent review, repair, tools or execution by itself.</summary>
public sealed record KnowledgeJobGrant(string ProjectId, string RequestId, AgentRole Role, string WorkSha256,
    string Model, string ModelDigest, string EmbeddingModel, string EmbeddingDigest, string Query,
    IReadOnlyList<KnowledgeJobSourcePin> Sources, string TargetDigest, string? FrameworkTargetDigest = null)
{
    public const int MaximumQueryCharacters = 2000;
    public const int MaximumSources = 16;

    [JsonIgnore]
    public KnowledgePurpose Purpose => Role switch
    {
        AgentRole.SoftwareEngineer => KnowledgePurpose.Implementation,
        AgentRole.LeadSoftwareEngineer => KnowledgePurpose.IndependentLeadReview,
        AgentRole.QaEngineer => KnowledgePurpose.IndependentQaReview,
        _ => throw new DomainException(ErrorCode.AgentCapabilityDenied),
    };

    public string Digest()
    {
        _ = Primitives.ProjectId.Parse(ProjectId);
        _ = HexId.Require(RequestId);
        _ = Sha256Hex.Parse(WorkSha256);
        _ = ModelName.Require(Model);
        _ = Sha256Hex.Parse(ModelDigest);
        _ = ModelName.Require(EmbeddingModel);
        _ = Sha256Hex.Parse(EmbeddingDigest);
        _ = Sha256Hex.Parse(TargetDigest);
        if (FrameworkTargetDigest is not null)
        {
            _ = Sha256Hex.Parse(FrameworkTargetDigest);
        }
        var purpose = Purpose;
        if (string.IsNullOrWhiteSpace(Query) || Query.Length > MaximumQueryCharacters ||
            Sources is null || Sources.Count is < 1 or > MaximumSources ||
            Sources.Any(s => s is null || !HexId.IsValid(s.SourceId) || s.Version < 1 ||
                !Sha256Hex.IsValid(s.ApprovalSha256) || !Sha256Hex.IsValid(s.IndexSha256)) ||
            !Sources.Select(s => s.SourceId).SequenceEqual(Sources.Select(s => s.SourceId)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        try
        {
            _ = new UTF8Encoding(false, true).GetByteCount(Query);
        }
        catch (EncoderFallbackException)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-role-knowledge-job-v1",
            ProjectId,
            RequestId,
            Role,
            purpose,
            WorkSha256,
            Model,
            ModelDigest,
            EmbeddingModel,
            EmbeddingDigest,
            TargetDigest,
            FrameworkTargetDigest,
            querySha256 = Sha256Hex.Of(Query).Value,
            Sources,
        }).Value;
    }

    public void RequireTarget(CodingAssistant.Domain.Projects.Project project)
    {
        if (project.LanguageTargetDigest is null || project.LanguageTargetDigest != TargetDigest ||
            project.FrameworkTargetDigest != FrameworkTargetDigest)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    public string Confirmation() => "APPROVE ROLE KNOWLEDGE JOB " + Digest();

    public void RequireBinding(ProjectId projectId, AgentRole role, string workSha256, string model,
        string modelDigest, string? confirmation)
    {
        if (ProjectId != projectId.Value || Role != role || WorkSha256 != workSha256 ||
            Model != model || ModelDigest != modelDigest || confirmation != Confirmation())
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }

    public void RequireSources(ProjectId projectId, IReadOnlyList<KnowledgeSourceVersion> sources, DateTimeOffset now)
    {
        _ = Digest();
        if (ProjectId != projectId.Value || sources.Count != Sources.Count ||
            sources.Select(s => s.SourceId).Distinct(StringComparer.Ordinal).Count() != sources.Count)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        foreach (var pin in Sources)
        {
            var source = sources.SingleOrDefault(s => s.SourceId == pin.SourceId);
            if (source is null || source.ProjectId != projectId || source.Version != pin.Version ||
                source.IndexState != KnowledgeIndexState.Published || source.IndexSha256 != pin.IndexSha256 ||
                source.Model != EmbeddingModel || source.ModelDigest != EmbeddingDigest)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            source.RequireCurrent(pin.ApprovalSha256);
            KnowledgeCuration.RequireUse(source.ProvenanceJson, Role, Purpose, now);
        }
    }
}
