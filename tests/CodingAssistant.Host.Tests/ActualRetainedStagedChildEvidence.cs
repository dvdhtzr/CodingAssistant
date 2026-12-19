using System.Text.Json;
using CodingAssistant.Application.Review;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed record RetainedStagedChildEvidence(RepairCycleBinding Binding, string CycleId, string ChildRunId,
        StaticWebVerificationScopePreview Scope, IReadOnlyList<EngineeringSourceFile> SourceFiles,
        IReadOnlyList<ActualCandidateSourceReceipt> ParentReceipts, IReadOnlyList<ActualCandidateSourceReceipt> StageReceipts);

    private static async Task<RetainedStagedChildEvidence> CaptureRetainedStagedChildAsync(IServiceProvider services,
        RepairCycleView cycle, CandidateScopeRejection target, StagedRepairSuccessor origin, CancellationToken token)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var evidence = await CaptureRetainedStagedChildAsync(db, cycle.Id, cycle.RunId, cycle.BindingSha256, target, origin, token);
        await transaction.CommitAsync(token);
        return evidence;
    }

    private static async Task<RetainedStagedChildEvidence> CaptureRetainedStagedChildAsync(AppDbContext db,
        string cycle, string childRunId, string bindingSha256, CandidateScopeRejection target,
        StagedRepairSuccessor origin, CancellationToken token)
    {
        var project = ProjectId.Parse(RetainedRepairProject);
        var cycleId = JobId.Parse(cycle);
        var work = await EfRepairCycleStore.RequireRecheckInTransactionAsync(db, project, cycleId, token);
        var binding = work.Binding;
        Assert.Equal(origin, binding.Successor);
        Assert.Equal(StagedRepairProtocol.Version, binding.StagedProtocol);
        Assert.Equal(bindingSha256, binding.Digest());
        Assert.Equal(RetainedRepairRun, binding.ParentRunId);
        Assert.Equal(RetainedParentSource, binding.ParentSourceSha256);
        Assert.Equal(RetainedParentLineage, binding.ParentLineageSha256);
        Assert.Equal(RetainedProposalId, binding.ProposalId);
        Assert.Equal(RetainedProposalHash, binding.ProposalSha256);
        Assert.Equal(RetainedReviewId, binding.ReviewId);
        Assert.Equal(9, binding.TriageRevision);
        Assert.Equal(childRunId, binding.ChildRunId);
        Assert.NotEqual(origin.FailedChildRunId, childRunId);
        Assert.Equal(new[] { "app.js", "index.html" }, binding.AuthorizedPaths);
        var job = await db.Jobs.AsNoTracking().SingleAsync(row => row.Id == cycleId, token);
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(1, job.Attempt);
        Assert.Equal(1, job.MaxAttempts);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, childRunId, token);
        Assert.True(source.LatestSource);
        Assert.Equal(work.LineageSha256, source.LineageSha256);
        Assert.True(Sha256Hex.IsValid(source.LineageSha256));
        Assert.NotEqual(RetainedParentLineage, source.LineageSha256);
        Assert.Equal(EngineeringRunStatus.Generated, source.State.Run.Status);
        Assert.Equal(EngineeringRunState.RepairSourceGeneratedPhase, source.State.Run.Phase);
        Assert.Equal(2, source.State.Tasks.Count);
        Assert.All(source.State.Tasks, task => Assert.Equal(EngineeringTaskStatus.Completed, task.Status));
        var inherited = await db.EngineeringSourceInheritance.AsNoTracking().SingleAsync(row => row.RunId == childRunId, token);
        Assert.Equal(SourceInheritanceKind.Repair, inherited.Kind);
        Assert.Equal(RetainedRepairRun, inherited.ParentRunId);
        Assert.Equal(RetainedParentSource, inherited.SourceSha256);
        Assert.Equal(3, await db.EngineeringRuns.CountAsync(row => row.ProjectId == project, token));
        Assert.Equal(2, await db.Jobs.CountAsync(row => row.ProjectId == project && row.Kind == "engineering.repair", token));
        Assert.Equal(1, await db.AtlasLedger.CountAsync(row => row.RunId == childRunId, token));
        Assert.False(await db.ActivityEvents.AnyAsync(row => row.ProjectId == project && row.Kind == "BehavioralMappingApproved", token));
        var files = source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
        Assert.Equal(binding.AuthorizedPaths, files.Select(file => file.Path));
        var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(row => row.RunId == childRunId)
            .OrderBy(row => row.Sequence).ToListAsync(token);
        Assert.Equal(2, writes.Count);
        Assert.Equal(2, await db.EngineeringSourceProvenance.CountAsync(row => row.RunId == childRunId, token));
        var paths = StagedRepairProtocol.OrderedPaths(binding.AuthorizedPaths);
        var receipts = new List<ActualCandidateSourceReceipt>();
        IReadOnlyList<EngineeringSourceFile> projected = target.SourceFiles;
        for (var i = 0; i < paths.Length; i++)
        {
            var write = writes[i];
            var file = Assert.Single(files, item => item.Path == paths[i]);
            Assert.Equal(Sha256Hex.Of(file.Content).Value, file.Sha256);
            Assert.NotEqual(Assert.Single(target.SourceFiles, old => old.Path == file.Path).Sha256, file.Sha256);
            var workItem = StagedRepairProtocol.WorkItem(binding.ProposalId, i + 1);
            var proof = await db.EngineeringSourceProvenance.AsNoTracking().SingleAsync(
                row => row.RunId == childRunId && row.LeaseId == write.LeaseId, token);
            var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(
                row => row.ProjectId == project && row.Id == write.LeaseId, token);
            Assert.Equal(AgentRole.SoftwareEngineer, lease.Role);
            Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
            Assert.Equal(binding.Model, lease.Model);
            Assert.Equal(binding.ModelDigest, lease.ModelDigest);
            Assert.Equal(EngineeringRunState.ReferenceFor(childRunId, workItem), lease.ReferenceId);
            Assert.Equal(workItem, proof.WorkItemId);
            Assert.Equal(binding.PlanSha256, proof.PlanSha256);
            Assert.Equal(SourceFingerprints.Of(projected), write.BeforeSourceSha256);
            Assert.Equal(write.BeforeSourceSha256, proof.BeforeSourceSha256);
            Assert.Equal(write.BeforeSourceSha256, lease.SourceSha256);
            Assert.True(Sha256Hex.IsValid(lease.ResponseSha256));
            Assert.DoesNotContain(target.Provenance, receipt => receipt.LeaseId == lease.Id);
            var change = new EngineeringFileChange(file.Path, file.Purpose, file.Content);
            var next = StagedRepairProtocol.Project(projected, file.Path, new EngineeringChangeSet("Read back staged replacement", [change], []));
            Assert.Equal(StagedRepairProtocol.ChangeDigest(next.Changes.Files.Single()), proof.ChangesSha256);
            Assert.Equal(SourceFingerprints.Of(next.Projected), write.AfterSourceSha256);
            Assert.Equal(write.AfterSourceSha256, proof.AfterSourceSha256);
            receipts.Add(new ActualCandidateSourceReceipt(write.Sequence, proof.WorkItemId, lease.Id, lease.Model,
                lease.ModelDigest!, lease.ResponseSha256!, write.BeforeSourceSha256, write.AfterSourceSha256, proof.ChangesSha256));
            projected = next.Projected;
        }

        Assert.Equal(2, receipts.Select(receipt => receipt.LeaseId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(source.State.SourceFingerprint(), SourceFingerprints.Of(projected));
        var scope = StaticWebVerificationScope.Preview(source);
        Assert.False(scope.ExecutionEnabled);
        return new RetainedStagedChildEvidence(binding, cycle, childRunId, scope, files, target.Provenance, receipts);
    }

    private static async Task<CandidatePreflightResult> PreflightRetainedStagedChildAsync(RetainedStagedChildEvidence evidence,
        string workspace, CancellationToken token)
    {
        var path = Path.Combine(workspace, "staged-child.source.json");
        Assert.False(File.Exists(path));
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(evidence, CandidatePreparationJson), token);
        PrivateDataDirectory.ValidateFile(path);
        if (evidence.Scope.Status != "SCOPE_CANDIDATE" || evidence.Scope.Blockers.Count != 0)
        {
            return new CandidatePreflightResult(false, evidence.Scope.Blockers.ToArray());
        }

        Assert.Equal(evidence.StageReceipts[^1].AfterSourceSha256, evidence.Scope.SourceFingerprint);
        var original = Path.Combine(OriginalWorkspace, "positive.review.json");
        PrivateDataDirectory.ValidateFile(original);
        var package = JsonSerializer.Deserialize<ActualCandidateReviewPackage>(await File.ReadAllBytesAsync(original, token), CandidatePreparationJson)!;
        return await InspectSourcePreflightAsync(package.BinderPins, evidence.Scope.SourceFingerprint!, path, token);
    }
}
