using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Drafts;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Drafts;

/// <summary>
/// Generates one draft as a durable job (v1 <c>ProjectDraftCoordinator.GenerateAsync</c>): ask for a file manifest
/// (one correction if it is malformed or breaks the approved architecture), then write each file. The approvals are
/// re-checked before every model call and save; model calls happen outside any transaction.
/// </summary>
public sealed class DraftHandler(ProjectService projects, IDraftStore store, IProjectDrafter drafter, TimeProvider clock) : IJobHandler
{
    /// <summary>The correction after a rejected manifest (v1 wording).</summary>
    public const string ManifestCorrection = """
        FILE PLAN CORRECTION REQUIRED:
        Your previous file manifest was rejected by independent
        validation. Return ONLY one JSON object in the exact shape
        {"files":[{"path":"index.html","purpose":"Browser entry point"}]}.
        This is a SOURCE FILE MANIFEST, not a Technical Lead task
        breakdown. Do NOT return summary, tasks, dependencies,
        acceptanceCriteria, a top-level array or source code.
        Include 1 to 5 distinct safe relative paths, each with
        a meaningful purpose of 5 to 240 characters. Paths must
        contain only ASCII letters, numbers, _, -, . and /;
        no leading dots, absolute paths, parent traversal,
        scripts, credentials or generated build directories.
        Respect the owner-approved specification and BOTH exact
        architecture choices. No new tools or dependencies.
        """;

    public string Kind => DraftService.JobKind;

    public async Task<ErrorCode?> AdmitAsync(JobContext job, CancellationToken cancellation)
    {
        var payload = job.Payload<DraftJob>();
        var state = await store.LoadAsync(ProjectId.Parse(payload.ProjectId), payload.DraftId, cancellation);
        return state.Draft.Status == ProjectDraftStatus.Running ? null : ErrorCode.InvalidState;
    }

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        var payload = job.Payload<DraftJob>();
        var projectId = ProjectId.Parse(payload.ProjectId);
        var draftId = payload.DraftId;
        try
        {
            var objective = (await projects.GetAsync(projectId, cancellation)).Objective;
            var state = await ChangeAsync(projectId, draftId, s =>
            {
                s.RequireCurrent();
                s.Note("ModelPlanning", "Asking local " + s.Draft.Model + " to choose project files", clock.GetUtcNow());
            }, cancellation);
            var manifestObservation = new OrdinaryArtifactObservation();
            var request = new DraftModelRequest(projectId, state.Draft.Model, objective, state.SourceSpecification, "draft:" + draftId)
            {
                ArtifactObservation = manifestObservation,
            };
            var plan = await PlanAsync(projectId, draftId, request, state, cancellation);
            await store.UpdateObservedAsync(projectId, draftId, s =>
            {
                s.RequireCurrent();
                s.Note("PlanAccepted", plan.Count + " distinct files selected from approved specification", clock.GetUtcNow());
                return s;
            }, s => manifestObservation.Receipt("DraftManifestDecision", draftId, s.Events[^1].Sequence,
                () => CanonicalJson.Hash(plan).Value, clock.GetUtcNow()), cancellation);
            foreach (var file in plan)
            {
                var current = await ChangeAsync(projectId, draftId, s =>
                {
                    s.RequireCurrent();
                    s.Note("FileStarted", "Generating " + file.Path + " using local model", clock.GetUtcNow());
                }, cancellation);
                var fileObservation = new OrdinaryArtifactObservation();
                var content = await drafter.WriteAsync(request with { ArtifactObservation = fileObservation }, file, current.Files, cancellation);
                cancellation.ThrowIfCancellationRequested();
                await store.UpdateObservedAsync(projectId, draftId, s =>
                {
                    s.SaveFile(file, content, clock.GetUtcNow());
                    return s;
                }, s => fileObservation.Receipt("DraftFile", draftId, s.Events[^1].Sequence,
                    () => s.Files[^1].Sha256, clock.GetUtcNow()), cancellation);
            }

            await ChangeAsync(projectId, draftId, s =>
            {
                s.Note("StaticChecking", "Bounded source and JSON syntax checks completed", clock.GetUtcNow());
                s.Finish(success: true, null, clock.GetUtcNow());
            }, cancellation);
            return JobOutcome.Success;
        }
        catch (OperationCanceledException)
        {
            await ChangeAsync(projectId, draftId, s => s.Interrupt(clock.GetUtcNow()), CancellationToken.None);
            throw;
        }
        catch (DomainException error)
        {
            await StopAsync(projectId, draftId, error.Error.Code);
            return JobOutcome.Failure(error.Error);
        }
        catch (Exception)
        {
            await StopAsync(projectId, draftId, "GENERATION_FAILED"); // Never leak model output or paths.
            throw;
        }
    }

    private async Task<IReadOnlyList<PlannedProjectFile>> PlanAsync(ProjectId projectId, string draftId, DraftModelRequest request,
        ProjectDraftState state, CancellationToken cancellation)
    {
        try
        {
            var plan = DraftRules.ValidatePlan(await drafter.PlanAsync(request, cancellation));
            state.Architecture?.ValidatePlannedFiles([.. plan.Select(f => f.Path)]);
            return plan;
        }
        catch (DomainException error) when (error.Error == ErrorCode.InvalidProjectPlan ||
            error.Error == ErrorCode.InvalidProjectPath || error.Error == ErrorCode.ArchitecturePlanConflict)
        {
            // One corrective call for the manifest; never weaker validation and no second retry.
            request.ArtifactObservation?.Reset();
            cancellation.ThrowIfCancellationRequested();
            await ChangeAsync(projectId, draftId, s =>
            {
                s.RequireCurrent();
                s.Note("PlanCorrectionRequested",
                    "File manifest rejected (" + error.Error.Code + "); requesting one correction from the selected local model",
                    clock.GetUtcNow());
            }, cancellation);
            var correction = ManifestCorrection + (state.Architecture is { } bound ? "\n\n" + bound.PlanningCorrectionInstructions() : "");
            var plan = DraftRules.ValidatePlan(await drafter.PlanAsync(
                request with { SourceSpecification = request.SourceSpecification + "\n\n" + correction }, cancellation));
            state.Architecture?.ValidatePlannedFiles([.. plan.Select(f => f.Path)]);
            return plan;
        }
    }

    private async Task StopAsync(ProjectId projectId, string draftId, string code)
    {
        try
        {
            await ChangeAsync(projectId, draftId, s => s.Finish(success: false, code, clock.GetUtcNow()), CancellationToken.None);
        }
        catch (DomainException)
        {
            // Already concluded; nothing more to record.
        }
    }

    private Task<ProjectDraftState> ChangeAsync(ProjectId projectId, string draftId, Action<ProjectDraftState> change,
        CancellationToken cancellation) =>
        store.UpdateAsync(projectId, draftId, s =>
        {
            change(s);
            return s;
        }, cancellation);
}
