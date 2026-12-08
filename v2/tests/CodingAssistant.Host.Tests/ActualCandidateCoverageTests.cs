using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    // This is the exact owner-validated source-preparation implementation, not the
    // commit of this later review harness. Never accept a regenerated substitute.
    private const string AcceptedCandidatePreparationCommit = "31dca3efe64310d042d7903be1bba31d714e0237";

    [Fact]
    public async Task Actual_QA_reviews_retained_candidates_without_execution()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_ACTUAL_CANDIDATE_COVERAGE") != "1")
        {
            Assert.Skip("Explicit owner-local candidate coverage review only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing qualification input: " + key);
        var original = Path.GetFullPath(Required("CA_V8_PREPARATION_REPORT"));
        var workspace = Path.Combine(Path.GetDirectoryName(original)!, "private-candidates");
        var replacement = IsReplacementCohort;
        var preparationCommit = replacement ? Required("CA_V8_COMMIT") : AcceptedCandidatePreparationCommit;
        var hostDirectory = CohortHostDirectory(workspace, replacement);
        Assert.True(Directory.Exists(workspace) && Directory.Exists(hostDirectory));
        PrivateDataDirectory.Ensure(workspace);
        PrivateDataDirectory.Ensure(hostDirectory);
        var report = Path.GetFullPath(Required("CA_V8_REPORT"));
        Assert.Equal(workspace, Path.GetDirectoryName(report));
        Assert.False(File.Exists(report));
        Assert.False(File.Exists(report + ".tmp"));
        var mappingConfirmations = JsonSerializer.Deserialize<string[]>(Required("CA_V8_MAPPING_CONFIRMATIONS"), CandidatePreparationJson)!;
        var decisions = JsonSerializer.Deserialize<string[]>(Required("CA_V8_DISCREPANCY_CONFIRMATIONS"), CandidatePreparationJson)!;
        Assert.Equal(2, mappingConfirmations.Length);
        Assert.Equal(2, mappingConfirmations.Distinct(StringComparer.Ordinal).Count());
        Assert.InRange(decisions.Length, 0, 14);
        Assert.Equal(decisions.Length, decisions.Distinct(StringComparer.Ordinal).Count());
        Assert.All(decisions, d =>
        {
            const string prefix = "ACCEPT MATCHED EVIDENCE ";
            Assert.StartsWith(prefix, d, StringComparison.Ordinal);
            Assert.True(Sha256Hex.IsValid(d[prefix.Length..]));
        });
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(90));
        var token = deadline.Token;
        var timer = Stopwatch.StartNew();
        var results = new List<object>();
        var facts = new Dictionary<string, object?>
        {
            ["passed"] = false,
            ["classification"] = "OWNER_LOCAL_ACTUAL_CANDIDATE_COVERAGE_NO_EXECUTION",
            ["commit"] = Required("CA_V8_COMMIT"),
            ["preparationCommit"] = preparationCommit,
            ["stage"] = "Readback",
            ["candidates"] = results,
            ["generatedSourceExecuted"] = false,
            ["sourceRegenerated"] = false,
            ["executionPlanPrepared"] = false,
            ["actualConsentSupplied"] = false,
            ["executionEnabled"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
        };
        async Task SaveAsync()
        {
            facts["elapsedMs"] = timer.ElapsedMilliseconds;
            await File.WriteAllTextAsync(report + ".tmp", JsonSerializer.Serialize(facts, CandidatePreparationJson), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
            PrivateDataDirectory.ValidateFile(report);
        }

        try
        {
            await SaveAsync();
            using var originalDocument = JsonDocument.Parse(await File.ReadAllBytesAsync(original, token));
            var header = originalDocument.RootElement;
            Assert.Equal(preparationCommit, header.GetProperty("commit").GetString());
            Assert.Equal("OWNER_LOCAL_ACTUAL_SOURCE_PREPARATION_NO_EXECUTION", header.GetProperty("classification").GetString());
            Assert.Equal(CandidatePreparationVersion, header.GetProperty("version").GetString());
            if (replacement)
            {
                Assert.Equal(ReplacementCohort, header.GetProperty("cohort").GetString());
                Assert.True(header.GetProperty("sourceBuildPreflightPassed").GetBoolean());
                Assert.True(header.GetProperty("originalEvidenceReadbackPassed").GetBoolean());
            }
            Assert.True(header.GetProperty("passed").GetBoolean());
            Assert.Equal("Complete", header.GetProperty("stage").GetString());
            Assert.True(header.GetProperty("restartReadbackPassed").GetBoolean());
            Assert.False(header.GetProperty("generatedSourceExecuted").GetBoolean());
            Assert.False(header.GetProperty("actualConsentSupplied").GetBoolean());
            Assert.False(header.GetProperty("coverageApproved").GetBoolean());
            Assert.Equal(workspace, header.GetProperty("workspace").GetString());
            var summaries = header.GetProperty("candidates").Deserialize<ActualCandidateSummary[]>(CandidatePreparationJson)!;
            Assert.Equal(2, summaries.Length);
            Assert.Equal(new[] { "negative-history-persistence", "positive" },
                summaries.Select(s => s.Scenario).Order(StringComparer.Ordinal));
            Assert.Equal(2, summaries.Select(s => s.ProjectId).Distinct().Count());
            Assert.Equal(2, summaries.Select(s => s.RunId).Distinct().Count());
            Assert.Equal(2, summaries.Select(s => s.SourceSha256).Distinct().Count());
            var packages = new List<ActualCandidateReviewPackage>();
            foreach (var summary in summaries)
            {
                Assert.Equal(summary.Scenario + ".review.json", summary.ReviewFile);
                var file = Path.Combine(workspace, summary.ReviewFile);
                Assert.True(File.Exists(file));
                PrivateDataDirectory.ValidateFile(file);
                var bytes = await File.ReadAllBytesAsync(file, token);
                Assert.InRange(bytes.Length, 1, 2 * 1024 * 1024);
                Assert.Equal(summary.ReviewFileSha256, Sha256Hex.Of(bytes).Value);
                var package = JsonSerializer.Deserialize<ActualCandidateReviewPackage>(bytes, CandidatePreparationJson)!;
                Assert.Equal(summary.PackageSha256, package.PackageSha256);
                Assert.Equal(preparationCommit, package.Commit);
                Assert.Equal(CandidatePreparationVersion, package.Version);
                Assert.Equal(summary.Scenario, package.Scenario);
                Assert.Equal(summary.ProjectId, package.ProjectId);
                Assert.Equal(summary.RunId, package.RunId);
                Assert.Equal(summary.ExpectedOutcome, package.ExpectedOutcome);
                Assert.Equal(summary.SourceSha256, package.Scope.SourceFingerprint);
                Assert.Equal(summary.LineageSha256, package.Scope.LineageSha256);
                Assert.Equal(summary.ArchiveSha256, package.ArchiveSha256);
                Assert.Equal(summary.MappingApprovalSha256, package.Mapping.ApprovalSha256);
                Assert.Equal(defaults.Coder, package.Model);
                Assert.Equal(defaults.Qa, package.QaModel);
                Assert.Equal(Path.GetFullPath(Required("CA_V8_REPO")), package.BinderPins.RepositoryRoot);
                Assert.Contains(package.Mapping.Confirmation, mappingConfirmations);
                if (replacement)
                {
                    await RequireSourcePreflightAsync(package, file, token);
                }

                packages.Add(package);
            }

            Assert.Equal(2, packages.Select(p => p.Mapping.Confirmation).Distinct().Count());
            var first = packages[0];
            Assert.Equal(first.ModelDigest, packages[1].ModelDigest);
            Assert.Equal(first.QaModelDigest, packages[1].QaModelDigest);
            Assert.Equal(first.ServerVersion, packages[1].ServerVersion);
            Assert.Equal(CanonicalJson.Hash(first.BinderPins), CanonicalJson.Hash(packages[1].BinderPins));
            Assert.Equal(first.HistoricalReceiptNames, packages[1].HistoricalReceiptNames);
            Assert.Equal(first.ModelDigest, await catalog.DigestAsync(defaults.Coder, token));
            Assert.Equal(first.QaModelDigest, await catalog.DigestAsync(defaults.Qa, token));
            Assert.Equal(first.ServerVersion, await catalog.ReadAsync(token));
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
                JsonSerializer.Serialize(first.BinderPins, CandidatePreparationJson));
            void Register(IServiceCollection services)
            {
                services.AddSingleton(defaults);
                services.AddSingleton<IModelCatalog>(catalog);
                // There is no SE or scripted-chat fallback in this review run.
                services.AddSingleton<IChatClientFactory>(provider =>
                    new ActualQaFactory(provider.GetRequiredService<ILoggerFactory>(), defaults.Qa));
            }

            if (replacement)
            {
                await RequireReplacementHistoryAsync(workspace, preparationCommit, false, token);
                facts["cohort"] = ReplacementCohort;
                facts["originalEvidenceReadbackPassed"] = true;
            }

            using var local = TestHost.Open(hostDirectory, retainDataDirectory: true, qualificationServices: Register);
            var services = local.Services;
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            async Task RequireNoDispatchAsync()
            {
                await using var db = await contexts.CreateDbContextAsync(token);
                Assert.Equal(replacement ? 3 : 0, await db.NativePilotAdmissions.CountAsync(token));
                Assert.Equal(replacement ? 2 : 0, await db.NativeDispatchObligations.CountAsync(token));
                Assert.Equal(replacement ? 1 : 0, await db.NativeCleanupReceipts.CountAsync(token));
                Assert.False(await db.NativePilotAttempts.AnyAsync(a => a.CleanupPending, token));
            }

            await RequireNoDispatchAsync();
            // Validate both original packages against the authoritative retained DB
            // before either approval or new QA inference is admitted.
            foreach (var package in packages)
            {
                var current = await CaptureActualCandidateAsync(services, package.Scenario, ProjectId.Parse(package.ProjectId),
                    package.RunId, package.Commit, package.Model, package.ModelDigest, package.QaModel, package.QaModelDigest,
                    package.ServerVersion, package.BinderPins, package.HistoricalReceiptNames.ToArray(), token);
                Assert.Equal(package.PackageSha256, current.PackageSha256);
            }

            var mappings = services.GetRequiredService<IBehavioralMappingStore>();
            var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
            var reviews = new List<(ActualCandidateReviewPackage Package, BehavioralAdvisoryView Review)>();
            foreach (var package in packages)
            {
                var project = ProjectId.Parse(package.ProjectId);
                facts["stage"] = package.Scenario + ":OwnerMappingApproval";
                await SaveAsync();
                // This string came from the owner, not from the proposal itself.
                var confirmation = Assert.Single(mappingConfirmations, c => c == package.Mapping.Confirmation);
                var approved = await mappings.ApproveAsync(project, new(package.MappingRequest, confirmation), token);
                Assert.True(approved.MappingApproved);
                Assert.Equal(package.Mapping.ApprovalSha256, approved.Id);
                facts["stage"] = package.Scenario + ":ActualQA";
                await SaveAsync();
                var started = await advisory.StartAsync(project, approved.Id, token);
                facts["activeAdvisoryId"] = started.Id;
                await SaveAsync();
                // StartAsync is idempotent for a mapping, including interrupted or
                // failed jobs. Never create a replacement to obtain a better verdict.
                var completed = await services.GetRequiredService<JobRunner>().WaitAsync(JobId.Parse(started.Id), token);
                facts["lastJobState"] = completed.State.ToString();
                facts["lastJobError"] = completed.ErrorCode;
                await SaveAsync();
                Assert.Equal(JobState.Succeeded, completed.State);
                var review = await advisory.GetAsync(project, started.Id, token);
                Assert.True(review.Current);
                Assert.Equal(package.QaModel, review.Model);
                Assert.Equal(package.QaModelDigest, review.ModelDigest);
                Assert.Equal(7, review.Criteria.Count);
                Assert.Equal(7, review.Criteria.Select(c => c.OriginalReceipt.LeaseId).Distinct().Count());
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    foreach (var criterion in review.Criteria)
                    {
                        var receipt = criterion.OriginalReceipt;
                        var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(l =>
                            l.Id == receipt.LeaseId && l.ProjectId == project, token);
                        Assert.Equal(AgentRole.QaEngineer, lease.Role);
                        Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                        Assert.Equal(package.QaModelDigest, lease.ModelDigest);
                        Assert.Equal(receipt.ResponseSha256, lease.ResponseSha256);
                    }
                }

                reviews.Add((package, review));
                results.Add(new { package.Scenario, package.ProjectId, package.RunId, package.PackageSha256, Review = review });
                await SaveAsync();
            }

            // Check all submitted discrepancy decisions against the exact real QA
            // receipts before persisting any of them. Missing decisions stay pending.
            var known = reviews.SelectMany(r => r.Review.Criteria)
                .Where(c => c.Discrepancy is not null).Select(c => c.Discrepancy!.Confirmation).ToArray();
            Assert.All(decisions, d => Assert.Contains(d, known));
            results.Clear();
            var pending = 0;
            var nativePreviews = 0;
            foreach (var (package, initial) in reviews)
            {
                var project = ProjectId.Parse(package.ProjectId);
                var review = initial;
                foreach (var criterion in initial.Criteria.Where(c => c.Discrepancy is not null && c.OwnerDecision is null))
                {
                    var discrepancy = criterion.Discrepancy!;
                    var confirmation = decisions.SingleOrDefault(d => d == discrepancy.Confirmation);
                    if (confirmation is not null)
                    {
                        review = await advisory.ResolveAsync(project, review.Id, discrepancy.DiscrepancySha256, confirmation, token);
                    }
                }

                Assert.Equal(initial.Criteria.Select(c => c.OriginalReceipt), review.Criteria.Select(c => c.OriginalReceipt));
                var unresolved = review.Criteria.Count(c => c.Discrepancy is not null && c.OwnerDecision is null);
                pending += unresolved;
                if (unresolved > 0)
                {
                    results.Add(new { package.Scenario, package.ProjectId, package.RunId, package.PackageSha256, Review = review, Pending = unresolved });
                    await SaveAsync();
                    continue;
                }

                Assert.True(review.ReadyForCoverageIntegration);
                facts["stage"] = package.Scenario + ":SealAndNativePreview";
                await SaveAsync();
                var authority = await advisory.SealAsync(project, review.Id, token);
                Assert.Equal(package.Scope.SourceFingerprint, authority.SourceSha256);
                Assert.Equal(package.Scope.LineageSha256, authority.LineageSha256);
                using var session = await NativeEvaluationPlanningSession.OpenAsync(contexts,
                    services.GetRequiredService<IBehavioralContractInspector>(), defaults,
                    services.GetRequiredService<INativeEvaluationPlanning>(), services.GetRequiredService<INativeEvaluationInspector>(),
                    TimeProvider.System, project, package.RunId, review.Id, package.BinderPins,
                    services.GetRequiredService<IBehavioralAssertionProjector>(), token);
                Assert.Equal(authority.AuthoritySha256, session.Identity.CoverageAuthoritySha256);
                Assert.Equal(package.ArchiveSha256, session.Identity.ArchiveSha256);
                Assert.Equal(package.ArchiveBindingSha256, session.Identity.ArchiveBindingSha256);
                // Do not stage a Previewed row which would be interrupted on restart.
                // The next owner-local session must independently reconstruct this identity.
                results.Add(new
                {
                    package.Scenario,
                    package.ProjectId,
                    package.RunId,
                    package.PackageSha256,
                    Review = review,
                    Pending = 0,
                    Authority = authority,
                    NativeIdentity = session.Identity,
                    NativeReviewConfirmation = "REVIEW EVALUATION " + session.Identity.ReviewSha256,
                });
                nativePreviews++;
                await SaveAsync();
            }

            await RequireNoDispatchAsync();
            Assert.Equal(first.ModelDigest, await catalog.DigestAsync(defaults.Coder, token));
            Assert.Equal(first.QaModelDigest, await catalog.DigestAsync(defaults.Qa, token));
            Assert.Equal(first.ServerVersion, await catalog.ReadAsync(token));
            facts["pendingDiscrepancies"] = pending;
            facts["nativePreviewCount"] = nativePreviews;
            facts["stage"] = "Complete";
            facts["passed"] = true;
        }
        catch (Exception error)
        {
            facts["failureType"] = error.GetType().FullName;
            if (error is DomainException domain)
            {
                facts["failureCode"] = domain.Error.Code;
            }

            throw;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
            await SaveAsync();
        }
    }
}
