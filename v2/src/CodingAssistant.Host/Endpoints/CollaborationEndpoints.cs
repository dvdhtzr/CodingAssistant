using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>Owner-only session lifecycle and read-only agent inbox/outbox. There is no HTTP publication route.</summary>
public static class CollaborationEndpoints
{
    public sealed record CollaborationLatestView(CollaborationView? Session);

    public sealed record AgentCommunicationView(long Sequence, string? SessionId, int SessionRevision, int Depth,
        DateTimeOffset? CreatedUtc, string? LeaseId, string MessageId, string ProjectId, string RunId, string WorkItemId,
        long AssignmentSequence, string FromAgent, string ToAgent, string Kind, string Summary, long? ReplyTo,
        long? EvidenceSequence, string? IssueId, string? ArchitectureChoiceSha256, string PlanSha256, string SourceSha256,
        int PolicyRevision, string PolicySha256, bool AuthorityGranted);

    public sealed record AgentCommunicationsView(IReadOnlyList<AgentCommunicationView> Messages);

    public static RouteGroupBuilder MapCollaborationEndpoints(this RouteGroupBuilder api)
    {
        const string root = "/projects/{projectId}/collaboration";

        api.MapGet(root + "/preview", async (string projectId, string runId, CollaborationService service,
            CancellationToken cancellation) => Results.Ok(await service.PreviewAsync(ProjectId.Parse(projectId), runId, cancellation)))
            .WithName("V9CollaborationPreview").Produces<CollaborationPreview>();

        api.MapPost(root, async (string projectId, StartCollaborationRequest request, CollaborationService service,
            CancellationToken cancellation) => Results.Ok(await service.AdmitAsync(ProjectId.Parse(projectId), request, cancellation)))
            .WithName("V9StartCollaboration").Produces<CollaborationView>();

        api.MapGet(root + "/latest", async (string projectId, CollaborationService service, CancellationToken cancellation) =>
            Results.Ok(new CollaborationLatestView(await service.LatestAsync(ProjectId.Parse(projectId), cancellation))))
            .WithName("V9LatestCollaboration").Produces<CollaborationLatestView>();

        api.MapGet(root + "/{sessionId}", async (string projectId, string sessionId, CollaborationService service,
            CancellationToken cancellation) => Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), sessionId, cancellation)))
            .WithName("V9Collaboration").Produces<CollaborationView>();

        api.MapPost(root + "/{sessionId}/cancel", async (string projectId, string sessionId, ChangeCollaborationRequest request,
            CollaborationService service, CancellationToken cancellation) =>
            Results.Ok(await service.CancelAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)))
            .WithName("V9CancelCollaboration").Produces<CollaborationView>();

        api.MapPost(root + "/{sessionId}/resume", async (string projectId, string sessionId, ChangeCollaborationRequest request,
            CollaborationService service, CancellationToken cancellation) =>
            Results.Ok(await service.ResumeAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)))
            .WithName("V9ResumeCollaboration").Produces<CollaborationView>();

        api.MapPost(root + "/{sessionId}/decisions", async (string projectId, string sessionId, StartCollaborationDecisionRequest request,
            CollaborationDecisionService service, CancellationToken cancellation) =>
            Results.Ok(await service.StartAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)));

        api.MapGet(root + "/{sessionId}/decisions", async (string projectId, string sessionId,
            CollaborationDecisionService service, CancellationToken cancellation) =>
            Results.Ok(new { decisions = await service.ListAsync(ProjectId.Parse(projectId), sessionId, cancellation) }));

        api.MapGet(root + "/{sessionId}/reviews", async (string projectId, string sessionId,
            DelegatedReviewService service, CancellationToken cancellation) =>
            Results.Ok(new { reviews = await service.ListAsync(ProjectId.Parse(projectId), sessionId, cancellation) }));

        api.MapPost(root + "/{sessionId}/decisions/{decisionId}/review", async (string projectId, string sessionId,
            string decisionId, DelegatedReviewService service, CancellationToken cancellation) =>
            Results.Ok(await service.DispatchAsync(ProjectId.Parse(projectId), sessionId, decisionId, cancellation)));

        api.MapPost(root + "/{sessionId}/repair-grants/preview", async (string projectId, string sessionId,
            PreviewRepairGrantRequest request, DelegatedRepairService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)));

        api.MapPost(root + "/{sessionId}/repair-grants", async (string projectId, string sessionId,
            ApproveRepairGrantRequest request, DelegatedRepairService service, CancellationToken cancellation) =>
            Results.Ok(await service.ApproveAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)));

        api.MapGet(root + "/{sessionId}/repair-grants", async (string projectId, string sessionId,
            DelegatedRepairService service, CancellationToken cancellation) =>
            Results.Ok(new { grants = await service.ListAsync(ProjectId.Parse(projectId), sessionId, cancellation) }));

        api.MapPost(root + "/{sessionId}/repair-grants/{grantId}/revoke", async (string projectId, string sessionId,
            string grantId, ChangeCollaborationRequest request, DelegatedRepairService service, CancellationToken cancellation) =>
            Results.Ok(await service.RevokeAsync(ProjectId.Parse(projectId), sessionId, grantId, request, cancellation)));

        api.MapPost(root + "/{sessionId}/repairs", async (string projectId, string sessionId,
            DelegatedRepairRequest request, DelegatedRepairService service, CancellationToken cancellation) =>
            Results.Ok(await service.AdmitAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)));

        api.MapPost(root + "/{sessionId}/triage", async (string projectId, string sessionId,
            StartDelegatedTriageRequest request, DelegatedTriageService service, CancellationToken cancellation) =>
            Results.Ok(await service.StartAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)));

        api.MapGet(root + "/{sessionId}/triage", async (string projectId, string sessionId,
            DelegatedTriageService service, CancellationToken cancellation) =>
            Results.Ok(new { classifications = await service.ListAsync(ProjectId.Parse(projectId), sessionId, cancellation) }));

        api.MapGet(root + "/{sessionId}/adaptive-work-plan", async (string projectId, string sessionId, string proposalId,
            DelegatedTriageService service, CancellationToken cancellation) =>
            Results.Ok(await service.PlanAsync(ProjectId.Parse(projectId), sessionId, proposalId, cancellation)));

        api.MapPost(root + "/{sessionId}/lineage-repair/preview", async (string projectId, string sessionId,
            LineageRepairRequest request, LineageRepairService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)));

        api.MapGet(root + "/{sessionId}/lineage-repair", async (string projectId, string sessionId,
            LineageRepairService service, CancellationToken cancellation) =>
            Results.Ok(new { authorizationIds = await service.ForSessionAsync(ProjectId.Parse(projectId), sessionId, cancellation) }));

        api.MapPost(root + "/{sessionId}/lineage-repair", async (string projectId, string sessionId,
            LineageRepairRequest request, LineageRepairService service, CancellationToken cancellation) =>
            Results.Ok(await service.ApproveAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)));

        api.MapPost(root + "/{sessionId}/lineage-repair/admit", async (string projectId, string sessionId,
            DelegatedRepairRequest request, LineageRepairService service, CancellationToken cancellation) =>
            Results.Ok(await service.AdmitAsync(ProjectId.Parse(projectId), sessionId, request, cancellation)));

        api.MapGet(root + "/lineage-repair/{authorizationId}", async (string projectId, string authorizationId,
            LineageRepairService service, CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), authorizationId, cancellation)));

        api.MapPost(root + "/lineage-repair/{authorizationId}/revoke", async (string projectId, string authorizationId,
            ChangeCollaborationRequest request, LineageRepairService service, CancellationToken cancellation) =>
            Results.Ok(await service.RevokeAsync(ProjectId.Parse(projectId), authorizationId, request, cancellation)));

        api.MapGet("/projects/{projectId}/agent-communications", async (string projectId, long? after, string? role,
            string? direction, IAgentCommunicationStore store, CancellationToken cancellation) =>
        {
            AgentRole? selected = null;
            if (role is not null)
            {
                if (!Enum.GetNames<AgentRole>().Contains(role, StringComparer.Ordinal) || !Enum.TryParse<AgentRole>(role, out var actor))
                {
                    throw new DomainException(ErrorCode.InvalidInput);
                }

                selected = actor;
            }

            var messages = await store.ListAsync(ProjectId.Parse(projectId), after ?? 0, selected, direction ?? "all", cancellation);
            return Results.Ok(new AgentCommunicationsView([.. messages.Select(message => new AgentCommunicationView(
                message.Sequence, message.SessionId, message.SessionRevision, message.Depth, message.CreatedUtc, message.LeaseId,
                message.Proposal.Context.MessageId, message.Proposal.Context.ProjectId.Value, message.Proposal.Context.RunId,
                message.Proposal.Context.WorkItemId, message.Proposal.Context.AssignmentSequence, message.Proposal.Context.From.ToString(),
                message.Proposal.To.ToString(), message.Proposal.Draft.Kind, message.Proposal.Draft.Summary, message.Proposal.Draft.ReplyTo,
                message.Proposal.Draft.EvidenceSequence, message.Proposal.Draft.IssueId, message.Proposal.Draft.ArchitectureChoiceSha256,
                message.Proposal.Context.PlanSha256, message.Proposal.Context.SourceSha256, message.Proposal.Context.PolicyRevision,
                message.Proposal.Context.PolicySha256, false))]));
        })
            .WithName("V9AgentCommunications").Produces<AgentCommunicationsView>();

        return api;
    }
}
