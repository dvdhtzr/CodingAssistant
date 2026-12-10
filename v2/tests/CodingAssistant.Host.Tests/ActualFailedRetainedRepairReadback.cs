using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public async Task Actual_failed_retained_two_file_repair_readonly_inventory()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_FAILED_REPAIR_READBACK") != "1")
        {
            Assert.Skip("Owner-local read-only failed repair inventory.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        const string failedCommit = "882854405b2e1969ac69efcf74ab49f5ac2af9f4";
        const string cycleId = "365bf03d81e4036bbfa6239f7bf8ed36";
        const string childId = "6489091988e8f65ab76ff65e46ca1dac";
        const string authHash = "9eb363939f63f09e953715359c9d8d09bf73548808313a483450d7b642d9f9ac";
        var commit = Environment.GetEnvironmentVariable("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit!);
        var output = Path.GetFullPath(Environment.GetEnvironmentVariable("CA_V8_REPORT")!);
        var workspace = Path.GetDirectoryName(output)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var token = Token;
        var report = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-V8-RetainedRepair", "882854405b2e-3d0ebda9bee941acb0b33216d2205fe3", "private-repair", "repair-result.json");
        PrivateDataDirectory.ValidateFile(report);
        var reportBytes = await File.ReadAllBytesAsync(report, token);
        using var original = JsonDocument.Parse(reportBytes);
        var prior = original.RootElement;
        Assert.Equal(failedCommit, prior.GetProperty("commit").GetString());
        Assert.Equal("ActualScopedRepair", prior.GetProperty("stage").GetString());
        Assert.Equal(cycleId, prior.GetProperty("repairCycleId").GetString());
        Assert.Equal(childId, prior.GetProperty("childRunId").GetString());
        Assert.Equal(authHash, prior.GetProperty("authorizationBindingSha256").GetString());
        Assert.True(prior.GetProperty("repairAdmitted").GetBoolean());
        Assert.False(prior.GetProperty("passed").GetBoolean());
        Assert.Equal("Failed", prior.GetProperty("repairJobState").GetString());
        Assert.Equal("MODEL_OUTPUT_REJECTED", prior.GetProperty("repairJobError").GetString());
        var authorization = prior.GetProperty("authorization").GetProperty("binding");
        Assert.Equal(authHash, CanonicalJson.Hash(authorization).Value);
        var model = authorization.GetProperty("coder").GetString()!;
        var digest = authorization.GetProperty("coderDigest").GetString()!;
        Assert.True(Sha256Hex.IsValid(digest));
        PrivateDataDirectory.ValidateFile(ExhaustedReport);
        var exhaustedBytes = await File.ReadAllBytesAsync(ExhaustedReport, token);
        using var exhausted = JsonDocument.Parse(exhaustedBytes);
        Assert.Equal(model, exhausted.RootElement.GetProperty("model").GetString());
        Assert.Equal(digest, exhausted.RootElement.GetProperty("modelDigest").GetString());
        await RequireReplacementHistoryAsync(workspace, commit!, false, token);

        var storage = new SqliteDatabase(CohortHostDirectory(workspace, true));
        storage.ValidateFiles();
        var lockPath = Path.Combine(storage.Directory, NativeOwnerLease.FileName);
        PrivateDataDirectory.ValidateFile(lockPath);
        object result;
        using (var owner = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var connectionString = new SqliteConnectionStringBuilder(storage.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
            await using var connection = new SqliteConnection(connectionString.ToString());
            await connection.OpenAsync(token);
            using var tx = connection.BeginTransaction(deferred: true);
            await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
            await db.Database.UseTransactionAsync(tx, token);
            var target = await ReadRetainedRepairTargetAsync(db, exhausted.RootElement, model, digest, token, afterRepair: true);
            var project = ProjectId.Parse(RetainedRepairProject);
            var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == JobId.Parse(cycleId), token);
            Assert.Equal("engineering.repair", job.Kind);
            Assert.Equal(JobState.Failed, job.State);
            Assert.Equal("MODEL_OUTPUT_REJECTED", job.ErrorCode);
            Assert.Equal(1, job.Attempt);
            Assert.Equal(1, job.MaxAttempts);
            using var payload = JsonDocument.Parse(job.PayloadJson);
            var binding = payload.RootElement.GetProperty("binding").Deserialize<RepairCycleBinding>(CandidatePreparationJson)!;
            Assert.Equal(job.BindingSha256, binding.Digest());
            Assert.Equal(RetainedRepairProject, binding.ProjectId);
            Assert.Equal(RetainedProposalId, binding.ProposalId);
            Assert.Equal(RetainedProposalHash, binding.ProposalSha256);
            Assert.Equal(RetainedRepairRun, binding.ParentRunId);
            Assert.Equal(RetainedParentSource, binding.ParentSourceSha256);
            Assert.Equal(RetainedParentLineage, binding.ParentLineageSha256);
            Assert.Equal(childId, binding.ChildRunId);
            Assert.Equal(model, binding.Model);
            Assert.Equal(digest, binding.ModelDigest);
            Assert.Equal(new[] { "app.js", "index.html" }, binding.AuthorizedPaths);
            var proposal = await db.RepairProposals.AsNoTracking().SingleAsync(p => p.Id == RetainedProposalId, token);
            Assert.Equal(RetainedProposalHash, proposal.SnapshotSha256);
            Assert.Equal(9, proposal.Revision);
            Assert.Equal(proposal.TriageSha256, binding.TriageSha256);
            Assert.Equal(proposal.Revision, binding.TriageRevision);
            var decisions = authorization.GetProperty("decisions").Deserialize<RetainedTriageItem[]>(CandidatePreparationJson)!;
            Assert.Equal(decisions, proposal.Decisions().Select(d =>
                new RetainedTriageItem(d.IssueId, d.Path, d.FindingIndex, d.Classification, d.Rationale)));

            var child = await EfEngineeringVerificationReader.ReadAsync(db, project, childId, token);
            Assert.True(child.LatestSource);
            Assert.Equal(EngineeringRunStatus.Failed, child.State.Run.Status);
            Assert.Equal(EngineeringRunState.RepairFailedPhase, child.State.Run.Phase);
            Assert.False(child.State.HasReviewableSource);
            Assert.Null(child.LineageSha256);
            Assert.Equal(RetainedParentSource, child.State.SourceFingerprint());
            var inheritance = await db.EngineeringSourceInheritance.AsNoTracking().SingleAsync(i => i.RunId == childId, token);
            Assert.Equal(SourceInheritanceKind.Repair, inheritance.Kind);
            Assert.Equal(RetainedRepairRun, inheritance.ParentRunId);
            Assert.Equal(RetainedParentSource, inheritance.SourceSha256);
            Assert.Equal(target.SourceFiles.Select(f => (f.Path, f.Sha256)).OrderBy(f => f.Path, StringComparer.Ordinal),
                child.State.Sources.Select(f => (f.Path, f.Sha256)).OrderBy(f => f.Path, StringComparer.Ordinal));
            Assert.False(await db.EngineeringSourceWrites.AnyAsync(w => w.RunId == childId, token));
            Assert.False(await db.EngineeringSourceProvenance.AnyAsync(p => p.RunId == childId, token));
            Assert.False(await db.RepairRechecks.AnyAsync(r => r.ProjectId == project, token));

            var reference = EngineeringRunState.ReferenceFor(childId, RepairCycleBinding.WorkItemIdFor(RetainedProposalId));
            var leases = await db.InferenceLeases.AsNoTracking().Where(l => l.ProjectId == project && l.ReferenceId == reference)
                .ToListAsync(token);
            Assert.Equal(3, leases.Count);
            Assert.All(leases, lease =>
            {
                Assert.Equal(AgentRole.SoftwareEngineer, lease.Role);
                Assert.Equal(model, lease.Model);
                Assert.Equal(digest, lease.ModelDigest);
                Assert.Equal(RetainedParentSource, lease.SourceSha256);
                Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                Assert.True(Sha256Hex.IsValid(lease.ResponseSha256));
            });
            result = new
            {
                commit,
                failedCommit,
                cycleId,
                childRunId = childId,
                authorizationBindingSha256 = authHash,
                failedReportSha256 = Sha256Hex.Of(reportBytes).Value,
                jobState = job.State.ToString(),
                job.ErrorCode,
                model,
                modelDigest = digest,
                childPhase = child.State.Run.Phase,
                inheritedSourceSha256 = child.State.SourceFingerprint(),
                acceptedTransportResponses = leases.Count,
                inferenceReceipts = leases.OrderBy(l => l.StartedUtc).Select(l => new
                {
                    l.Id,
                    l.ResponseSha256,
                    l.StartedUtc,
                    l.FinishedUtc,
                }).ToArray(),
                specificHistoricalRejectionCategoryAvailable = false,
                childSourceWrites = 0,
                childSourceProvenance = 0,
                rechecks = 0,
                parentAndPriorGenerationsIntact = true,
                generatedSourceExecuted = false,
                executionEnabled = false,
                passed = true,
            };
            await tx.RollbackAsync(token);
        }

        await RequireReplacementHistoryAsync(workspace, commit!, false, token);
        Assert.Equal(Sha256Hex.Of(reportBytes).Value, Sha256Hex.Of(await File.ReadAllBytesAsync(report, token)).Value);
        Assert.Equal(Sha256Hex.Of(exhaustedBytes).Value, Sha256Hex.Of(await File.ReadAllBytesAsync(ExhaustedReport, token)).Value);
        await File.WriteAllTextAsync(output, JsonSerializer.Serialize(result, CandidatePreparationJson), token);
    }
}
