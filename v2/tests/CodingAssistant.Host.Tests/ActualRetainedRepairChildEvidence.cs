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
    private sealed record RetainedRepairChildEvidence(RepairCycleBinding Binding, string CycleId, string ChildRunId,
        StaticWebVerificationScopePreview Scope, IReadOnlyList<EngineeringSourceFile> SourceFiles,
        IReadOnlyList<ActualCandidateSourceReceipt> ParentReceipts, ActualCandidateSourceReceipt RepairReceipt);

    private static async Task<RetainedRepairChildEvidence> CaptureRetainedRepairChildAsync(IServiceProvider services,
        RepairProposalView proposal, RepairCycleView cycle, CandidateScopeRejection target, string model, string digest,
        CancellationToken token)
    {
        var project = ProjectId.Parse(RetainedRepairProject);
        var cycleId = JobId.Parse(cycle.Id);
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var work = await EfRepairCycleStore.RequireRecheckInTransactionAsync(db, project, cycleId, token);
        var binding = work.Binding;
        Assert.Equal(cycle.BindingSha256, binding.Digest());
        Assert.Equal(RetainedProposalId, binding.ProposalId);
        Assert.Equal(RetainedProposalHash, binding.ProposalSha256);
        Assert.Equal(proposal.TriageSha256, binding.TriageSha256);
        Assert.Equal(9, binding.TriageRevision);
        Assert.Equal(RetainedReviewId, binding.ReviewId);
        Assert.Equal(RetainedRepairRun, binding.ParentRunId);
        Assert.Equal(RetainedParentSource, binding.ParentSourceSha256);
        Assert.Equal(RetainedParentLineage, binding.ParentLineageSha256);
        Assert.Equal(proposal.Snapshot.PlanSha256, binding.PlanSha256);
        Assert.Equal(proposal.Snapshot.SpecificationSha256, binding.SpecificationSha256);
        Assert.Equal(proposal.Snapshot.ArchitectureSha256, binding.ArchitectureSha256);
        Assert.Equal(proposal.Snapshot.ReportsSha256, binding.ReviewReportsSha256);
        Assert.Equal(proposal.Snapshot.ReviewBindingSha256, binding.ReviewBindingSha256);
        Assert.Equal(model, binding.Model);
        Assert.Equal(digest, binding.ModelDigest);
        Assert.Null(binding.DelegatedOrigin);
        Assert.Equal(new[] { "app.js", "index.html" }, binding.AuthorizedPaths);
        Assert.Equal(cycle.RunId, binding.ChildRunId);
        var job = await db.Jobs.AsNoTracking().SingleAsync(item => item.Id == cycleId, token);
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(1, job.Attempt);
        Assert.Equal(1, job.MaxAttempts);
        var storedProposal = await db.RepairProposals.AsNoTracking().SingleAsync(item => item.Id == RetainedProposalId, token);
        Assert.Equal(RetainedProposalHash, storedProposal.SnapshotSha256);
        Assert.Equal(proposal.TriageSha256, storedProposal.TriageSha256);
        Assert.Equal(proposal.Decisions, storedProposal.Decisions());
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, cycle.RunId, token);
        Assert.True(source.LatestSource);
        Assert.Equal(work.LineageSha256, source.LineageSha256);
        Assert.True(Sha256Hex.IsValid(source.LineageSha256));
        Assert.NotEqual(RetainedParentLineage, source.LineageSha256);
        Assert.Equal(EngineeringRunStatus.Generated, source.State.Run.Status);
        Assert.Equal(EngineeringRunState.RepairSourceGeneratedPhase, source.State.Run.Phase);
        Assert.Equal(2, source.State.Tasks.Count);
        Assert.All(source.State.Tasks, task => Assert.Equal(EngineeringTaskStatus.Completed, task.Status));
        var inherited = await db.EngineeringSourceInheritance.AsNoTracking().SingleAsync(item => item.RunId == cycle.RunId, token);
        Assert.Equal(SourceInheritanceKind.Repair, inherited.Kind);
        Assert.Equal(RetainedRepairRun, inherited.ParentRunId);
        Assert.Equal(RetainedParentSource, inherited.SourceSha256);
        Assert.Equal(2, await db.EngineeringRuns.CountAsync(item => item.ProjectId == project, token));
        Assert.Equal(1, await db.Jobs.CountAsync(item => item.ProjectId == project && item.Kind == "engineering.repair", token));
        Assert.False(await db.ActivityEvents.AnyAsync(item => item.ProjectId == project && item.Kind == "BehavioralMappingApproved", token));
        var files = source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
        Assert.Equal(binding.AuthorizedPaths, files.Select(file => file.Path));
        foreach (var file in files)
        {
            Assert.Equal(file.Sha256, Sha256Hex.Of(file.Content).Value);
            Assert.NotEqual(Assert.Single(target.SourceFiles, old => old.Path == file.Path).Sha256, file.Sha256);
        }

        var write = await db.EngineeringSourceWrites.AsNoTracking().SingleAsync(item => item.RunId == cycle.RunId, token);
        var proof = await db.EngineeringSourceProvenance.AsNoTracking().SingleAsync(item => item.RunId == cycle.RunId, token);
        Assert.Equal(write.LeaseId, proof.LeaseId);
        Assert.Equal(RepairCycleBinding.WorkItemIdFor(RetainedProposalId), proof.WorkItemId);
        Assert.Equal(binding.PlanSha256, proof.PlanSha256);
        Assert.Equal(RetainedParentSource, write.BeforeSourceSha256);
        Assert.Equal(write.BeforeSourceSha256, proof.BeforeSourceSha256);
        Assert.Equal(source.State.SourceFingerprint(), write.AfterSourceSha256);
        Assert.Equal(write.AfterSourceSha256, proof.AfterSourceSha256);
        Assert.True(Sha256Hex.IsValid(proof.ChangesSha256));
        var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(item => item.ProjectId == project && item.Id == write.LeaseId, token);
        Assert.Equal(AgentRole.SoftwareEngineer, lease.Role);
        Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
        Assert.Equal(model, lease.Model);
        Assert.Equal(digest, lease.ModelDigest);
        Assert.Equal(EngineeringRunState.ReferenceFor(cycle.RunId, proof.WorkItemId), lease.ReferenceId);
        Assert.Equal(RetainedParentSource, lease.SourceSha256);
        Assert.True(Sha256Hex.IsValid(lease.ResponseSha256));
        Assert.DoesNotContain(target.Provenance, receipt => receipt.LeaseId == lease.Id);
        var receipt = new ActualCandidateSourceReceipt(write.Sequence, proof.WorkItemId, lease.Id, lease.Model,
            lease.ModelDigest!, lease.ResponseSha256!, write.BeforeSourceSha256, write.AfterSourceSha256, proof.ChangesSha256);
        var scope = StaticWebVerificationScope.Preview(source);
        Assert.False(scope.ExecutionEnabled);
        await transaction.CommitAsync(token);
        return new RetainedRepairChildEvidence(binding, cycle.Id, cycle.RunId, scope, files, target.Provenance, receipt);
    }

    private static async Task<CandidatePreflightResult> PreflightRetainedRepairAsync(RetainedRepairChildEvidence evidence,
        string workspace, CancellationToken token)
    {
        // Preserve the child evidence even when the static scope or frozen parser rejects it.
        var path = Path.Combine(workspace, "repaired-child.source.json");
        Assert.False(File.Exists(path));
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(evidence, CandidatePreparationJson), token);
        PrivateDataDirectory.ValidateFile(path);
        if (evidence.Scope.Status != "SCOPE_CANDIDATE" || evidence.Scope.Blockers.Count != 0)
        {
            return new CandidatePreflightResult(false, evidence.Scope.Blockers.ToArray());
        }

        Assert.Equal(evidence.RepairReceipt.AfterSourceSha256, evidence.Scope.SourceFingerprint);
        var original = Path.Combine(OriginalWorkspace, "positive.review.json");
        PrivateDataDirectory.ValidateFile(original);
        var package = JsonSerializer.Deserialize<ActualCandidateReviewPackage>(await File.ReadAllBytesAsync(original, token), CandidatePreparationJson)!;
        return await InspectSourcePreflightAsync(package.BinderPins, evidence.Scope.SourceFingerprint!, path, token);
    }

    private static async Task RequireRetainedRepairRecheckAsync(IServiceProvider services, RetainedRepairChildEvidence evidence,
        RepairProposalView proposal, RepairRecheckJobView recheck, string reviewer, string digest, CancellationToken token) =>
        await RequireRetainedRepairRecheckAsync(services, evidence.Binding, evidence.CycleId, evidence.ChildRunId,
            evidence.SourceFiles, evidence.RepairReceipt.AfterSourceSha256, proposal, recheck, reviewer, digest, token);

    private static async Task RequireRetainedRepairRecheckAsync(IServiceProvider services, RepairCycleBinding binding,
        string cycleId, string childRunId, IReadOnlyList<EngineeringSourceFile> sourceFiles, string childSource,
        RepairProposalView proposal, RepairRecheckJobView recheck, string reviewer, string digest, CancellationToken token)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(token);
        await RequireRetainedRepairRecheckAsync(db, binding, cycleId, childRunId, sourceFiles, childSource,
            proposal, recheck, reviewer, digest, token);
    }

    private static async Task RequireRetainedRepairRecheckAsync(AppDbContext db, RepairCycleBinding binding,
        string cycleId, string childRunId, IReadOnlyList<EngineeringSourceFile> sourceFiles, string childSource,
        RepairProposalView proposal, RepairRecheckJobView recheck, string reviewer, string digest, CancellationToken token)
    {
        Assert.Equal(cycleId, recheck.CycleId);
        Assert.Equal("Succeeded", recheck.State);
        Assert.NotNull(recheck.Findings);
        var findings = recheck.Findings!;
        Assert.Equal(9, findings.Count);
        Assert.Equal(9, findings.Select(f => (f.ReviewId, f.Path, f.FindingIndex)).Distinct().Count());
        foreach (var decision in proposal.Decisions)
        {
            var result = Assert.Single(findings, f => f.ReviewId == RetainedReviewId && f.Path == decision.Path && f.FindingIndex == decision.FindingIndex);
            var original = Assert.Single(proposal.Snapshot.Findings, f => f.IssueId == decision.IssueId);
            Assert.Equal(RepairRecheckGate.Evaluate(original.Finding, sourceFiles, binding.AuthorizedPaths), result.Gate);
            Assert.Equal("Open", result.State);
            if (decision.Classification == "ImplementationDefect")
            {
                Assert.Equal(RepairRecheckGate.Passed, result.Gate);
                Assert.Equal("Addressed", result.Verdict);
            }
        }

        var project = ProjectId.Parse(RetainedRepairProject);
        var id = JobId.Parse(recheck.Id);
        var row = await db.RepairRechecks.AsNoTracking().SingleAsync(item => item.Id == id && item.ProjectId == project, token);
        var job = await db.Jobs.AsNoTracking().SingleAsync(item => item.Id == id, token);
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(1, job.Attempt);
        Assert.Equal(1, job.MaxAttempts);
        Assert.Equal(row.BindingSha256, job.BindingSha256);
        Assert.Equal(row.BindingSha256, Sha256Hex.Of(job.PayloadJson).Value);
        Assert.NotNull(row.VerdictsJson);
        Assert.Equal(row.VerdictsSha256, Sha256Hex.Of(row.VerdictsJson!).Value);
        Assert.Equal(CanonicalJson.Hash(findings), CanonicalJson.Hash(
            JsonSerializer.Deserialize<RepairRecheckFindingView[]>(row.VerdictsJson!, CandidatePreparationJson)));
        var payload = JsonSerializer.Deserialize<RepairRecheckJob>(job.PayloadJson, CandidatePreparationJson)!;
        Assert.Equal(cycleId, payload.CycleId);
        Assert.Equal(binding.Digest(), payload.CycleBindingSha256);
        Assert.Equal(1, await db.RepairRechecks.CountAsync(item => item.ProjectId == project, token));
        var batches = findings.Where(f => f.Gate == RepairRecheckGate.Passed).Select(f => f.Path).Distinct(StringComparer.Ordinal).ToArray();
        Assert.Equal(2, batches.Length);
        foreach (var path in batches)
        {
            var reference = EngineeringRunState.ReferenceFor(childRunId, "recheck:" + recheck.Id + ":LeadSoftwareEngineer:" + Sha256Hex.Of(path).Value);
            var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(item => item.ProjectId == project &&
                item.ReferenceId == reference && item.State == InferenceLeaseState.ResponseAccepted, token);
            Assert.Equal(AgentRole.LeadSoftwareEngineer, lease.Role);
            Assert.Equal(reviewer, lease.Model);
            Assert.Equal(digest, lease.ModelDigest);
            Assert.Equal(childSource, lease.SourceSha256);
            Assert.True(Sha256Hex.IsValid(lease.ResponseSha256));
        }
    }
}
