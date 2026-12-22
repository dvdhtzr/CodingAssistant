using CodingAssistant.Application.CoordinationWorkflows;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Owner-authenticated, project-scoped source preparation. The browser
/// submits exact decisions; no endpoint dispatches a successor or resumes a job.</summary>
public static class CoordinationEndpoints
{
    public sealed record CoordinationPreviewRequest(string Phase, int DurationMinutes);
    public sealed record CoordinationDecisionRequest(string Phase, string GrantId, int Revision, string BindingSha256, string Confirmation);
    public sealed record CoordinationSourcePreviewRequest(string GrantId, int Revision, string BindingSha256);

    public sealed record CoordinationModelPinView(string Role, string Name, string Digest);
    public sealed record CoordinationOperationReadView(string Id, string JobId, string Operation, string State, string? StopReason,
        string? ResultSha256, string? JobState, int? Attempt, string? JobBindingSha256,
        bool DurableSuccessPair, bool ReceiptPresent);
    public sealed record CoordinationGrantReadView(string ProjectId, string GrantId, int Revision, string Phase, string BindingSha256,
        string State, string? StopReason, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc,
        CoordinationBaseline Baseline, string[] AllowedOperations, CoordinationModelPinView[] Models,
        CoordinationOperationReadView[] Operations, bool MayReplay, bool ExecutionEnabled, bool SourceWriteAuthorized);
    public sealed record CoordinationStatusView(string ProjectId, CoordinationGrantReadView? Planning, CoordinationGrantReadView? Source,
        bool ExecutionEnabled);
    public sealed record CoordinationSourcePreviewView(string ProjectId, string GrantId, int Revision, string BindingSha256,
        int PlanRevision, string PlanSha256, string AdmissionSha256, string Confirmation);
    public sealed record CoordinationSourceAdmissionView(string ProjectId, string GrantId, string RunId, string JobId, bool Created,
        bool ExecutionEnabled);

    public static RouteGroupBuilder MapCoordinationEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/projects/{projectId}/coordination");
        group.MapGet("", async (string projectId, ProjectService projects, CoordinationPlanningService planning,
            CoordinationSourceLifecycleService source, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            _ = await projects.GetAsync(project, cancellation);
            var p = await planning.ReadAsync(project, cancellation);
            var s = await source.ReadAsync(project, cancellation);
            return Results.Ok(new CoordinationStatusView(project.Value,
                p is null ? null : View(await source.ReconcileAsync(project, CoordinationPhase.Planning, p.Binding.GrantId, cancellation)),
                s is null ? null : View(await source.ReconcileAsync(project, CoordinationPhase.SourceAndReview, s.Binding.GrantId, cancellation)),
                false));
        }).WithName("EF4CoordinationStatus").Produces<CoordinationStatusView>();

        group.MapPost("/preview", async (string projectId, CoordinationPreviewRequest request, CoordinationPlanningService planning,
            CoordinationSourceLifecycleService source, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            var phase = Phase(request.Phase);
            var preview = phase == CoordinationPhase.Planning
                ? await planning.PreviewAsync(project, request.DurationMinutes, cancellation)
                : await source.PreviewAsync(project, request.DurationMinutes, cancellation);
            return Results.Ok(View(await source.ReconcileAsync(project, phase, preview.Binding.GrantId, cancellation)));
        }).WithName("EF4CoordinationPreview").Produces<CoordinationGrantReadView>();

        group.MapPost("/approve", async (string projectId, CoordinationDecisionRequest request, CoordinationPlanningService planning,
            CoordinationSourceLifecycleService source, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            var phase = Phase(request.Phase);
            var decision = Decision(request);
            if (phase == CoordinationPhase.Planning)
            {
                _ = await planning.ApproveAsync(project, decision, cancellation);
            }
            else
            {
                _ = await source.ApproveAsync(project, decision, cancellation);
            }

            return Results.Ok(View(await source.ReconcileAsync(project, phase, decision.GrantId, cancellation)));
        }).WithName("EF4CoordinationApprove").Produces<CoordinationGrantReadView>();

        group.MapPost("/revoke", async (string projectId, CoordinationDecisionRequest request, CoordinationPlanningService planning,
            CoordinationSourceLifecycleService source, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            var phase = Phase(request.Phase);
            var decision = Decision(request);
            if (phase == CoordinationPhase.Planning)
            {
                await planning.RevokeAsync(project, decision, cancellation);
            }
            else
            {
                await source.RevokeAsync(project, decision, cancellation);
            }

            return Results.Ok(View(await source.ReconcileAsync(project, phase, decision.GrantId, cancellation)));
        }).WithName("EF4CoordinationRevoke").Produces<CoordinationGrantReadView>();

        // Reconciliation is read-only and may inspect a retained terminal grant.
        group.MapGet("/grants/{grantId}", async (string projectId, string grantId, string phase,
            CoordinationSourceLifecycleService source, CancellationToken cancellation) =>
            Results.Ok(View(await source.ReconcileAsync(ProjectId.Parse(projectId), Phase(phase),
                HexId.Require(grantId), cancellation))))
            .WithName("EF4CoordinationReconcile").Produces<CoordinationGrantReadView>();

        group.MapPost("/source-preview", async (string projectId, CoordinationSourcePreviewRequest request,
            CoordinationSourceLifecycleService source, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            var preview = await source.PreviewSourceAsync(project, HexId.Require(request.GrantId), request.Revision,
                Sha256Hex.Parse(request.BindingSha256).Value, cancellation);
            var plan = preview.Binding.Baseline.Plan ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
            return Results.Ok(new CoordinationSourcePreviewView(project.Value, preview.Binding.GrantId, preview.Binding.Revision,
                preview.Binding.Digest(), plan.Revision, plan.Sha256, preview.AdmissionSha256, preview.Confirmation));
        }).WithName("EF4SourcePreview").Produces<CoordinationSourcePreviewView>();

        group.MapPost("/source-confirm", async (string projectId, CoordinationSourceDecision request,
            CoordinationSourceLifecycleService source, CancellationToken cancellation) =>
        {
            var project = ProjectId.Parse(projectId);
            _ = HexId.Require(request.GrantId);
            _ = Sha256Hex.Parse(request.GrantSha256);
            _ = Sha256Hex.Parse(request.PlanSha256);
            var result = await source.ConfirmSourceAsync(project, request, cancellation);
            return Results.Ok(new CoordinationSourceAdmissionView(project.Value, request.GrantId, result.RunId, result.JobId.Value,
                result.Created, false));
        }).WithName("EF4SourceConfirm").Produces<CoordinationSourceAdmissionView>();

        return api;
    }

    private static CoordinationPhase Phase(string phase) => phase switch
    {
        "Planning" => CoordinationPhase.Planning,
        "SourceAndReview" => CoordinationPhase.SourceAndReview,
        _ => throw new DomainException(ErrorCode.InvalidInput),
    };

    private static CoordinationGrantDecision Decision(CoordinationDecisionRequest request) =>
        new(HexId.Require(request.GrantId), request.Revision, Sha256Hex.Parse(request.BindingSha256).Value, request.Confirmation);

    private static CoordinationGrantReadView View(CoordinationReconciliation result)
    {
        var grant = result.Grant;
        var binding = grant.Binding;
        return new(binding.ProjectId, binding.GrantId, binding.Revision, binding.Phase.ToString(), grant.BindingSha256,
            grant.State.ToString(), grant.StopReason?.ToString(), binding.CreatedUtc, binding.ExpiresUtc, binding.Baseline,
            binding.Operations.Select(o => o.ToString()).ToArray(),
            binding.Models.Select(m => new CoordinationModelPinView(m.Role.ToString(), m.Name, m.Digest)).ToArray(),
            result.Entries.Select(e => new CoordinationOperationReadView(e.Intent.Id, e.Intent.JobId, e.Intent.Operation.ToString(),
                e.Intent.State.ToString(), e.Intent.StopReason?.ToString(), e.Intent.ResultSha256, e.JobState, e.Attempt,
                e.JobBindingSha256, e.DurableSuccessPair, e.ReceiptPresent)).ToArray(),
            result.MayReplay, result.ExecutionEnabled, result.SourceWriteAuthorized);
    }
}
