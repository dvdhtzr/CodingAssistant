using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string ValidatedTriageCommit = "ea46f2f51fa497c624188facde944a92f9dde2d5";

    [Fact]
    public async Task Actual_retained_two_file_repair_and_recheck_without_execution()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_RETAINED_TWO_FILE_REPAIR") != "1")
        {
            Assert.Skip("Explicit owner-local, exact retained source repair only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing retained repair input: " + key);
        var commit = Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var confirmation = Required("CA_V8_RETAINED_REPAIR_CONFIRMATION");
        var previewPath = Path.GetFullPath(Required("CA_V8_RETAINED_TRIAGE_REPORT"));
        var report = Path.GetFullPath(Required("CA_V8_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(45));
        var token = deadline.Token;
        var timer = Stopwatch.StartNew();
        var facts = new Dictionary<string, object?>
        {
            ["version"] = "retained-two-file-repair-result-v1",
            ["commit"] = commit,
            ["projectId"] = RetainedRepairProject,
            ["parentRunId"] = RetainedRepairRun,
            ["stage"] = "OwnerAuthorizationReadback",
            ["passed"] = false,
            ["repairAuthorized"] = false,
            ["repairAdmitted"] = false,
            ["repairRecheckAdmitted"] = false,
            ["sourceBuildPreflightPassed"] = false,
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
            PrivateDataDirectory.ValidateFile(previewPath);
            Assert.InRange(new FileInfo(previewPath).Length, 1L, 2097152L);
            var previewBytes = await File.ReadAllBytesAsync(previewPath, token);
            using var prior = JsonDocument.Parse(previewBytes);
            var preview = prior.RootElement;
            Assert.Equal(ValidatedTriageCommit, preview.GetProperty("commit").GetString());
            Assert.Equal(RetainedRepairVersion, preview.GetProperty("version").GetString());
            Assert.Equal("AwaitingExactTwoFileAuthorization", preview.GetProperty("stage").GetString());
            Assert.True(preview.GetProperty("passed").GetBoolean());
            foreach (var flag in new[] { "repairAuthorized", "repairAdmitted", "reviewInferenceRequested",
                "generatedSourceExecuted", "executionEnabled", "runtimeQualified", "productAccepted" })
            {
                Assert.False(preview.GetProperty(flag).GetBoolean());
            }

            var expected = preview.GetProperty("triagePreview");
            var hash = CanonicalJson.Hash(expected.GetProperty("binding")).Value;
            Assert.Equal(hash, expected.GetProperty("bindingSha256").GetString());
            Assert.Equal("AUTHORIZE RETAINED TWO-FILE REPAIR " + hash, confirmation);
            Assert.Equal(confirmation, expected.GetProperty("confirmation").GetString());
            facts["authorizationBindingSha256"] = hash;
            facts["validatedTriageCommit"] = ValidatedTriageCommit;
            facts["validatedTriageReportSha256"] = Sha256Hex.Of(previewBytes).Value;
            facts["authorization"] = expected.Clone();
            await SaveAsync();

            await RequireReplacementHistoryAsync(workspace, commit, false, token);
            PrivateDataDirectory.ValidateFile(ExhaustedReport);
            var exhaustedBytes = await File.ReadAllBytesAsync(ExhaustedReport, token);
            Assert.Equal(preview.GetProperty("exhaustedReportSha256").GetString(), Sha256Hex.Of(exhaustedBytes).Value);
            using var exhausted = JsonDocument.Parse(exhaustedBytes);
            var header = exhausted.RootElement;
            Assert.Equal(ExhaustedCommit, header.GetProperty("commit").GetString());
            Assert.Equal("positive:GenerationBudgetCheck", header.GetProperty("stage").GetString());
            Assert.Equal(3, header.GetProperty("generation").GetInt32());
            var defaults = new ModelDefaults();
            var catalog = new OllamaModelCatalog();
            var digest = await catalog.DigestAsync(defaults.Coder, token);
            var reviewerDigest = await catalog.DigestAsync(defaults.Reviewer, token);
            var qaDigest = await catalog.DigestAsync(defaults.Qa, token);
            var server = await catalog.ReadAsync(token);
            Assert.True(Sha256Hex.IsValid(digest));
            Assert.True(Sha256Hex.IsValid(reviewerDigest));
            Assert.True(Sha256Hex.IsValid(qaDigest));
            Assert.Equal(preview.GetProperty("coderDigest").GetString(), digest);
            Assert.Equal(preview.GetProperty("reviewerDigest").GetString(), reviewerDigest);
            Assert.Equal(preview.GetProperty("qaDigest").GetString(), qaDigest);
            Assert.Equal(preview.GetProperty("serverVersion").GetString(), server);
            Assert.Equal(header.GetProperty("modelDigest").GetString(), digest);
            Assert.Equal(header.GetProperty("qaModelDigest").GetString(), qaDigest);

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
                facts["stage"] = "ExactLiveProposalReadback";
                await SaveAsync();
                var target = await RequireRetainedRepairTargetAsync(services, header, defaults.Coder, digest!, token);
                var proposals = services.GetRequiredService<RepairProposalService>();
                var proposal = await proposals.GetAsync(project, RetainedProposalId, token);
                Assert.True(proposal.Current);
                Assert.False(proposal.SourceWriteAuthorized);
                var livePreview = JsonSerializer.SerializeToElement(
                    PreviewRetainedTriage(proposal, target, ValidatedTriageCommit, defaults.Coder, digest!, defaults.Reviewer, reviewerDigest!),
                    CandidatePreparationJson);
                Assert.Equal(CanonicalJson.Hash(expected), CanonicalJson.Hash(livePreview));
                var decisions = livePreview.GetProperty("binding").GetProperty("decisions")
                    .Deserialize<RetainedTriageItem[]>(CandidatePreparationJson)!;
                Assert.Equal(9, decisions.Length);
                string[] paths = ["app.js", "index.html"];
                var repairs = services.GetRequiredService<RepairCycleService>();
                Assert.Empty(await repairs.ListAsync(project, token));
                facts["repairAuthorized"] = true;
                facts["stage"] = "OwnerApprovedTriage";
                await SaveAsync();

                foreach (var decision in decisions)
                {
                    proposal = await proposals.ClassifyAsync(project, proposal.Id,
                        new ClassifyRepairFindingRequest(RetainedProposalHash, proposal.Revision, decision.Path,
                            decision.Index, decision.Classification, decision.Rationale), token);
                    Assert.True(proposal.Current);
                    facts["triageRevision"] = proposal.Revision;
                    await SaveAsync();
                }

                Assert.Equal(decisions.Length, proposal.Revision);
                Assert.Equal(paths, proposal.CandidatePaths);
                Assert.Equal(decisions, proposal.Decisions.Select(d =>
                    new RetainedTriageItem(d.IssueId, d.Path, d.FindingIndex, d.Classification, d.Rationale)));
                facts["classifiedProposal"] = proposal;
                facts["stage"] = "ScopedRepairAdmission";
                await SaveAsync();
                Assert.Empty(await repairs.ListAsync(project, token));
                var cycle = await repairs.AdmitAsync(project,
                    new RepairCycleRequest(proposal.Id, proposal.ProposalSha256, paths, true), token);
                facts["repairAdmitted"] = true;
                facts["repairCycleId"] = cycle.Id;
                facts["childRunId"] = cycle.RunId;
                facts["stage"] = "ActualScopedRepair";
                await SaveAsync();
                Assert.Equal(RetainedRepairRun, cycle.ParentRunId);
                Assert.Equal(RetainedParentSource, cycle.ParentSourceSha256);
                Assert.Equal(paths, cycle.Paths);
                Assert.Equal(defaults.Coder, cycle.Model);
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
                var evidence = await CaptureRetainedRepairChildAsync(services, proposal, cycle, target, defaults.Coder, digest!, token);
                facts["childEvidence"] = evidence;
                facts["stage"] = "IndependentSourcePreflight";
                await SaveAsync();
                var preflight = await PreflightRetainedRepairAsync(evidence, workspace, token);
                facts["sourcePreflight"] = preflight;
                facts["sourceBuildPreflightPassed"] = preflight.Passed;
                await SaveAsync();
                Assert.True(preflight.Passed);

                facts["stage"] = "IndependentRepairRecheck";
                await SaveAsync();
                var rechecks = services.GetRequiredService<RepairRecheckService>();
                Assert.Null(await rechecks.LatestAsync(project, cycle.Id, token));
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
                await RequireRetainedRepairRecheckAsync(services, evidence, proposal, recheck, defaults.Reviewer, reviewerDigest!, token);
                facts["independentRecheckPassed"] = true;
                facts["stage"] = "HistoricalAndChildReadback";
                await SaveAsync();
                var parent = await RequireRetainedRepairTargetAsync(services, header, defaults.Coder, digest!, token, afterRepair: true);
                Assert.Equal(CanonicalJson.Hash(target), CanonicalJson.Hash(parent));
                var reread = await CaptureRetainedRepairChildAsync(services, proposal, cycle, target, defaults.Coder, digest!, token);
                Assert.Equal(CanonicalJson.Hash(evidence), CanonicalJson.Hash(reread));
                Assert.Single(await repairs.ListAsync(project, token));
                facts["historicalSourceReadbackPassed"] = true;
            }

            await RequireReplacementHistoryAsync(workspace, commit, false, token);
            Assert.Equal(Sha256Hex.Of(previewBytes).Value, Sha256Hex.Of(await File.ReadAllBytesAsync(previewPath, token)).Value);
            Assert.Equal(Sha256Hex.Of(exhaustedBytes).Value, Sha256Hex.Of(await File.ReadAllBytesAsync(ExhaustedReport, token)).Value);
            Assert.Equal(digest, await catalog.DigestAsync(defaults.Coder, token));
            Assert.Equal(reviewerDigest, await catalog.DigestAsync(defaults.Reviewer, token));
            Assert.Equal(qaDigest, await catalog.DigestAsync(defaults.Qa, token));
            Assert.Equal(server, await catalog.ReadAsync(token));
            facts["stage"] = "CompleteSourceOnlyRepair";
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

    [Fact]
    public void Retained_repair_authorization_report_survives_document_disposal()
    {
        var facts = new Dictionary<string, object?>();
        using (var document = JsonDocument.Parse("""{"bindingSha256":"example"}"""))
        {
            facts["authorization"] = document.RootElement.Clone();
        }

        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(facts, CandidatePreparationJson));
        Assert.Equal("example", serialized.RootElement.GetProperty("authorization").GetProperty("bindingSha256").GetString());
    }

    private sealed class RetainedTwoFileRepairFactory(ILoggerFactory logs, ModelDefaults defaults) : IChatClientFactory
    {
        public IChatClient Create(string requested, AgentPurpose purpose)
        {
            if (!(requested == defaults.Coder && purpose == AgentPurpose.SoftwareEngineer) &&
                !(requested == defaults.Reviewer && purpose == AgentPurpose.LeadSoftwareEngineer))
            {
                throw new InvalidOperationException("Only the pinned local repair and Lead recheck roles are admitted.");
            }

            return new OllamaChatClient(requested, purpose, logs.CreateLogger<OllamaChatClient>());
        }
    }
}
