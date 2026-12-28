using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Knowledge;

/// <summary>Canonical host identities for one task or independent review file within an admitted job.</summary>
public static class KnowledgeJobWorkIdentity
{
    public static string EngineeringTask(KnowledgeJobGrant grant, EngineeringRunState state, JobId jobId, string workItemId)
    {
        state.RequireBinding();
        if (grant.Role != AgentRole.SoftwareEngineer || grant.ProjectId != state.Run.ProjectId.Value ||
            grant.Model != state.Run.Model || state.Run.JobId != jobId || state.Run.Status != EngineeringRunStatus.Running ||
            !state.Tasks.Any(t => t.WorkItemId == workItemId && t.Status == EngineeringTaskStatus.Running))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-engineering-task-v1",
            grantSha256 = grant.Digest(),
            jobId = jobId.Value,
            runId = state.Run.Id,
            state.Run.PlanRevision,
            state.Run.PlanSha256,
            state.Run.SpecificationSha256,
            state.Run.ArchitectureSha256,
            workItemId,
            sourceSha256 = state.SourceFingerprint(),
        }).Value;
    }

    public static string ReviewFile(KnowledgeJobGrant grant, LeadReviewRun review, EngineeringRunState source,
        EngineeringSourceFile file, bool historical = false)
    {
        source.RequireBinding();
        if (grant.Role is not (AgentRole.LeadSoftwareEngineer or AgentRole.QaEngineer) ||
            grant.ProjectId != review.ProjectId.Value || source.Run.ProjectId != review.ProjectId ||
            review.RunId != source.Run.Id || grant.Model != review.Model || grant.ModelDigest != review.ModelDigest ||
            review.State != (historical ? LeadReviewState.Reviewed : LeadReviewState.Running) || source.SourceFingerprint() != review.SourceSha256 ||
            !source.Sources.Any(f => f.Path == file.Path && f.Sha256 == file.Sha256))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-review-file-v1",
            grantSha256 = grant.Digest(),
            jobId = review.Id.Value,
            review.BindingSha256,
            review.RunId,
            review.PlanSha256,
            review.LineageSha256,
            review.SourceSha256,
            source.Run.SpecificationSha256,
            source.Run.ArchitectureSha256,
            sourceStatus = source.Run.Status,
            file.Path,
            fileSha256 = file.Sha256,
        }).Value;
    }

    public static void RequireContext(KnowledgeJobGrant grant, RoleKnowledgeContext context, string workSha256,
        string referenceId, string sourceSha256)
    {
        if (context.ProjectId.Value != grant.ProjectId || context.Scope.Role != grant.Role ||
            context.Scope.Purpose != grant.Purpose || context.Scope.WorkSha256 != workSha256 ||
            context.Scope.Model != grant.Model || context.Scope.ModelDigest != grant.ModelDigest ||
            context.ReferenceId != referenceId || context.CanonicalSourceSha256 != sourceSha256 ||
            context.TargetDigest != grant.TargetDigest || context.FrameworkTargetDigest != grant.FrameworkTargetDigest ||
            context.Request.Query != grant.Query || context.Search.Model != grant.EmbeddingModel ||
            context.Search.ModelDigest != grant.EmbeddingDigest ||
            !context.Request.Sources.OrderBy(s => s.SourceId, StringComparer.Ordinal)
                .SequenceEqual(KnowledgeJobPreparation.Selections(grant)) ||
            context.Search.Citations.Any(c => !grant.Sources.Any(s => s.SourceId == c.SourceId &&
                s.Version == c.Version && s.ApprovalSha256 == c.ApprovalSha256 && s.IndexSha256 == c.IndexSha256)))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        _ = context.Digest();
    }
}
