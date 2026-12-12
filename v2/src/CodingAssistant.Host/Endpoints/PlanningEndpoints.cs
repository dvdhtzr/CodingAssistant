using CodingAssistant.Application.Planning;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>
/// Runtime profiles, architecture decisions and implementation plans (v1 Phase 2 and 3 planning
/// endpoints). Everything here is planning only: no profile is executable and no approval is
/// execution consent.
/// </summary>
public static class PlanningEndpoints
{
    public sealed record DecisionListView(int SchemaVersion, IReadOnlyList<DecisionView> Decisions);

    public sealed record PlanReadView(int SchemaVersion, PlanView? Plan, IReadOnlyList<PlanView> History, ReadinessView Architecture);

    public sealed record RuntimeProfilesView(int SchemaVersion, bool RegistryExecutionAvailable, IReadOnlyList<RuntimeProfileDescriptor> Profiles);

    public sealed record DecisionView(int SchemaVersion, string ProjectId, string Topic, int Revision, int SpecificationVersion,
        string SpecificationSha256, string RecommendedOptionId, string Rationale, IReadOnlyList<ArchitectureOption> Options,
        string ProposalSha256, string Status, string? SelectedOptionId, DateTimeOffset ProposedUtc, DateTimeOffset? ReviewedUtc,
        bool SpecificationCurrent, string EffectiveStatus)
    {
        public static DecisionView From(PlanningState state, ArchitectureDecision d)
        {
            var current = state.IsCurrent(d);
            return new(ArchitectureDecision.SchemaVersion, d.ProjectId.Value, d.Topic, d.Revision, d.SpecificationVersion,
                d.SpecificationSha256, d.RecommendedOptionId, d.Rationale, d.Options, d.ProposalSha256, d.Status.ToString(),
                d.SelectedOptionId, d.ProposedUtc, d.ReviewedUtc, current, current ? d.Status.ToString() : "STALE_SPECIFICATION");
        }
    }

    public sealed record PlanView(string ProjectId, int Revision, int SpecificationVersion, string SpecificationSha256,
        string ArchitectureSha256, string Model, ImplementationOutline Outline, string PlanSha256, string Status,
        DateTimeOffset CreatedUtc, DateTimeOffset? ApprovedUtc, bool Current, string EffectiveStatus)
    {
        public static PlanView From(PlanningState state, ImplementationPlan p)
        {
            var current = state.IsCurrent(p);
            return new(p.ProjectId.Value, p.Revision, p.SpecificationVersion, p.SpecificationSha256, p.ArchitectureSha256,
                p.Model, p.Outline, p.PlanSha256, p.Status.ToString(), p.CreatedUtc, p.ApprovedUtc, current,
                current ? p.Status.ToString() : "STALE_APPROVALS");
        }
    }

    public sealed record ReadinessView(string Status, bool ReadyForSourceGeneration, string? ArchitectureSha256,
        IReadOnlyList<string> BlockingTopics, IReadOnlyList<ArchitectureChoice> ApprovedChoices)
    {
        public static ReadinessView From(ArchitectureBinding binding) =>
            new(binding.Status.ToString(), binding.Ready, binding.Sha256, binding.BlockingTopics, binding.ApprovedChoices);
    }

    public static RouteGroupBuilder MapPlanningEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/runtime-profiles", () => Results.Ok(new RuntimeProfilesView(RuntimeProfiles.SchemaVersion, false, RuntimeProfiles.List())))
            .WithName("V9RuntimeProfiles").Produces<RuntimeProfilesView>();

        api.MapGet("/runtime-profiles/{id}", (string id) =>
            RuntimeProfiles.Find(id) is { } profile ? Results.Ok(profile) : Results.NotFound());

        api.MapGet("/projects/{projectId}/architecture-readiness", async (string projectId, PlanningService planning,
            CancellationToken cancellation) =>
            Results.Ok(ReadinessView.From((await planning.ReadAsync(ProjectId.Parse(projectId), cancellation)).Architecture)))
            .WithName("V9ArchitectureReadiness").Produces<ReadinessView>();

        api.MapGet("/projects/{projectId}/architecture-decisions", async (string projectId, PlanningService planning,
            CancellationToken cancellation) =>
        {
            var state = await planning.ReadAsync(ProjectId.Parse(projectId), cancellation);
            return Results.Ok(new DecisionListView(ArchitectureDecision.SchemaVersion,
                [.. state.LatestDecisions.Select(d => DecisionView.From(state, d))]));
        }).WithName("V9ArchitectureDecisions").Produces<DecisionListView>();

        api.MapGet("/projects/{projectId}/architecture-decisions/{topic}/history", async (string projectId, string topic,
            PlanningService planning, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            if (!ArchitectureDecision.IsTopicId(topic))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            var state = await planning.ReadAsync(id, cancellation);
            return Results.Ok(new DecisionListView(ArchitectureDecision.SchemaVersion,
                [.. state.History(topic).Select(d => DecisionView.From(state, d))]));
        }).WithName("V9ArchitectureHistory").Produces<DecisionListView>();

        api.MapPost("/projects/{projectId}/architecture-decisions/recommend", async (string projectId,
            RecommendArchitectureRequest request, PlanningService planning, CancellationToken cancellation) =>
            await Created(await planning.RecommendAsync(ProjectId.Parse(projectId), request, cancellation), planning, cancellation))
            .WithName("V9RecommendArchitecture").Produces<DecisionView>(StatusCodes.Status201Created);

        api.MapPost("/projects/{projectId}/architecture-decisions", async (string projectId,
            ProposeArchitectureRequest request, PlanningService planning, CancellationToken cancellation) =>
            await Created(await planning.ProposeAsync(ProjectId.Parse(projectId), request, cancellation), planning, cancellation))
            .WithName("V9ProposeArchitecture").Produces<DecisionView>(StatusCodes.Status201Created);

        api.MapPost("/projects/{projectId}/architecture-decisions/{topic}/review", async (string projectId, string topic,
            ReviewArchitectureRequest request, PlanningService planning, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            var decision = await planning.ReviewAsync(id, topic, request, cancellation);
            return Results.Ok(DecisionView.From(await planning.ReadAsync(id, cancellation), decision));
        }).WithName("V9ReviewArchitecture").Produces<DecisionView>();

        return api.MapPlanEndpoints();
    }

    private static RouteGroupBuilder MapPlanEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/projects/{projectId}/implementation-plan", async (string projectId, PlanningService planning,
            CancellationToken cancellation) =>
        {
            var state = await planning.ReadAsync(ProjectId.Parse(projectId), cancellation);
            return Results.Ok(new PlanReadView(ImplementationPlan.SchemaVersion,
                state.LatestPlan is { } latest ? PlanView.From(state, latest) : null,
                [.. state.Plans.Select(p => PlanView.From(state, p))], ReadinessView.From(state.Architecture)));
        }).WithName("V9ImplementationPlan").Produces<PlanReadView>();

        api.MapPost("/projects/{projectId}/implementation-plan/generate", async (string projectId, GeneratePlanRequest request,
            PlanningService planning, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            var plan = await planning.GeneratePlanAsync(id, request, cancellation);
            return Results.Created($"/api/projects/{projectId}/implementation-plan",
                PlanView.From(await planning.ReadAsync(id, cancellation), plan));
        }).WithName("V9GeneratePlan").Produces<PlanView>(StatusCodes.Status201Created);

        api.MapPost("/projects/{projectId}/implementation-plan/approve", async (string projectId, ApprovePlanRequest request,
            PlanningService planning, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            var plan = await planning.ApprovePlanAsync(id, request, cancellation);
            return Results.Ok(PlanView.From(await planning.ReadAsync(id, cancellation), plan));
        }).WithName("V9ApprovePlan").Produces<PlanView>();

        return api;
    }

    private static async Task<IResult> Created(ArchitectureDecision decision, PlanningService planning,
        CancellationToken cancellation) =>
        Results.Created($"/api/projects/{decision.ProjectId.Value}/architecture-decisions/{decision.Topic}/history",
            DecisionView.From(await planning.ReadAsync(decision.ProjectId, cancellation), decision));
}
