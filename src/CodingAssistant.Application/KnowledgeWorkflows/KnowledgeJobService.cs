using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.KnowledgeWorkflows;

/// <summary>Owner preview and admission of knowledge-assisted variants of existing ordinary jobs.
/// The original work admission is required independently of the additional knowledge confirmation.</summary>
public sealed class KnowledgeJobService(IEngineeringKnowledgeStore engineering, IReviewKnowledgeStore reviews,
    IEngineeringStore engineeringRead, ILeadReviewStore reviewRead, KnowledgeJobPreparation knowledge,
    RoleModelService roles, ModelDefaults defaults, IModelCatalog catalog, JobRunner jobs, TimeProvider clock,
    IEngineerProtocolAdmission? protocolAdmission = null)
{
    public async Task<KnowledgeJobPreview> PreviewEngineeringAsync(ProjectId projectId,
        KnowledgeEngineeringRequest request, CancellationToken cancellation)
    {
        var (preview, _) = await PrepareEngineeringAsync(projectId, request, cancellation);
        return preview;
    }

    public async Task<EngineeringRunState> StartEngineeringAsync(ProjectId projectId,
        KnowledgeEngineeringRequest request, CancellationToken cancellation)
    {
        var (preview, work) = await PrepareEngineeringAsync(projectId, request, cancellation);
        if (request.Knowledge.Confirmation != preview.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var run = await engineering.AdmitAsync(projectId, work, preview.Grant, request.Knowledge.Confirmation,
            clock.GetUtcNow(), cancellation);
        var jobId = run.Run.JobId ?? throw new DomainException(ErrorCode.InvalidState);
        await jobs.SchedulePersistedAsync(jobId, CancellationToken.None);
        return await engineeringRead.LoadAsync(projectId, run.Run.Id, cancellation);
    }

    public async Task<KnowledgeJobPreview> PreviewReviewAsync(ProjectId projectId, AgentRole role,
        KnowledgeReviewRequest request, CancellationToken cancellation)
    {
        var (preview, _) = await PrepareReviewAsync(projectId, role, request, cancellation);
        return preview;
    }

    public async Task<LeadReviewView> StartLeadAsync(ProjectId projectId, KnowledgeReviewRequest request,
        CancellationToken cancellation)
    {
        var id = await StartReviewAsync(projectId, AgentRole.LeadSoftwareEngineer, request, cancellation);
        return await reviewRead.GetAsync(projectId, id, cancellation);
    }

    public async Task<QaReviewView> StartQaAsync(ProjectId projectId, KnowledgeReviewRequest request,
        CancellationToken cancellation)
    {
        var id = await StartReviewAsync(projectId, AgentRole.QaEngineer, request, cancellation);
        return await reviewRead.GetQaAsync(projectId, id, cancellation);
    }

    private async Task<JobId> StartReviewAsync(ProjectId projectId, AgentRole role, KnowledgeReviewRequest request,
        CancellationToken cancellation)
    {
        var (preview, work) = await PrepareReviewAsync(projectId, role, request, cancellation);
        if (request.Knowledge.Confirmation != preview.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        var review = await reviews.AdmitAsync(projectId, work, role, preview.Grant, request.Knowledge.Confirmation,
            clock.GetUtcNow(), cancellation);
        await jobs.SchedulePersistedAsync(review.Id, CancellationToken.None);
        return review.Id;
    }

    private async Task<(KnowledgeJobPreview Preview, KnowledgeEngineeringWork Work)> PrepareEngineeringAsync(
        ProjectId projectId, KnowledgeEngineeringRequest request, CancellationToken cancellation)
    {
        var work = await engineering.PreviewAsync(projectId, request.PlanRevision, request.PlanSha256, cancellation);
        var model = await roles.InstalledAsync(projectId, AgentRole.SoftwareEngineer, cancellation);
        // Do not silently downgrade or extend a separately qualified native protocol.
        if (protocolAdmission is not null && await protocolAdmission.SelectAsync(model, cancellation) is not null)
        {
            throw new DomainException(ErrorCode.AgentCapabilityDenied);
        }

        var digest = await DigestAsync(model, cancellation);
        return (await knowledge.PreviewAsync(projectId, AgentRole.SoftwareEngineer, work.Digest(projectId), model,
            digest, request.Knowledge, cancellation), work);
    }

    private async Task<(KnowledgeJobPreview Preview, LeadReviewBinding Work)> PrepareReviewAsync(ProjectId projectId,
        AgentRole role, KnowledgeReviewRequest request, CancellationToken cancellation)
    {
        var model = ModelName.Require(role switch
        {
            AgentRole.LeadSoftwareEngineer => defaults.Reviewer,
            AgentRole.QaEngineer => defaults.Qa,
            _ => throw new DomainException(ErrorCode.AgentCapabilityDenied),
        });
        var digest = await DigestAsync(model, cancellation);
        var work = await reviews.PreviewAsync(projectId, request.RunId, request.SourceSha256, model, digest, cancellation);
        return (await knowledge.PreviewAsync(projectId, role, work.Digest(role), model, digest, request.Knowledge,
            cancellation), work);
    }

    private async Task<string> DigestAsync(string model, CancellationToken cancellation)
    {
        var digest = await catalog.DigestAsync(model, cancellation);
        return Sha256Hex.IsValid(digest) ? digest! : throw new DomainException(ErrorCode.LocalModelUnavailable);
    }
}
