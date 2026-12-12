using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Planning;
using CodingAssistant.Application.Skills;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Skills;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Product discovery, the agent roster, skills and handoffs (v1 interview and skill endpoints).</summary>
public static class DiscoveryEndpoints
{
    public sealed record RosterAgentView(string Role, string Title, string Goal, string Backstory, string WorkingStyle,
        IReadOnlyList<string> AllowedSkillScopes, bool CanExecuteCode);

    public sealed record RosterView(string Engine, IReadOnlyList<RosterAgentView> Agents);

    public sealed record HandoffsView(IReadOnlyList<HandoffView> Handoffs);

    public sealed record ChoiceView(string Kind, IReadOnlyList<string> Options);

    public sealed record MessageView(int Sequence, string Role, string Content, DateTimeOffset CreatedUtc, ChoiceView? Choice);

    public sealed record SpecificationView(int Version, string Model, string Content, string Sha256, string Status,
        DateTimeOffset CreatedUtc, DateTimeOffset? ApprovedUtc);

    public sealed record InterviewView(string ProjectId, string? Model, int LastSequence, bool ReadyForSpecification,
        bool NextTurnIsFinalAnswer, IReadOnlyList<MessageView> Messages, SpecificationView? Specification)
    {
        public static InterviewView From(Interview interview) =>
            new(interview.ProjectId.Value, interview.Session?.Model, interview.LastSequence,
                interview.Session?.ReadyForSpecification ?? false, interview.NextTurnIsFinalAnswer,
                [.. interview.Messages.Select(m => new MessageView(m.Sequence, m.Speaker == InterviewSpeaker.Owner ? "owner" : "assistant",
                    m.Content, m.CreatedUtc, m.Choice is { } c
                        ? new ChoiceView(c.Kind == ChoiceKind.Single ? "single" : "multiple", c.Options)
                        : null))],
                interview.LatestSpecification is { } s
                    ? new SpecificationView(s.Version, s.Model, s.Content, s.Sha256, s.Status.ToString(), s.CreatedUtc, s.ApprovedUtc)
                    : null);
    }

    public sealed record HandoffView(long Sequence, string Kind, string Label, string From, string? To, string? ReferenceId,
        long? ReferenceSequence, string? Model, bool Current, DateTimeOffset CreatedUtc);

    public static RouteGroupBuilder MapDiscoveryEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/agents/roster", () => Results.Ok(new RosterView("Microsoft Agent Framework",
            [.. AgentRoster.All.Select(a => new RosterAgentView(a.Role.ToString(), a.Title, a.Goal,
                a.Backstory, a.WorkingStyle, a.AllowedSkillScopes, a.CanExecuteCode))])))
            .WithName("V9AgentRoster").Produces<RosterView>();

        api.MapGet("/projects/{projectId}/interview", async (string projectId, DiscoveryService discovery,
            CancellationToken cancellation) =>
            Results.Ok(InterviewView.From(await discovery.ReadAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9Interview").Produces<InterviewView>();

        api.MapPost("/projects/{projectId}/interview/turns", async (string projectId, InterviewTurnRequest request,
            DiscoveryService discovery, CancellationToken cancellation) =>
            Results.Ok(InterviewView.From(await discovery.TurnAsync(ProjectId.Parse(projectId), request, cancellation))))
            .WithName("V9InterviewTurn").Produces<InterviewView>();

        api.MapPost("/projects/{projectId}/interview/specifications", async (string projectId,
            DraftSpecificationRequest request, DiscoveryService discovery, CancellationToken cancellation) =>
            Results.Ok(InterviewView.From(await discovery.DraftAsync(ProjectId.Parse(projectId), request, cancellation))))
            .WithName("V9DraftSpecification").Produces<InterviewView>();

        api.MapPost("/projects/{projectId}/interview/approval", async (string projectId,
            ApproveSpecificationRequest request, DiscoveryService discovery, CancellationToken cancellation) =>
            Results.Ok(InterviewView.From(await discovery.ApproveAsync(ProjectId.Parse(projectId), request, cancellation))))
            .WithName("V9ApproveSpecification").Produces<InterviewView>();

        api.MapGet("/projects/{projectId}/handoffs", async (string projectId, PlanningService planning,
            IActivityReader activity, CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            var current = CurrentHandoffs(await planning.ReadAsync(id, cancellation));
            var events = await activity.ReadKindsAsync(id, ActivityCatalog.HandoffKinds, 500, cancellation);
            return Results.Ok(new HandoffsView([.. events.Select(e => new HandoffView(e.Sequence, e.Kind, e.Label,
                e.Actor.ToString(), e.ToActor?.ToString(), e.ReferenceId, e.ReferenceSequence, e.Model,
                current.Contains((e.Kind, e.ReferenceId)), e.CreatedUtc))]));
        }).WithName("V9Handoffs").Produces<HandoffsView>();

        return api.MapSkillEndpoints();
    }

    /// <summary>The handoffs whose subject is still in force: the approved specification, current proposals and plan.</summary>
    private static HashSet<(string Kind, string? ReferenceId)> CurrentHandoffs(PlanningState state)
    {
        var current = new HashSet<(string, string?)>();
        if (state.Specification is { Status: SpecificationStatus.Approved } approved)
        {
            current.Add(("SpecificationHandoff", approved.Sha256));
        }

        foreach (var decision in state.LatestDecisions.Where(d => state.IsCurrent(d) && d.Status != ArchitectureDecisionStatus.Superseded))
        {
            current.Add(("ArchitectureProposalSaved", decision.ProposalSha256));
        }

        if (state.LatestPlan is { } plan && state.IsCurrent(plan))
        {
            current.Add(("PlanProposed", plan.PlanSha256));
            if (plan.Status == ImplementationPlanStatus.Approved)
            {
                current.Add(("PlanApproved", plan.PlanSha256));
            }
        }

        return current;
    }

    private static RouteGroupBuilder MapSkillEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/agents/skills", () => Results.Ok(new { skills = SkillCatalog.All.Select(SkillView) }));

        api.MapGet("/projects/{projectId}/skill-reviews", async (string projectId, SkillService skills,
            CancellationToken cancellation) =>
            Results.Ok(new { skills = (await skills.ReviewsAsync(ProjectId.Parse(projectId), cancellation)).Select(ReviewView) }));

        api.MapPost("/projects/{projectId}/skill-reviews/{name}", async (string projectId, string name,
            SkillReviewRequest request, SkillService skills, CancellationToken cancellation) =>
            Results.Ok(ReviewView(await skills.ReviewAsync(ProjectId.Parse(projectId), name, request, cancellation))));

        api.MapGet("/projects/{projectId}/skill-uses", async (string projectId, SkillService skills,
            CancellationToken cancellation) =>
            Results.Ok(new
            {
                uses = (await skills.UsesAsync(ProjectId.Parse(projectId), cancellation)).Select(u => new
                {
                    u.RequestId,
                    u.SkillName,
                    role = u.Role.ToString(),
                    u.ReviewRevision,
                    u.ReviewSha256,
                    u.ContentSha256,
                    u.Operation,
                    u.ContextSha256,
                    u.Model,
                    status = u.Status.ToString(),
                    u.CreatedUtc,
                    u.FinishedUtc,
                }),
            }));

        return api;
    }

    private static object SkillView(SkillCatalogEntry skill) => new
    {
        skill.Name,
        skill.Description,
        skill.Version,
        skill.SourceUrl,
        skill.SourceCommit,
        skill.ContentSha256,
        skill.License,
        skill.Compatibility,
        role = skill.Role.ToString(),
        skill.Scope,
        skill.MaximumBytes,
        skill.RequiredToolCategories,
        skill.Instructions,
        skill.SkillFileSha256,
        skill.References,
    };

    private static object ReviewView(ProjectSkillReview review) => new
    {
        skill = SkillView(review.Skill),
        review.ReviewSha256,
        review.Revision,
        status = review.Status.ToString(),
        review.ApprovedForLocalInstructionReview,
        active = false,
        history = review.History.Select(h => new
        {
            h.Revision,
            h.SkillName,
            role = h.Role.ToString(),
            h.Version,
            h.ContentSha256,
            h.License,
            h.ReviewSha256,
            decision = h.Decision.ToString(),
            h.LocalUseConfirmed,
            h.CreatedUtc,
        }),
    };
}
