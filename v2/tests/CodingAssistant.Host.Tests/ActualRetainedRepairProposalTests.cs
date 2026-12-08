using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string ExhaustedCommit = "dd64fd6ff9d19d426d2213bf01a15800370ba062";
    private const string RetainedRepairProject = "64073600ac923156eba457128a6d34ff";
    private const string RetainedRepairRun = "b173d806c2b32ffe2694a87738452bfd";
    private const string RetainedRepairVersion = "actual-calculation-journal-retained-repair-v1";

    private static string ExhaustedReport => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CodingAssistant-V8-ActualCandidatePreparation", "dd64fd6ff9d1-1febc8a880ab473cb348f6834c63896f", "candidate-preparation.json");

    // Local review/proposal only. No triage decision, repair admission, source generation,
    // mapping approval, runtime planning or candidate execution is reachable from this test.
    [Fact]
    public async Task Actual_retained_generation_three_prepares_exact_repair_proposal()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_RETAINED_REPAIR_REVIEW") != "1")
        {
            Assert.Skip("Explicit owner-local retained repair source review only.");
            return;
        }

        var triagePreview = Environment.GetEnvironmentVariable("CA_V8_RETAINED_REPAIR_TRIAGE_PREVIEW") == "1";
        Assert.True(OperatingSystem.IsWindows());
        var commit = Environment.GetEnvironmentVariable("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit!);
        var report = Path.GetFullPath(Environment.GetEnvironmentVariable("CA_V8_REPORT")!);
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var project = ProjectId.Parse(RetainedRepairProject);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(30));
        var token = deadline.Token;
        var timer = Stopwatch.StartNew();
        var facts = new Dictionary<string, object?>
        {
            ["version"] = RetainedRepairVersion,
            ["commit"] = commit,
            ["projectId"] = project.Value,
            ["parentRunId"] = RetainedRepairRun,
            ["stage"] = "Inventory",
            ["passed"] = false,
            ["reviewInferenceRequested"] = false,
            ["repairAuthorized"] = false,
            ["repairAdmitted"] = false,
            ["generatedSourceExecuted"] = false,
            ["executionEnabled"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
            ["proposedPaths"] = triagePreview ? new[] { "app.js", "index.html" } : new[] { "index.html" },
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
            facts["stage"] = "OriginalEvidenceReadback";
            await SaveAsync();
            await RequireReplacementHistoryAsync(workspace, commit!, false, token);
            PrivateDataDirectory.ValidateFile(ExhaustedReport);
            Assert.InRange(new FileInfo(ExhaustedReport).Length, 1L, 1048576L);
            var bytes = await File.ReadAllBytesAsync(ExhaustedReport, token);
            using var exhausted = JsonDocument.Parse(bytes);
            var header = exhausted.RootElement;
            Assert.Equal(ExhaustedCommit, header.GetProperty("commit").GetString());
            Assert.Equal(ReplacementCohort, header.GetProperty("cohort").GetString());
            Assert.Equal(OriginalDisposition, header.GetProperty("originalDispositionSha256").GetString());
            Assert.Equal(OriginalCleanup, header.GetProperty("originalCleanupReceiptSha256").GetString());
            Assert.Equal("positive:GenerationBudgetCheck", header.GetProperty("stage").GetString());
            Assert.Equal(3, header.GetProperty("generation").GetInt32());
            Assert.True(header.GetProperty("resumedSourceRevalidated").GetBoolean());
            Assert.True(header.GetProperty("priorRejectedGenerationsRevalidated").GetBoolean());
            Assert.Empty(header.GetProperty("candidates").EnumerateArray());
            foreach (var flag in new[] { "passed", "generatedSourceExecuted", "coverageApproved", "executionPlanPrepared",
                "actualConsentSupplied", "executionEnabled", "runtimeQualified", "productAccepted" })
            {
                Assert.False(header.GetProperty(flag).GetBoolean());
            }

            Assert.Equal(defaults.Coder, header.GetProperty("model").GetString());
            Assert.Equal(defaults.Qa, header.GetProperty("qaModel").GetString());
            var digest = await catalog.DigestAsync(defaults.Coder, token);
            var qaDigest = await catalog.DigestAsync(defaults.Qa, token);
            var reviewerDigest = await catalog.DigestAsync(defaults.Reviewer, token);
            var server = await catalog.ReadAsync(token);
            Assert.True(Sha256Hex.IsValid(digest));
            Assert.True(Sha256Hex.IsValid(qaDigest));
            Assert.True(Sha256Hex.IsValid(reviewerDigest));
            Assert.Equal(header.GetProperty("modelDigest").GetString(), digest);
            Assert.Equal(header.GetProperty("qaModelDigest").GetString(), qaDigest);
            Assert.Equal(header.GetProperty("serverVersion").GetString(), server);
            Assert.Contains(defaults.Reviewer, await catalog.ListAsync(token));
            facts["exhaustedReportSha256"] = Sha256Hex.Of(bytes).Value;
            facts["coderModel"] = defaults.Coder;
            facts["coderDigest"] = digest;
            facts["qaModel"] = defaults.Qa;
            facts["qaDigest"] = qaDigest;
            facts["reviewerModel"] = defaults.Reviewer;
            facts["reviewerDigest"] = reviewerDigest;
            facts["serverVersion"] = server;

            void Register(IServiceCollection services)
            {
                services.AddSingleton(defaults);
                services.AddSingleton<IModelCatalog>(catalog);
                services.AddSingleton<IChatClientFactory>(provider =>
                    new RetainedRepairReviewFactory(provider.GetRequiredService<ILoggerFactory>(), defaults.Reviewer));
            }

            using (var local = TestHost.Open(CohortHostDirectory(workspace, true), retainDataDirectory: true, qualificationServices: Register))
            {
                var services = local.Services;
                facts["stage"] = "RetainedGenerationReadback";
                await SaveAsync();
                var target = await RequireRetainedRepairTargetAsync(services, header, defaults.Coder, digest!, token);
                facts["parentSourceSha256"] = target.SourceFingerprint;
                facts["parentLineageSha256"] = target.Scope.LineageSha256;
                facts["parentPackageFiles"] = target.SourceFiles.Select(file => new { file.Path, file.Sha256 }).ToArray();
                var source = new SourceSnapshot(new SourceSnapshotRun(RetainedRepairRun, "Generated"), target.SourceFiles);
                var findings = StaticWebSourcePreflight.Inspect(source).Findings;
                var missing = Assert.Single(findings);
                Assert.Equal("MISSING_LINKED_ASSET", missing.Code);
                Assert.Equal("index.html", missing.Path);
                Assert.Equal("styles.css", missing.ReferencedPath);
                Assert.NotNull(missing.SourceExcerpt);
                facts["staticFinding"] = missing;
                facts["retainedEvidenceReadbackPassed"] = true;

                var lead = services.GetRequiredService<LeadReviewService>();
                facts["stage"] = "IndependentLeadReview";
                await SaveAsync();
                var review = await lead.LatestAsync(project, token);
                if (review is null)
                {
                    Assert.False(triagePreview, "Retained review must already exist; no new inference in triage preview.");
                    facts["reviewInferenceRequested"] = true;
                    await SaveAsync();
                    review = await lead.StartAsync(project, new StartLeadReviewRequest(RetainedRepairRun, target.SourceFingerprint), token);
                    facts["reviewId"] = review.Id;
                    await SaveAsync();
                    var job = await services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(review.Id), token);
                    facts["reviewJobState"] = job.State.ToString();
                    facts["reviewJobError"] = job.ErrorCode;
                    await SaveAsync();
                    Assert.Equal(JobState.Succeeded, job.State);
                    review = await lead.GetAsync(project, review.Id, token);
                }
                else
                {
                    // A previous interrupted harness may have completed this exact review.
                    // Never replace, rerun or manufacture a failed/stale review.
                    facts["reusedReview"] = true;
                }

                Assert.Equal(RetainedRepairRun, review.RunId);
                Assert.Equal(target.SourceFingerprint, review.SourceSha256);
                Assert.Equal(target.Scope.LineageSha256, review.LineageSha256);
                Assert.Equal(target.Scope.PlanSha256, review.PlanSha256);
                Assert.Equal(defaults.Reviewer, review.Model);
                Assert.Equal(reviewerDigest, review.ModelDigest);
                Assert.Equal("Reviewed", review.State);
                Assert.True(review.Current);
                Assert.False(review.ExecutionEnabled);
                Assert.Equal(new[] { "app.js", "index.html" }, review.Reports.Select(file => file.Path).Order(StringComparer.Ordinal));
                facts["review"] = review;
                facts["stage"] = "ReviewFindingEligibility";
                await SaveAsync();
                var issues = EngineeringIssueProjection.Lead(review.Id, review.Reports, true, true);
                Assert.Contains(issues, item => IsRetainedStyleFinding(item.Finding, missing));
                var proposals = services.GetRequiredService<RepairProposalService>();
                facts["stage"] = "ExactRepairProposal";
                await SaveAsync();
                var proposal = triagePreview
                    ? await proposals.GetAsync(project, RetainedProposalId, token)
                    : await proposals.ProposeAsync(project, new CreateRepairProposalRequest(null, review.Id), token);
                Assert.True(proposal.Current);
                Assert.Equal(review.Id, proposal.Snapshot.ReviewId);
                Assert.Equal(RetainedRepairRun, proposal.Snapshot.RunId);
                Assert.Equal(target.SourceFingerprint, proposal.Snapshot.SourceSha256);
                Assert.Equal(target.Scope.LineageSha256, proposal.Snapshot.LineageSha256);
                Assert.Empty(proposal.Decisions);
                Assert.Empty(proposal.CandidatePaths);
                Assert.False(proposal.SourceWriteAuthorized);
                Assert.False(proposal.ExecutionEnabled);
                var matching = proposal.Snapshot.Findings.Where(item => IsRetainedStyleFinding(item.Finding, missing))
                    .Select(item => new { item.IssueId, item.Reference.Path, item.Reference.FindingIndex }).ToArray();
                Assert.NotEmpty(matching);
                facts["proposal"] = proposal;
                facts["matchingStaticFindingReferences"] = matching;
                facts["ownerTriageRequired"] = true;
                facts["exactRepairAuthorizationRequired"] = true;
                if (triagePreview)
                {
                    var preview = PreviewRetainedTriage(proposal, target, commit!, defaults.Coder, digest!, defaults.Reviewer, reviewerDigest!);
                    facts["triagePreview"] = preview;
                    facts["reviewInferenceRequested"] = false;
                }

                await SaveAsync();

                facts["stage"] = "PostReviewReadback";
                await SaveAsync();
                var recaptured = await RequireRetainedRepairTargetAsync(services, header, defaults.Coder, digest!, token);
                Assert.Equal(target.SourceFingerprint, recaptured.SourceFingerprint);
                Assert.Equal(target.Scope.LineageSha256, recaptured.Scope.LineageSha256);
                var reread = await proposals.GetAsync(project, proposal.Id, token);
                Assert.Equal(proposal.ProposalSha256, reread.ProposalSha256);
                Assert.Equal(proposal.TriageSha256, reread.TriageSha256);
                Assert.Equal(proposal.Revision, reread.Revision);
                Assert.True(reread.Current);
                Assert.Empty(reread.Decisions);
            }

            await RequireReplacementHistoryAsync(workspace, commit!, false, token);
            Assert.Equal(Sha256Hex.Of(bytes).Value, Sha256Hex.Of(await File.ReadAllBytesAsync(ExhaustedReport, token)).Value);
            Assert.Equal(digest, await catalog.DigestAsync(defaults.Coder, token));
            Assert.Equal(qaDigest, await catalog.DigestAsync(defaults.Qa, token));
            Assert.Equal(reviewerDigest, await catalog.DigestAsync(defaults.Reviewer, token));
            Assert.Equal(server, await catalog.ReadAsync(token));
            facts["stage"] = triagePreview ? "AwaitingExactTwoFileAuthorization" : "AwaitingOwnerTriageAndRepairAuthorization";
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

    private static bool IsRetainedStyleFinding(EngineeringFinding finding, StaticWebPreflightFinding missing) =>
        finding.Path == "index.html" && finding.Origin == AgentRole.LeadSoftwareEngineer.ToString() &&
        missing is { Code: "MISSING_LINKED_ASSET", Path: "index.html", ReferencedPath: "styles.css" } &&
        finding.SourceExcerpt is { Length: > 0 } excerpt && excerpt.Contains("styles.css", StringComparison.Ordinal) &&
        missing.SourceExcerpt is { } literal && literal.Contains(excerpt, StringComparison.Ordinal);

    [Theory]
    [InlineData("index.html", "href=\"styles.css\"", "styles.css", true)]
    [InlineData("app.js", "href=\"styles.css\"", "styles.css", false)]
    [InlineData("index.html", "href=\"missing.css\"", "styles.css", false)]
    [InlineData("index.html", "href=\"styles.css\"", "other.css", false)]
    [InlineData("index.html", "style", "styles.css", false)]
    public void Retained_repair_requires_literal_review_evidence_on_the_exact_missing_asset(string path, string excerpt,
        string referencedPath, bool expected)
    {
        var finding = new EngineeringFinding(AgentRole.LeadSoftwareEngineer.ToString(), path, new string('a', 64),
            "Major", "Correctness", 1, "Local asset is absent", excerpt, "Remove dangling reference", null, null, excerpt);
        var missing = new StaticWebPreflightFinding("MISSING_LINKED_ASSET", "Error", "index.html",
            "Referenced asset is not saved", "<link rel=\"stylesheet\" href=\"styles.css\">", referencedPath);
        Assert.Equal(expected, IsRetainedStyleFinding(finding, missing));
    }

    private sealed class RetainedRepairReviewFactory(ILoggerFactory logs, string model) : IChatClientFactory
    {
        public IChatClient Create(string requested, AgentPurpose purpose)
        {
            if (requested != model || purpose != AgentPurpose.LeadSoftwareEngineer)
            {
                throw new InvalidOperationException("Only the selected local Lead Software Engineer is admitted.");
            }

            return new OllamaChatClient(model, purpose, logs.CreateLogger<OllamaChatClient>());
        }
    }
}
