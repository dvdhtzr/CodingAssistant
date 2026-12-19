using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string FailedRetainedCycle = "365bf03d81e4036bbfa6239f7bf8ed36";
    private const string FailedRetainedChild = "6489091988e8f65ab76ff65e46ca1dac";
    private const string ConsumedRetainedAuthorization = "9eb363939f63f09e953715359c9d8d09bf73548808313a483450d7b642d9f9ac";
    private const string RetainedSuccessorVersion = "retained-staged-successor-v1";

    private static string FailedRetainedReport => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CodingAssistant-V8-RetainedRepair", "882854405b2e-3d0ebda9bee941acb0b33216d2205fe3", "private-repair", "repair-result.json");

    private sealed record RetainedSuccessorPreview(string Version, string Commit, StagedRepairSuccessor Origin, RepairCycleBinding FailedBinding,
        string FailedReportSha256, string ExhaustedReportSha256, string Reviewer, string ReviewerDigest,
        string Qa, string QaDigest, string ServerVersion, string Protocol, string[] StagePaths,
        int MaximumRepairAdmissions, int MaximumRecheckAdmissions, bool ExecutionEnabled)
    {
        public string Digest() => CanonicalJson.Hash(this).Value;

        public string Confirmation() => "AUTHORIZE RETAINED STAGED SUCCESSOR " + Digest();
    }

    private static async Task<(RetainedSuccessorPreview Preview, CandidateScopeRejection Target)> CaptureRetainedSuccessorPreviewAsync(
        string workspace, string commit, CancellationToken token)
    {
        await RequireReplacementHistoryAsync(workspace, commit, false, token);
        PrivateDataDirectory.ValidateFile(FailedRetainedReport);
        PrivateDataDirectory.ValidateFile(ExhaustedReport);
        Assert.InRange(new FileInfo(FailedRetainedReport).Length, 1L, 2097152L);
        Assert.InRange(new FileInfo(ExhaustedReport).Length, 1L, 2097152L);
        var failedBytes = await File.ReadAllBytesAsync(FailedRetainedReport, token);
        var exhaustedBytes = await File.ReadAllBytesAsync(ExhaustedReport, token);
        using var failedDocument = JsonDocument.Parse(failedBytes);
        using var exhaustedDocument = JsonDocument.Parse(exhaustedBytes);
        var prior = failedDocument.RootElement;
        var header = exhaustedDocument.RootElement;
        Assert.Equal("882854405b2e1969ac69efcf74ab49f5ac2af9f4", Field(prior, "commit"));
        Assert.Equal("ActualScopedRepair", Field(prior, "stage"));
        Assert.Equal("Failed", Field(prior, "repairJobState"));
        Assert.Equal("MODEL_OUTPUT_REJECTED", Field(prior, "repairJobError"));
        Assert.Equal(FailedRetainedCycle, Field(prior, "repairCycleId"));
        Assert.Equal(FailedRetainedChild, Field(prior, "childRunId"));
        Assert.True(prior.GetProperty("repairAdmitted").GetBoolean());
        Assert.False(prior.GetProperty("passed").GetBoolean());
        Assert.False(prior.GetProperty("executionEnabled").GetBoolean());
        Assert.Equal(ConsumedRetainedAuthorization, Field(prior, "authorizationBindingSha256"));
        var approval = prior.GetProperty("authorization").GetProperty("binding");
        Assert.Equal(ConsumedRetainedAuthorization, CanonicalJson.Hash(approval).Value);
        var model = Field(approval, "coder");
        var digest = Field(approval, "coderDigest");
        Assert.Equal(ExhaustedCommit, Field(header, "commit"));
        Assert.Equal(model, Field(header, "model"));
        Assert.Equal(digest, Field(header, "modelDigest"));
        Assert.Equal("positive:GenerationBudgetCheck", Field(header, "stage"));
        Assert.Equal(3, header.GetProperty("generation").GetInt32());

        var storage = new SqliteDatabase(CohortHostDirectory(workspace, true));
        storage.ValidateFiles();
        var lockPath = Path.Combine(storage.Directory, NativeOwnerLease.FileName);
        PrivateDataDirectory.ValidateFile(lockPath);
        using var owner = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var connectionString = new SqliteConnectionStringBuilder(storage.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
        await using var connection = new SqliteConnection(connectionString.ToString());
        await connection.OpenAsync(token);
        using var tx = connection.BeginTransaction(deferred: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.UseTransactionAsync(tx, token);
        var target = await ReadRetainedRepairTargetAsync(db, header, model, digest, token, afterRepair: true);
        var project = ProjectId.Parse(RetainedRepairProject);
        var captured = await EfRepairCycleStore.CaptureStagedSuccessorAsync(db, project, JobId.Parse(FailedRetainedCycle), token);
        var binding = captured.Binding;
        Assert.Equal(FailedRetainedChild, binding.ChildRunId);
        Assert.Equal(RetainedRepairRun, binding.ParentRunId);
        Assert.Equal(RetainedParentSource, binding.ParentSourceSha256);
        Assert.Equal(RetainedParentLineage, binding.ParentLineageSha256);
        Assert.Equal(RetainedProposalId, binding.ProposalId);
        Assert.Equal(RetainedProposalHash, binding.ProposalSha256);
        Assert.Equal(RetainedReviewId, binding.ReviewId);
        Assert.Equal(model, binding.Model);
        Assert.Equal(digest, binding.ModelDigest);
        Assert.Equal(new[] { "app.js", "index.html" }, binding.AuthorizedPaths);
        var failedSource = await EfEngineeringVerificationReader.ReadAsync(db, project, FailedRetainedChild, token);
        Assert.True(failedSource.LatestSource);
        Assert.Null(failedSource.LineageSha256);
        var proposal = await db.RepairProposals.AsNoTracking().SingleAsync(row => row.ProjectId == project && row.Id == RetainedProposalId, token);
        await EfRepairCycleStore.RequirePinnedProposalAsync(db, proposal, token);
        Assert.Equal(9, proposal.Revision);
        Assert.Equal(binding.TriageSha256, proposal.TriageSha256);
        Assert.Equal(binding.ProposalSha256, proposal.SnapshotSha256);
        Assert.Equal(binding.AuthorizedPaths, proposal.CandidatePaths());
        var decisions = approval.GetProperty("decisions").Deserialize<RetainedTriageItem[]>(CandidatePreparationJson)!;
        Assert.Equal(decisions, proposal.Decisions().Select(d =>
            new RetainedTriageItem(d.IssueId, d.Path, d.FindingIndex, d.Classification, d.Rationale)));
        Assert.False(await db.RepairRechecks.AnyAsync(row => row.ProjectId == project, token));
        var reviewer = Field(approval, "reviewer");
        var reviewerDigest = Field(approval, "reviewerDigest");
        Assert.True(Sha256Hex.IsValid(reviewerDigest));
        Assert.Equal(reviewer, proposal.Snapshot().Model);
        Assert.Equal(reviewerDigest, proposal.Snapshot().ModelDigest);
        var preview = new RetainedSuccessorPreview(RetainedSuccessorVersion, commit, captured.Origin, binding,
            Sha256Hex.Of(failedBytes).Value, Sha256Hex.Of(exhaustedBytes).Value, reviewer, reviewerDigest,
            Field(header, "qaModel"), Field(header, "qaModelDigest"), Field(header, "serverVersion"), StagedRepairProtocol.Version,
            StagedRepairProtocol.OrderedPaths(binding.AuthorizedPaths), 1, 1, false);
        await tx.RollbackAsync(token);
        return (preview, target);
    }

    [Fact]
    public async Task Actual_retained_staged_successor_preparation_or_qualification()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_STAGED_SUCCESSOR") != "1")
        {
            Assert.Skip("Explicit retained staged successor preparation or owner-authorized source-only qualification.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var commit = Environment.GetEnvironmentVariable("CA_V8_COMMIT")!;
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var phase = Environment.GetEnvironmentVariable("CA_V8_STAGED_SUCCESSOR_PHASE")!;
        Assert.Contains(phase, new[] { "Prepare", "Repair" });
        var report = Path.GetFullPath(Environment.GetEnvironmentVariable("CA_V8_REPORT")!);
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(45));
        var token = deadline.Token;
        var timer = Stopwatch.StartNew();
        var facts = new Dictionary<string, object?>
        {
            ["version"] = RetainedSuccessorVersion,
            ["commit"] = commit,
            ["phase"] = phase,
            ["stage"] = "ReadOnlyPreview",
            ["passed"] = false,
            ["repairAuthorized"] = false,
            ["repairAdmitted"] = false,
            ["repairRecheckAdmitted"] = false,
            ["generatedSourceExecuted"] = false,
            ["executionEnabled"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
        };
        async Task SaveAsync()
        {
            facts["elapsedMs"] = timer.ElapsedMilliseconds;
            await File.WriteAllTextAsync(report + ".tmp", JsonSerializer.Serialize(facts, CandidatePreparationJson), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
        }

        try
        {
            await SaveAsync();
            var (preview, target) = await CaptureRetainedSuccessorPreviewAsync(workspace, commit, token);
            facts["preview"] = preview;
            facts["previewSha256"] = preview.Digest();
            facts["confirmation"] = preview.Confirmation();
            if (phase == "Prepare")
            {
                facts["stage"] = "AwaitingExactSuccessorAuthorization";
                facts["passed"] = true;
                return;
            }

            var priorPath = Path.GetFullPath(Environment.GetEnvironmentVariable("CA_V8_STAGED_SUCCESSOR_PREVIEW")!);
            PrivateDataDirectory.ValidateFile(priorPath);
            Assert.InRange(new FileInfo(priorPath).Length, 1L, 2097152L);
            var priorBytes = await File.ReadAllBytesAsync(priorPath, token);
            using var prior = JsonDocument.Parse(priorBytes);
            var previous = prior.RootElement;
            Assert.Equal(commit, Field(previous, "commit"));
            Assert.Equal("Prepare", Field(previous, "phase"));
            Assert.Equal("AwaitingExactSuccessorAuthorization", Field(previous, "stage"));
            Assert.True(previous.GetProperty("passed").GetBoolean());
            Assert.False(previous.GetProperty("repairAuthorized").GetBoolean());
            Assert.False(previous.GetProperty("repairAdmitted").GetBoolean());
            Assert.False(previous.GetProperty("repairRecheckAdmitted").GetBoolean());
            Assert.False(previous.GetProperty("generatedSourceExecuted").GetBoolean());
            Assert.False(previous.GetProperty("executionEnabled").GetBoolean());
            Assert.Equal(preview.Digest(), Field(previous, "previewSha256"));
            Assert.Equal(preview.Digest(), CanonicalJson.Hash(previous.GetProperty("preview")).Value);
            Assert.Equal(preview.Confirmation(), Field(previous, "confirmation"));
            Assert.Equal(preview.Confirmation(), Environment.GetEnvironmentVariable("CA_V8_STAGED_SUCCESSOR_CONFIRMATION"));
            facts["previewReportSha256"] = Sha256Hex.Of(priorBytes).Value;
            facts["stage"] = "AuthorizedModelPins";
            await SaveAsync();
            var defaults = new ModelDefaults();
            var catalog = new OllamaModelCatalog();
            Assert.Equal(preview.FailedBinding.Model, defaults.Coder);
            Assert.Equal(preview.Reviewer, defaults.Reviewer);
            Assert.Equal(preview.Qa, defaults.Qa);
            await RequireSuccessorModelsAsync(preview, catalog, token);

            void Register(IServiceCollection services)
            {
                services.AddSingleton(defaults);
                services.AddSingleton<IModelCatalog>(catalog);
                services.AddSingleton<IChatClientFactory>(provider =>
                    new RetainedTwoFileRepairFactory(provider.GetRequiredService<ILoggerFactory>(), defaults));
            }

            var project = ProjectId.Parse(RetainedRepairProject);
            using (var local = TestHost.Open(CohortHostDirectory(workspace, true), retainDataDirectory: true, qualificationServices: Register))
            {
                var services = local.Services;
                var proposals = services.GetRequiredService<RepairProposalService>();
                var proposal = await proposals.GetAsync(project, RetainedProposalId, token);
                Assert.Equal(preview.FailedBinding.TriageSha256, proposal.TriageSha256);
                Assert.Equal(9, proposal.Revision);
                Assert.False(proposal.SourceWriteAuthorized);
                var repairs = services.GetRequiredService<RepairCycleService>();
                Assert.Equal(FailedRetainedCycle, Assert.Single(await repairs.ListAsync(project, token)).Id);
                facts["repairAuthorized"] = true;
                facts["stage"] = "SuccessorAdmission";
                await SaveAsync();
                var cycle = await repairs.AdmitAsync(project, new RepairCycleRequest(proposal.Id, proposal.ProposalSha256,
                    preview.FailedBinding.AuthorizedPaths, true, StagedProtocol: preview.Protocol,
                    TriageSha256: proposal.TriageSha256, TriageRevision: proposal.Revision,
                    FailedCycleId: preview.Origin.FailedCycleId, SuccessorConfirmation: preview.Origin.Confirmation()), token);
                facts["repairAdmitted"] = true;
                facts["repairCycleId"] = cycle.Id;
                facts["childRunId"] = cycle.RunId;
                facts["stage"] = "ActualStagedRepair";
                await SaveAsync();
                Assert.NotEqual(FailedRetainedCycle, cycle.Id);
                Assert.NotEqual(FailedRetainedChild, cycle.RunId);
                Assert.Equal(preview.Protocol, cycle.StagedProtocol);
                Assert.False(cycle.ExecutionEnabled);
                var jobs = services.GetRequiredService<JobRunner>();
                var job = await jobs.WaitAsync(JobId.Parse(cycle.Id), token);
                facts["repairJobState"] = job.State.ToString();
                facts["repairJobError"] = job.ErrorCode;
                await SaveAsync();
                Assert.Equal(JobState.Succeeded, job.State);
                cycle = await repairs.GetAsync(project, cycle.Id, token);
                facts["stage"] = "ChildProvenanceReadback";
                await SaveAsync();
                var evidence = await CaptureRetainedStagedChildAsync(services, cycle, target, preview.Origin, token);
                facts["childEvidence"] = evidence;
                facts["stage"] = "IndependentSourcePreflight";
                await SaveAsync();
                var preflight = await PreflightRetainedStagedChildAsync(evidence, workspace, token);
                facts["sourcePreflight"] = preflight;
                facts["sourceBuildPreflightPassed"] = preflight.Passed;
                await SaveAsync();
                Assert.True(preflight.Passed);
                await RequireSuccessorModelsAsync(preview, catalog, token);
                var rechecks = services.GetRequiredService<RepairRecheckService>();
                Assert.Null(await rechecks.LatestAsync(project, cycle.Id, token));
                facts["stage"] = "IndependentRepairRecheck";
                await SaveAsync();
                var recheck = await rechecks.AdmitAsync(project, cycle.Id, new RepairRecheckRequest(true), token);
                facts["repairRecheckAdmitted"] = true;
                facts["recheckId"] = recheck.Id;
                await SaveAsync();
                var checkedJob = await jobs.WaitAsync(JobId.Parse(recheck.Id), token);
                facts["recheckJobState"] = checkedJob.State.ToString();
                facts["recheckJobError"] = checkedJob.ErrorCode;
                await SaveAsync();
                Assert.Equal(JobState.Succeeded, checkedJob.State);
                recheck = await rechecks.GetAsync(project, recheck.Id, token);
                facts["recheck"] = recheck;
                await SaveAsync();
                await RequireRetainedRepairRecheckAsync(services, evidence.Binding, cycle.Id, cycle.RunId,
                    evidence.SourceFiles, evidence.StageReceipts[^1].AfterSourceSha256, proposal, recheck, preview.Reviewer, preview.ReviewerDigest, token);
                facts["independentRecheckPassed"] = true;
                facts["stage"] = "HistoricalAndChildReadback";
                await SaveAsync();
                using var exhausted = JsonDocument.Parse(await File.ReadAllBytesAsync(ExhaustedReport, token));
                var retained = await RequireRetainedRepairTargetAsync(services, exhausted.RootElement, preview.FailedBinding.Model,
                    preview.FailedBinding.ModelDigest, token, afterRepair: true, repairCount: 2);
                Assert.Equal(CanonicalJson.Hash(target), CanonicalJson.Hash(retained));
                var reread = await CaptureRetainedStagedChildAsync(services, cycle, target, preview.Origin, token);
                Assert.Equal(CanonicalJson.Hash(evidence), CanonicalJson.Hash(reread));
                facts["historicalSourceReadbackPassed"] = true;
            }

            await RequireReplacementHistoryAsync(workspace, commit, false, token);
            Assert.Equal(preview.FailedReportSha256, Sha256Hex.Of(await File.ReadAllBytesAsync(FailedRetainedReport, token)).Value);
            Assert.Equal(preview.ExhaustedReportSha256, Sha256Hex.Of(await File.ReadAllBytesAsync(ExhaustedReport, token)).Value);
            Assert.Equal(Sha256Hex.Of(priorBytes).Value, Sha256Hex.Of(await File.ReadAllBytesAsync(priorPath, token)).Value);
            await RequireSuccessorModelsAsync(preview, catalog, token);
            facts["stage"] = "CompleteStagedSourceOnlyRepair";
            facts["passed"] = true;
        }
        catch (Exception error)
        {
            facts["failureType"] = error.GetType().FullName;
            if (error is DomainException domain)
            {
                facts["failureCode"] = domain.Error.Code;
            }

            facts["failureSourceFrames"] = new StackTrace(error, true).GetFrames()
                .Where(frame => frame.GetFileName() is { } name && Path.GetFileName(name).StartsWith("Actual", StringComparison.Ordinal))
                .Take(8).Select(frame => new { File = Path.GetFileName(frame.GetFileName()), Line = frame.GetFileLineNumber() }).ToArray();
            throw;
        }
        finally
        {
            await SaveAsync();
        }
    }

    private static async Task RequireSuccessorModelsAsync(RetainedSuccessorPreview preview, OllamaModelCatalog catalog, CancellationToken token)
    {
        Assert.Equal(preview.FailedBinding.ModelDigest, await catalog.DigestAsync(preview.FailedBinding.Model, token));
        Assert.Equal(preview.ReviewerDigest, await catalog.DigestAsync(preview.Reviewer, token));
        Assert.Equal(preview.QaDigest, await catalog.DigestAsync(preview.Qa, token));
        Assert.Equal(preview.ServerVersion, await catalog.ReadAsync(token));
    }
}
