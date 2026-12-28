using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.KnowledgeWorkflows;
using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Owner-authenticated, explicitly admitted local project knowledge. No arbitrary file or URL access.</summary>
public static class KnowledgeEndpoints
{
    public sealed record SourceRequest(string SourceId, int ExpectedVersion, string? PreviousApprovalSha256,
        string Title, string Text, string Model, string? ModelDigest, string? Confirmation, KnowledgeProvenance? Provenance = null);
    public sealed record SourcePreview(KnowledgeSourcePreview Preview, string ModelDigest);
    public sealed record IndexRequest(string SourceId, int Version, string ApprovalSha256, string RequestId,
        string? Confirmation);
    public sealed record RevokeRequest(string SourceId, int Version, string ApprovalSha256, string? Confirmation);
    public sealed record V9KnowledgeConfirmation(string Confirmation);
    public sealed record V9CurationEvidence(long Sequence, string EventSha256, string Kind, string Actor,
        string? SourceSha256, string? ReferenceType, string? ReferenceId, DateTimeOffset CreatedUtc);
    public sealed record EvaluationPairPlanBody(string PlanId, string CorpusSha256, int CorpusRevision,
        string ModelDigest, string Task, int CharacterBudget, IReadOnlyList<string> CaseIds);
    public sealed record EvaluationPairApprovalBody(string? Confirmation);

    public static RouteGroupBuilder MapKnowledgeEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/knowledge/evaluation-corpus", () => Results.Ok(KnowledgeEvaluationCorpusCatalog.Manifest()))
            .WithName("V9KnowledgeEvaluationCorpusManifest").Produces<KnowledgeEvaluationCorpusManifest>();
        api.MapGet("/knowledge/evaluations/{reportId}", async (string reportId,
            IKnowledgeEvaluationStore reports, CancellationToken cancellation) =>
        {
            var report = await reports.FindAsync(reportId, cancellation);
            return report is null ? Results.NotFound() : Results.Ok(report);
        })
            .WithName("V9KnowledgeEvaluationReport").Produces<KnowledgeEvaluationReport>();
        api.MapPost("/knowledge/evaluation-plans/draft", async (EvaluationPairPlanBody body,
            IKnowledgeEvaluationPairPlanStore plans, CancellationToken cancellation) =>
        {
            var plan = new KnowledgeEvaluationPairPlan(body.PlanId, body.CorpusSha256, body.CorpusRevision,
                body.ModelDigest, body.Task, body.CharacterBudget, body.CaseIds);
            return Results.Ok(await plans.SaveDraftAsync(plan, cancellation));
        })
            .WithName("V9KnowledgeEvaluationPairPlanDraft").Produces<KnowledgeEvaluationPairPlanSnapshot>();
        api.MapPost("/knowledge/evaluation-plans/{planId}/approve", async (string planId,
            EvaluationPairApprovalBody body, IKnowledgeEvaluationPairPlanStore plans, TimeProvider clock,
            CancellationToken cancellation) => Results.Ok(await plans.ApproveAsync(planId, body.Confirmation,
                clock.GetUtcNow(), cancellation)))
            .WithName("V9KnowledgeEvaluationPairPlanApprove").Produces<KnowledgeEvaluationPairPlanSnapshot>();
        api.MapGet("/knowledge/evaluation-plans/{planId}", async (string planId,
            IKnowledgeEvaluationPairPlanStore plans, CancellationToken cancellation) =>
        {
            var snapshot = await plans.FindAsync(planId, cancellation);
            return snapshot is null ? Results.NotFound() : Results.Ok(snapshot);
        })
            .WithName("V9KnowledgeEvaluationPairPlanReadback").Produces<KnowledgeEvaluationPairPlanSnapshot>();
        api.MapGet("/knowledge/evaluation-plans/{planId}/readiness", async (string planId,
            IKnowledgeEvaluationPairPlanStore plans, CancellationToken cancellation) =>
        {
            var snapshot = await plans.FindAsync(planId, cancellation);
            if (snapshot is null)
                return Results.NotFound();
            return Results.Ok(KnowledgeEvaluationTrialReadiness.Assess(snapshot.Plan, snapshot.State == "Approved"));
        })
            .WithName("V9KnowledgeEvaluationPairPlanReadiness").Produces<KnowledgeEvaluationTrialReadiness>();

        var group = api.MapGroup("/projects/{projectId}/knowledge");
        MapSources(group);
        MapIndex(group);
        MapArchitecture(group);
        MapPlanning(group);
        group.MapKnowledgeJobEndpoints();
        group.MapDocumentationEndpoints();
        return api;
    }

    private static void MapSources(RouteGroupBuilder group)
    {
        group.MapGet("/sources", async (string projectId, IKnowledgeSourceStore sources, CancellationToken cancellation) =>
            Results.Ok(await sources.ListAsync(ProjectId.Parse(projectId), cancellation)))
            .WithName("V9KnowledgeSources").Produces<IReadOnlyList<KnowledgeSourceSummary>>();

        group.MapGet("/curation/evidence", async (string projectId, long sequence, ProjectService projects,
            IActivityReader activity, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            _ = await projects.GetAsync(id, cancellation);
            if (sequence <= 0)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            var rows = await activity.ReadAfterAsync(id, sequence - 1, 1, null, cancellation);
            var row = rows.SingleOrDefault();
            if (row is null || row.Sequence != sequence || row.ProjectId != id ||
                row.Origin != ActivityOrigin.HostObservation || !Sha256Hex.IsValid(row.SourceSha256))
            {
                throw new DomainException(ErrorCode.NotFound);
            }

            return Results.Ok(new V9CurationEvidence(row.Sequence, KnowledgeCuration.EvidenceDigest(row),
                row.Kind, row.Actor.ToString(), row.SourceSha256, row.ReferenceType, row.ReferenceId, row.CreatedUtc));
        })
            .WithName("V9KnowledgeCurationEvidence").Produces<V9CurationEvidence>();

        group.MapPost("/sources/preview", async (string projectId, SourceRequest request, ProjectService projects,
            IModelCatalog models, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            _ = await projects.GetAsync(id, cancellation);
            var digest = await RequireInstalledAsync(models, request.Model, cancellation);
            var draft = Draft(id, request, digest);
            return Results.Ok(new SourcePreview(KnowledgeSourceApproval.Preview(draft), digest));
        })
            .WithName("V9KnowledgeSourcePreview").Produces<SourcePreview>();

        group.MapPost("/sources/approve", async (string projectId, SourceRequest request, IKnowledgeSourceStore sources,
            IModelCatalog models, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            var digest = await RequireInstalledAsync(models, request.Model, cancellation);
            if (digest != request.ModelDigest)
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            return Results.Ok(await sources.ApproveAsync(Draft(id, request, digest), request.Confirmation, cancellation));
        })
            .WithName("V9KnowledgeApproveSource").Produces<KnowledgeSourceSummary>();

        group.MapPost("/sources/revoke-preview", async (string projectId, RevokeRequest request,
            IKnowledgeSourceStore sources, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            _ = await sources.RequireCurrentAsync(id, request.SourceId, request.Version, request.ApprovalSha256, cancellation);
            return Results.Ok(new V9KnowledgeConfirmation(KnowledgeSourceApproval.RevocationConfirmation(id, request.SourceId,
                request.Version, request.ApprovalSha256)));
        })
            .WithName("V9KnowledgeRevokePreview").Produces<V9KnowledgeConfirmation>();

        group.MapPost("/sources/revoke", async (string projectId, RevokeRequest request,
            IKnowledgeSourceStore sources, CancellationToken cancellation) =>
        {
            await sources.RevokeAsync(ProjectId.Parse(projectId), request.SourceId, request.Version,
                request.ApprovalSha256, request.Confirmation, cancellation);
            return Results.NoContent();
        })
            .WithName("V9KnowledgeRevokeSource").Produces(StatusCodes.Status204NoContent);
    }

    private static void MapIndex(RouteGroupBuilder group)
    {
        group.MapPost("/index/preview", async (string projectId, IndexRequest request,
            IKnowledgeSourceStore sources, CancellationToken cancellation) =>
        {
            var source = await sources.RequireCurrentAsync(ProjectId.Parse(projectId), request.SourceId, request.Version,
                request.ApprovalSha256, cancellation);
            if (source.IndexState != KnowledgeIndexState.None)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            return Results.Ok(new V9KnowledgeConfirmation(KnowledgeIndexProtocol.Confirmation(source, request.RequestId)));
        })
            .WithName("V9KnowledgeIndexPreview").Produces<V9KnowledgeConfirmation>();

        group.MapPost("/index", async (string projectId, IndexRequest request, KnowledgeIndexService indexing,
            CancellationToken cancellation) =>
        {
            await indexing.IndexAsync(new KnowledgeIndexRequest(ProjectId.Parse(projectId), request.SourceId, request.Version,
                request.ApprovalSha256, request.RequestId, request.Confirmation), cancellation);
            return Results.NoContent();
        })
            .WithName("V9KnowledgeIndex").Produces(StatusCodes.Status204NoContent);

        group.MapPost("/search/preview", async (string projectId, KnowledgeSearchRequest request,
            KnowledgeRetrievalService retrieval, CancellationToken cancellation) =>
            Results.Ok(await retrieval.PreviewAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9KnowledgeSearchPreview").Produces<KnowledgeSearchPreview>();

        group.MapPost("/search", async (string projectId, KnowledgeSearchRequest request,
            KnowledgeRetrievalService retrieval, CancellationToken cancellation) =>
            Results.Ok(await retrieval.SearchAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9KnowledgeSearch").Produces<KnowledgeSearchResult>();
    }

    private static void MapArchitecture(RouteGroupBuilder group)
    {
        group.MapPost("/architecture/preview", async (string projectId, KnowledgeArchitectureRequest request,
            KnowledgeArchitectureService architecture, CancellationToken cancellation) =>
            Results.Ok(await architecture.PreviewAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9KnowledgeArchitecturePreview").Produces<KnowledgeArchitecturePreview>();

        group.MapPost("/architecture/recommend", async (string projectId, KnowledgeArchitectureRequest request,
            KnowledgeArchitectureService architecture, PlanningService planning, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            var decision = await architecture.RecommendAsync(id, request, cancellation);
            return Results.Ok(PlanningEndpoints.DecisionView.From(await planning.ReadAsync(id, cancellation), decision));
        })
            .WithName("V9KnowledgeRecommend").Produces<PlanningEndpoints.DecisionView>();

        group.MapGet("/architecture/usage/{proposalSha256}", async (string projectId, string proposalSha256,
            IKnowledgeRetrievalStore retrieval, ProjectService projects, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            _ = await projects.GetAsync(id, cancellation);
            var rows = await retrieval.ReadUsageAsync(id, proposalSha256, cancellation);
            return Results.Ok(rows.Select(ActivityEndpoints.ActivityEventView.From));
        })
            .WithName("V9KnowledgeUsage").Produces<IEnumerable<ActivityEndpoints.ActivityEventView>>();
    }

    private static void MapPlanning(RouteGroupBuilder group)
    {
        group.MapPost("/requirements/preview", async (string projectId, KnowledgeRequirementsRequest request,
            KnowledgePlanningService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewRequirementsAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9KnowledgeRequirementsPreview").Produces<RoleWorkKnowledgePreview>();

        group.MapPost("/requirements/draft", async (string projectId, KnowledgeRequirementsRequest request,
            KnowledgePlanningService service, CancellationToken cancellation) =>
            Results.Ok(DiscoveryEndpoints.InterviewView.From(await service.DraftAsync(ProjectId.Parse(projectId), request, cancellation))))
            .WithName("V9KnowledgeDraft").Produces<DiscoveryEndpoints.InterviewView>();

        group.MapPost("/plan/preview", async (string projectId, KnowledgePlanRequest request,
            KnowledgePlanningService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewPlanAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9KnowledgePlanPreview").Produces<RoleWorkKnowledgePreview>();

        group.MapPost("/plan/generate", async (string projectId, KnowledgePlanRequest request,
            KnowledgePlanningService service, PlanningService planning, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            var plan = await service.PlanAsync(id, request, cancellation);
            return Results.Ok(PlanningEndpoints.PlanView.From(await planning.ReadAsync(id, cancellation), plan));
        })
            .WithName("V9KnowledgePlan").Produces<PlanningEndpoints.PlanView>();
    }

    private static KnowledgeSourceDraft Draft(ProjectId projectId, SourceRequest request, string digest) =>
        new(projectId, request.SourceId, request.ExpectedVersion, request.PreviousApprovalSha256,
            request.Title, request.Text, request.Model, digest, request.Provenance);

    private static async Task<string> RequireInstalledAsync(IModelCatalog models, string model, CancellationToken cancellation)
    {
        _ = ModelName.Require(model);
        var digest = await models.DigestAsync(model, cancellation);
        return Sha256Hex.IsValid(digest) ? digest! : throw new DomainException(ErrorCode.LocalModelUnavailable);
    }
}
