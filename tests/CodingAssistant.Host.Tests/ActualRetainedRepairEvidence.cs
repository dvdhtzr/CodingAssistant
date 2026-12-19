using System.Text.Json;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static async Task<CandidateScopeRejection> RequireRetainedRepairTargetAsync(IServiceProvider services,
        JsonElement header, string model, string digest, CancellationToken token, bool afterRepair = false, int repairCount = 1)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(token);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var target = await ReadRetainedRepairTargetAsync(db, header, model, digest, token, afterRepair, repairCount);
        await transaction.CommitAsync(token);
        return target;
    }

    private static async Task<CandidateScopeRejection> ReadRetainedRepairTargetAsync(AppDbContext db,
        JsonElement header, string model, string digest, CancellationToken token, bool afterRepair, int repairCount = 1)
    {
        var workspace = Path.Combine(Path.GetDirectoryName(ExhaustedReport)!, "private-candidates");
        Assert.Equal(workspace, header.GetProperty("workspace").GetString());
        var rows = header.GetProperty("preflightRejectedGenerations").EnumerateArray().ToArray();
        Assert.Equal(3, rows.Length);
        var projects = new[] { "8eb149644db8c5d44d34a5208faecf92", "bf383d93e6106055d60edbb8353f8d2a", RetainedRepairProject };
        var runs = new[] { "ce27232f260cc4abe0f8608ab823bbd8", "e449aca682906050804a856769ab3291", RetainedRepairRun };
        CandidateScopeRejection? target = null;
        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var generation = i + 1;
            Assert.Equal(generation, row.GetProperty("generation").GetInt32());
            Assert.Equal("positive", row.GetProperty("scenario").GetString());
            Assert.Equal(projects[i], row.GetProperty("projectId").GetString());
            Assert.Equal(runs[i], row.GetProperty("runId").GetString());
            var project = ProjectId.Parse(projects[i]);
            var run = runs[i];
            var name = "positive.generation-" + generation + (i == 0 ? ".review.json" : ".scope-rejected.json");
            Assert.Equal(name, row.GetProperty("reviewFile").GetString());
            var path = Path.Combine(workspace, name);
            PrivateDataDirectory.ValidateFile(path);
            Assert.InRange(new FileInfo(path).Length, 1L, 2097152L);
            var bytes = await File.ReadAllBytesAsync(path, token);
            Assert.Equal(row.GetProperty("reviewFileSha256").GetString(), Sha256Hex.Of(bytes).Value);
            var current = await EfEngineeringVerificationReader.ReadAsync(db, project, run, token);
            current.State.RequireBinding();
            var historicalParent = afterRepair && i == 2;
            Assert.Equal(!historicalParent, current.LatestSource);
            Assert.True(current.State.HasReviewableSource);
            Assert.True(Sha256Hex.IsValid(current.LineageSha256));
            Assert.Equal(EngineeringRunStatus.Generated, current.State.Run.Status);
            Assert.Equal(model, current.State.Run.Model);
            Assert.Equal(2, current.State.Tasks.Count);
            Assert.All(current.State.Tasks, task => Assert.Equal(EngineeringTaskStatus.Completed, task.Status));
            Assert.StartsWith(ReplacementSpecificationPrefix, current.State.Planning.Specification!.Content, StringComparison.Ordinal);
            var outline = current.State.Planning.LatestPlan!.Outline;
            Assert.Equal(QualifiedCalculatorOutline.Tasks.Select(task => task.Id), outline.Tasks.Select(task => task.Id));
            Assert.Equal(QualifiedCalculatorOutline.Tasks.SelectMany(task => task.AcceptanceCriteria),
                outline.Tasks.SelectMany(task => task.AcceptanceCriteria));
            Assert.Equal(historicalParent ? 1 + repairCount : 1, await db.EngineeringRuns.CountAsync(item => item.ProjectId == project, token));
            Assert.False(await db.EngineeringSourceInheritance.AnyAsync(item => item.RunId == run, token));
            Assert.Equal(historicalParent ? repairCount : 0, await db.Jobs.CountAsync(item => item.ProjectId == project && item.Kind == "engineering.repair", token));
            Assert.False(await db.ActivityEvents.AnyAsync(item => item.ProjectId == project && item.Kind == "BehavioralMappingApproved", token));
            var jobId = current.State.Run.JobId ?? throw new InvalidOperationException("Missing initial engineering job.");
            var job = await db.Jobs.AsNoTracking().SingleAsync(item => item.Id == jobId, token);
            Assert.Equal<JobState>(JobState.Succeeded, job.State);
            Assert.Equal<ProjectId?>(project, job.ProjectId);
            Assert.Equal(new[] { "app.js", "index.html" }, current.State.Sources.Select(file => file.Path).Order(StringComparer.Ordinal));

            StaticWebVerificationScopePreview savedScope;
            IReadOnlyList<EngineeringSourceFile> files;
            IReadOnlyList<ActualCandidateSourceReceipt> receipts;
            if (i == 0)
            {
                var package = JsonSerializer.Deserialize<ActualCandidateReviewPackage>(bytes, CandidatePreparationJson)!;
                Assert.Equal(project.Value, package.ProjectId);
                Assert.Equal(run, package.RunId);
                Assert.Equal(row.GetProperty("packageSha256").GetString(), package.PackageSha256);
                Assert.Equal(row.GetProperty("archiveSha256").GetString(), package.ArchiveSha256);
                savedScope = package.Scope;
                files = package.SourceFiles;
                receipts = package.Provenance;
                Assert.Equal(package.ArchiveSha256, StaticWebSourceArchive.Build(current, savedScope.ReviewBindingSha256!).ArchiveSha256);
            }
            else
            {
                var rejected = JsonSerializer.Deserialize<CandidateScopeRejection>(bytes, CandidatePreparationJson)!;
                Assert.Equal(project.Value, rejected.ProjectId);
                Assert.Equal(run, rejected.RunId);
                Assert.Equal(current.State.SourceFingerprint(), rejected.SourceFingerprint);
                Assert.Equal(new[] { "STATIC_SOURCE_PREFLIGHT_HAS_FINDINGS" }, rejected.Scope.Blockers);
                Assert.Equal(new[] { "MISSING_LINKED_ASSET" }, rejected.FindingCodes);
                savedScope = rejected.Scope;
                files = rejected.SourceFiles;
                receipts = rejected.Provenance;
                if (i == 2)
                {
                    target = rejected;
                }
            }

            Assert.Equal(current.State.SourceFingerprint(), row.GetProperty("sourceFingerprint").GetString());
            // Compare the historical snapshot under its original latest-source condition.
            // This reconstruction is evidence only, never a current scope or permission.
            Assert.Equal(CanonicalJson.Hash(savedScope), CanonicalJson.Hash(StaticWebVerificationScope.Preview(current with { LatestSource = true })));
            Assert.Equal(CanonicalJson.Hash(files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()),
                CanonicalJson.Hash(current.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()));
            var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(write => write.RunId == run)
                .OrderBy(write => write.Sequence).ToListAsync(token);
            Assert.Equal(2, writes.Count);
            Assert.Equal(2, receipts.Count);
            Assert.Equal(2, receipts.Select(receipt => receipt.LeaseId).Distinct(StringComparer.Ordinal).Count());
            var fingerprint = SourceFingerprints.OfAny([]);
            for (var w = 0; w < writes.Count; w++)
            {
                var write = writes[w];
                var saved = receipts[w];
                Assert.Equal(saved.LeaseId, write.LeaseId);
                Assert.Equal(saved.Sequence, write.Sequence);
                Assert.Equal(fingerprint, write.BeforeSourceSha256);
                var proof = await db.EngineeringSourceProvenance.AsNoTracking().SingleAsync(item => item.RunId == run &&
                    item.LeaseId == write.LeaseId, token);
                var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(item => item.ProjectId == project &&
                    item.Id == write.LeaseId, token);
                Assert.Equal(AgentRole.SoftwareEngineer, lease.Role);
                Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                Assert.Equal(model, lease.Model);
                Assert.Equal(digest, lease.ModelDigest);
                Assert.Equal(EngineeringRunState.ReferenceFor(run, proof.WorkItemId), lease.ReferenceId);
                Assert.Equal(current.State.Run.PlanSha256, proof.PlanSha256);
                Assert.Equal(write.BeforeSourceSha256, proof.BeforeSourceSha256);
                Assert.Equal(write.BeforeSourceSha256, lease.SourceSha256);
                Assert.Equal(write.AfterSourceSha256, proof.AfterSourceSha256);
                var observed = new ActualCandidateSourceReceipt(write.Sequence, proof.WorkItemId, lease.Id, lease.Model,
                    lease.ModelDigest!, lease.ResponseSha256!, write.BeforeSourceSha256, write.AfterSourceSha256, proof.ChangesSha256);
                Assert.Equal(saved, observed);
                fingerprint = write.AfterSourceSha256;
            }

            Assert.Equal(current.State.SourceFingerprint(), fingerprint);
        }

        return target ?? throw new InvalidOperationException("Exact third generation was not recovered.");
    }
}
