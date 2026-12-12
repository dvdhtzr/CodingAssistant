using System.IO.Compression;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Review;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Endpoints;

/// <summary>
/// Source-only engineering runs and their Code Atlas views (v1 <c>engineering-runs</c> and run atlas endpoints).
/// Every view reads saved source; nothing is built, run or tested.
/// </summary>
public static class EngineeringEndpoints
{
    public sealed record RunSnapshotView(RunView? Snapshot);

    public sealed record EngineeringMessageView(long Sequence, string ProjectId, string RunId, string WorkItemId,
        string Kind, string FromAgent, string ToAgent, int PlanRevision, string PlanSha256, int SpecificationVersion,
        string SpecificationSha256, string ArchitectureSha256, string SourceSha256, DateTimeOffset CreatedUtc);

    public sealed record EngineeringMessagesView(IReadOnlyList<EngineeringMessageView> Messages);

    public sealed record RunAtlasEvidenceView(string RunId, string? SourceSha256, string? LineageSha256, bool CurrentSource,
        AtlasSnapshot Graph, EngineeringIssuePage Issues, RunRepairProgress RepairProgress, string VerificationStatus,
        bool Verified, bool ExecutionEnabled);

    public sealed record RunInfo(string Id, string ProjectId, int PlanRevision, string PlanSha256, int SpecificationVersion,
        string SpecificationSha256, string ArchitectureSha256, string Model, string State, string Phase, string? ErrorCode,
        DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);

    public sealed record TaskInfo(string Id, int Ordinal, string Title, string State, string? Summary, DateTimeOffset? StartedUtc,
        DateTimeOffset? CompletedUtc);

    public sealed record EventInfo(int Sequence, string Kind, string Detail, DateTimeOffset CreatedUtc);

    public sealed record RunView(RunInfo Run, IReadOnlyList<TaskInfo> Tasks, IReadOnlyList<EventInfo> Events,
        IReadOnlyList<EngineeringSourceFile> Files)
    {
        public static RunView From(EngineeringRunState s) => new(
            new RunInfo(s.Run.Id, s.Run.ProjectId.Value, s.Run.PlanRevision, s.Run.PlanSha256, s.Run.SpecificationVersion,
                s.Run.SpecificationSha256, s.Run.ArchitectureSha256, s.Run.Model, s.Run.Status.ToString(), s.Run.Phase,
                s.Run.ErrorCode, s.Run.CreatedUtc, s.Run.UpdatedUtc),
            [.. s.Tasks.Select(t => new TaskInfo(t.WorkItemId, t.Ordinal, t.Title, t.Status.ToString(), t.Summary, t.StartedUtc,
                t.CompletedUtc))],
            [.. s.Events.Select(e => new EventInfo(e.Sequence, e.Kind, e.Detail, e.CreatedUtc))],
            s.Sources);
    }

    public static RouteGroupBuilder MapEngineeringEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/projects/{projectId}/engineering-runs", async (string projectId, StartEngineeringRunRequest request,
            EngineeringService engineering, CancellationToken cancellation) =>
        {
            var state = await engineering.StartAsync(ProjectId.Parse(projectId), request, cancellation);
            return Results.Accepted($"/api/projects/{projectId}/engineering-runs/{state.Run.Id}", RunView.From(state));
        })
            .WithName("V9StartEngineering").Produces<RunView>(StatusCodes.Status202Accepted);

        api.MapGet("/projects/{projectId}/delivery-evidence", async (string projectId, IDeliveryEvidenceReader reader,
            CancellationToken cancellation) => Results.Ok(await reader.ReadAsync(ProjectId.Parse(projectId), cancellation)))
            .WithName("V9DeliveryEvidence").Produces<DeliveryEvidence>();

        api.MapGet("/projects/{projectId}/engineering-runs/latest", async (string projectId, EngineeringService engineering,
            CancellationToken cancellation) =>
            Results.Ok(new RunSnapshotView(await engineering.LatestAsync(ProjectId.Parse(projectId), cancellation) is { } latest
                ? RunView.From(latest)
                : null)))
            .WithName("V9LatestEngineering").Produces<RunSnapshotView>();

        api.MapGet("/projects/{projectId}/engineering-runs/{runId}", async (string projectId, string runId,
            EngineeringService engineering, CancellationToken cancellation) =>
            Results.Ok(RunView.From(await engineering.GetAsync(ProjectId.Parse(projectId), runId, cancellation))))
            .WithName("V9EngineeringRun").Produces<RunView>();

        api.MapPost("/projects/{projectId}/engineering-runs/{runId}/cancel", async (string projectId, string runId,
            EngineeringService engineering, CancellationToken cancellation) =>
            Results.Ok(RunView.From(await engineering.CancelAsync(ProjectId.Parse(projectId), runId, cancellation))))
            .WithName("V9CancelEngineering").Produces<RunView>();

        api.MapGet("/projects/{projectId}/engineering-runs/{runId}/zip", async (string projectId, string runId,
            EngineeringService engineering, CancellationToken cancellation) =>
        {
            var state = await engineering.GetAsync(ProjectId.Parse(projectId), runId, cancellation);
            return Results.File(Zip(state.DownloadableFiles()), "application/zip",
                state.Run.Status == EngineeringRunStatus.Generated
                    ? "codingassistant-engineering-source.zip"
                    : "codingassistant-engineering-PARTIAL-unverified.zip");
        });

        api.MapGet("/projects/{projectId}/engineering-messages", async (string projectId, long? after,
            EngineeringService engineering, CancellationToken cancellation) =>
            Results.Ok(new EngineeringMessagesView([.. (await engineering.MessagesAsync(ProjectId.Parse(projectId), after ?? 0,
                cancellation)).Select(m => new EngineeringMessageView(m.Sequence, m.ProjectId.Value, m.RunId, m.WorkItemId,
                    m.Kind.ToString(), m.From.ToString(), m.To.ToString(), m.PlanRevision, m.PlanSha256, m.SpecificationVersion,
                    m.SpecificationSha256, m.ArchitectureSha256, m.SourceSha256, m.CreatedUtc))])))
            .WithName("V9EngineeringMessages").Produces<EngineeringMessagesView>();

        return api.MapEngineeringAtlasEndpoints();
    }

    private static RouteGroupBuilder MapEngineeringAtlasEndpoints(this RouteGroupBuilder api)
    {
        const string run = "/projects/{projectId}/engineering-runs/{runId}";

        api.MapGet(run + "/source-readiness", async (string projectId, string runId, EngineeringService engineering,
            CancellationToken cancellation) =>
            Results.Ok(ProjectSourceReadiness.Inspect(Snapshot(await engineering.GetAsync(ProjectId.Parse(projectId), runId,
                cancellation)))))
            .WithName("V9SourceReadiness").Produces<ProjectSourceReadinessReport>();

        api.MapGet(run + "/static-web-preflight", async (string projectId, string runId, EngineeringService engineering,
            CancellationToken cancellation) =>
            Results.Ok(StaticWebSourcePreflight.Inspect(Snapshot(await engineering.GetAsync(ProjectId.Parse(projectId), runId,
                cancellation)))))
            .WithName("V9StaticPreflight").Produces<StaticWebPreflightReport>();

        api.MapGet(run + "/verification-scope", async (string projectId, string runId, IEngineeringVerificationReader reader,
            CancellationToken cancellation) =>
            Results.Ok(StaticWebVerificationScope.Preview(await reader.ReadAsync(ProjectId.Parse(projectId), runId, cancellation))))
            .WithName("V9VerificationScope").Produces<StaticWebVerificationScopePreview>();

        api.MapPost(run + "/source-smoke", async (string projectId, string runId, StartSourceSmokeRequest request,
            IEngineeringVerificationReader reader, CancellationToken cancellation) =>
        {
            var scope = StaticWebVerificationScope.Preview(await reader.ReadAsync(ProjectId.Parse(projectId), runId, cancellation));
            SourceSmokeConsent.RequireClosed(request, scope);
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        });

        api.MapGet(run + "/source-smoke-evidence", async (string projectId, string runId, ISourceSmokeEvidenceStore evidence,
            CancellationToken cancellation) =>
            Results.Ok(await evidence.ListAsync(ProjectId.Parse(projectId), runId, cancellation)))
            .WithName("V9SmokeEvidence").Produces<SourceSmokeReceiptView[]>();

        api.MapGet(run + "/atlas", async (string projectId, string runId, EngineeringService engineering,
            CancellationToken cancellation) =>
            Results.Ok(CodeAtlasIndexer.Index(runId,
                (await engineering.GetAsync(ProjectId.Parse(projectId), runId, cancellation)).Sources)))
            .WithName("V9Atlas").Produces<AtlasSnapshot>();

        api.MapPost("/projects/{projectId}/behavioral-coverage/preview", async (string projectId, BehavioralCoveragePreviewRequest request,
            BehavioralCoveragePreviewService service, CancellationToken cancellation) =>
            Results.Ok(await service.PreviewAsync(ProjectId.Parse(projectId), request, cancellation)));

        api.MapPost("/projects/{projectId}/behavioral-coverage/mapping-proposal", async (string projectId,
            BehavioralCoveragePreviewRequest request, IBehavioralMappingStore store, CancellationToken cancellation) =>
            Results.Ok(await store.PrepareAsync(ProjectId.Parse(projectId), request, cancellation)));

        api.MapPost("/projects/{projectId}/behavioral-coverage/mappings", async (string projectId,
            BehavioralMappingApprovalRequest request, IBehavioralMappingStore store, CancellationToken cancellation) =>
            Results.Ok(await store.ApproveAsync(ProjectId.Parse(projectId), request, cancellation)));

        api.MapGet("/projects/{projectId}/behavioral-coverage/mappings/{mappingId}", async (string projectId, string mappingId,
            IBehavioralMappingStore store, CancellationToken cancellation) =>
            Results.Ok(await store.GetAsync(ProjectId.Parse(projectId), mappingId, cancellation)));

        api.MapPost("/projects/{projectId}/behavioral-coverage/mappings/{mappingId}/revoke", async (string projectId, string mappingId,
            RevokeBehavioralReviewRequest request, IBehavioralMappingStore store, CancellationToken cancellation) =>
            Results.Ok(await store.RevokeAsync(ProjectId.Parse(projectId), mappingId, request.Confirmation, cancellation)));

        api.MapPost("/projects/{projectId}/behavioral-coverage/mappings/{mappingId}/advisory", async (string projectId, string mappingId,
            BehavioralAdvisoryService service, CancellationToken cancellation) =>
            Results.Ok(await service.StartAsync(ProjectId.Parse(projectId), mappingId, cancellation)));

        api.MapPost("/projects/{projectId}/behavioral-coverage/advisory/{reviewId}/seal", async (string projectId, string reviewId,
            BehavioralAdvisoryService service, CancellationToken cancellation) =>
            Results.Ok(await service.SealAsync(ProjectId.Parse(projectId), reviewId, cancellation)));

        api.MapGet("/projects/{projectId}/behavioral-coverage/advisory/{reviewId}", async (string projectId, string reviewId,
            BehavioralAdvisoryService service, CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), reviewId, cancellation)));

        api.MapPost("/projects/{projectId}/behavioral-coverage/advisory/{reviewId}/discrepancies/{discrepancySha256}/resolve",
            async (string projectId, string reviewId, string discrepancySha256, ResolveBehavioralDiscrepancyRequest request,
                BehavioralAdvisoryService service, CancellationToken cancellation) =>
                Results.Ok(await service.ResolveAsync(ProjectId.Parse(projectId), reviewId, discrepancySha256, request.Confirmation, cancellation)));

        api.MapPost("/projects/{projectId}/behavioral-reviews", async (string projectId, BehavioralReviewRequest request,
            BehavioralReviewService service, CancellationToken cancellation) =>
            Results.Ok(await service.StartAsync(ProjectId.Parse(projectId), request, cancellation)));

        api.MapGet("/projects/{projectId}/behavioral-reviews/{reviewId}", async (string projectId, string reviewId,
            BehavioralReviewService service, CancellationToken cancellation) =>
            Results.Ok(await service.GetAsync(ProjectId.Parse(projectId), reviewId, cancellation)));

        api.MapPost("/projects/{projectId}/behavioral-reviews/{reviewId}/revoke", async (string projectId, string reviewId,
            RevokeBehavioralReviewRequest request, BehavioralReviewService service, CancellationToken cancellation) =>
            Results.Ok(await service.RevokeAsync(ProjectId.Parse(projectId), reviewId, request.Confirmation, cancellation)));

        api.MapGet(run + "/repair-progress", async (string projectId, string runId, IRunReviewEvidenceReader reader,
            CancellationToken cancellation) =>
            Results.Ok((await reader.ReadAsync(ProjectId.Parse(projectId), runId, cancellation)).RepairProgress))
            .WithName("V9RepairProgress").Produces<RunRepairProgress>();

        api.MapGet(run + "/atlas/evidence", async (string projectId, string runId, IRunReviewEvidenceReader reader,
            CancellationToken cancellation) =>
        {
            var evidence = await reader.ReadAsync(ProjectId.Parse(projectId), runId, cancellation);
            var graph = CodeAtlasIndexer.Index(runId, evidence.Source.State.Sources);
            return Results.Ok(new RunAtlasEvidenceView(runId, evidence.Issues.SourceSha256, evidence.Source.LineageSha256,
                evidence.Issues.CurrentSource, graph, evidence.Issues, evidence.RepairProgress, "NOT_TESTED", false, false));
        })
            .WithName("V9AtlasEvidence").Produces<RunAtlasEvidenceView>();

        api.MapGet(run + "/atlas/path", async (string projectId, string runId, string from, string to, int? maxHops,
            EngineeringService engineering, CancellationToken cancellation) =>
            Results.Ok(CodeAtlasPathFinder.Trace(CodeAtlasIndexer.Index(runId,
                (await engineering.GetAsync(ProjectId.Parse(projectId), runId, cancellation)).Sources), from, to, maxHops ?? 6)))
            .WithName("V9AtlasPath").Produces<AtlasPathResult>();

        api.MapGet(run + "/atlas-events", async (string projectId, string runId, int? after, EngineeringService engineering,
            CancellationToken cancellation) =>
        {
            var (last, entries) = await engineering.LedgerAsync(ProjectId.Parse(projectId), runId, after ?? 0, cancellation);
            return Results.Ok(AtlasLedger.Page(runId, last, entries));
        })
            .WithName("V9AtlasEvents").Produces<AtlasSourceEventPage>();

        api.MapGet(run + "/atlas/replay", async (string projectId, string runId, EngineeringService engineering,
            CancellationToken cancellation) =>
            Results.Ok(new AtlasReplayManifest(runId, [.. (await engineering.ReplayManifestAsync(ProjectId.Parse(projectId), runId,
                cancellation)).Select(e => new AtlasReplaySummary(e.Sequence, e.WorkItemId, e.SourceRevision,
                e.CreatedUtc.UtcDateTime.ToString("O")))])))
            .WithName("V9AtlasReplay").Produces<AtlasReplayManifest>();

        api.MapGet(run + "/atlas/replay/{sequence:int}", async (string projectId, string runId, int sequence,
            EngineeringService engineering, CancellationToken cancellation) =>
            Results.Ok(AtlasLedger.Frame(runId, await engineering.ReplayEntryAsync(ProjectId.Parse(projectId), runId, sequence,
                cancellation))))
            .WithName("V9AtlasFrame").Produces<AtlasReplayFrame>();

        api.MapGet(run + "/atlas/drift", async (string projectId, string runId, int from, int to, EngineeringService engineering,
            CancellationToken cancellation) =>
        {
            var id = ProjectId.Parse(projectId);
            return Results.Ok(CodeAtlasArchitectureDrift.Compare(
                AtlasLedger.Frame(runId, await engineering.ReplayEntryAsync(id, runId, from, cancellation)),
                AtlasLedger.Frame(runId, await engineering.ReplayEntryAsync(id, runId, to, cancellation))));
        })
            .WithName("V9AtlasDrift").Produces<AtlasArchitectureDriftReport>();

        return api;
    }

    private static SourceSnapshot Snapshot(EngineeringRunState state) =>
        new(new SourceSnapshotRun(state.Run.Id, state.Run.Status.ToString()), state.Sources);

    private static byte[] Zip(IReadOnlyList<(string Path, byte[] Content)> files)
    {
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var stream = archive.CreateEntry(path, CompressionLevel.Optimal).Open();
                stream.Write(content);
            }
        }

        return output.ToArray();
    }
}

public sealed record RevokeBehavioralReviewRequest(string? Confirmation);
