using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D11AcceptedQaCommit = "cbeeba1f65bbdc8f25037b0b364c5af22c88ce89";
    private const string D11AcceptedQaBinding = "c3fb8674f35179aeca025ff101aa8512404f58716905c5a8dd8e0446bea227c6";

    private sealed record D11AdjudicationIdentity(string Scenario, string ReviewId, string ReviewBindingSha256,
        string DiscrepancySha256, string OriginalReceiptSha256)
    {
        public string Confirmation => "ACCEPT MATCHED EVIDENCE " + DiscrepancySha256;
    }

    private static readonly D11AdjudicationIdentity[] D11Adjudications =
    [
        new("positive", "2a72a33d8821ef4f354c0e18d9a9845b",
            "d1c3cfd3a914d5f8e927fcc12e79a00dc106aaf97bd7291fb6270aeeb80df450",
            "72afdd237a104e594d723e7f4e0c4958f49e3bc632887da6e9eb4a1eee8416a9",
            "ab529222728bad1069aef56bd8ade67709bcfc4bbc64d552270be561cd26af1d"),
        new("negative-history-persistence", "574dd9cd8d70f8e7df2d9ae35f384e6b",
            "8a5591c4c0f190f737c1c4c82668914923e2ae5185fdef8bb7670433f80eac51",
            "92fae33ee28dd053c2d6cc38d76171bb9e24dcccd52118b45095c4cb07396d97",
            "3a9a7e8af83e367ec195463de6c4f87fe26962f599126fe08914dbbf86330bc9"),
    ];

    private static void RequireD11Adjudications(string[] confirmations)
    {
        if (confirmations.Length != 2 || !confirmations.ToHashSet(StringComparer.Ordinal)
                .SetEquals(D11Adjudications.Select(item => item.Confirmation)))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }

    [Fact]
    public void D11_exact_discrepancy_authority_rejects_partial_duplicate_and_foreign_decisions()
    {
        var exact = D11Adjudications.Select(item => item.Confirmation).ToArray();
        RequireD11Adjudications(exact);
        Assert.Throws<DomainException>(() => RequireD11Adjudications([exact[0]]));
        Assert.Throws<DomainException>(() => RequireD11Adjudications([exact[0], exact[0]]));
        Assert.Throws<DomainException>(() => RequireD11Adjudications([exact[0], "ACCEPT MATCHED EVIDENCE " + new string('a', 64)]));
    }

    private sealed record D11NativeReviewCandidate(string Scenario, string ProjectId, string RunId, string ExpectedOutcome,
        string[] DeliberateFailureCriteria, string PackageSha256, BehavioralAdvisoryView Review,
        BehavioralCoverageAuthority Authority, NativeEvaluationIdentity NativeIdentity)
    {
        public string NativeReviewConfirmation => "REVIEW EVALUATION " + NativeIdentity.ReviewSha256;
    }

    private static string D11QaLedgerSnapshot(string directory)
    {
        var names = new List<string> { "coverage.claim" };
        foreach (var identity in D11RetainedIdentities)
        {
            names.AddRange([identity.Scenario + ".mapping.json", identity.Scenario + ".advisory.json",
                identity.Scenario + ".job-result.json", identity.Scenario + ".review.json"]);
        }

        Assert.Equal(names.Order(StringComparer.Ordinal), Directory.EnumerateFileSystemEntries(directory)
            .Select(file => Path.GetFileName(file)!).Order(StringComparer.Ordinal));
        foreach (var name in names)
        {
            PrivateDataDirectory.ValidateFile(Path.Combine(directory, name));
        }

        return CanonicalJson.Hash(names.Order(StringComparer.Ordinal).Select(name => new
        {
            Name = name,
            Sha256 = BoundedHash(Path.Combine(directory, name)),
        }).ToArray()).Value;
    }

    private static void RequireD11OriginalQa(D11CandidatePackage package, BehavioralAdvisoryView review, D11RolePin qa)
    {
        var identity = D11Adjudications.Single(item => item.Scenario == package.Scenario);
        Assert.Equal(identity.ReviewId, review.Id);
        Assert.Equal(identity.ReviewBindingSha256, review.BindingSha256);
        Assert.Equal(package.Mapping.ApprovalSha256, review.MappingApprovalId);
        Assert.Equal("Succeeded", review.JobState);
        Assert.Equal("DiscrepancyPending", review.State);
        Assert.True(review.Current);
        Assert.Equal(qa.Model, review.Model);
        Assert.Equal(qa.Digest, review.ModelDigest);
        Assert.Equal(7, review.Criteria.Count);
        Assert.Equal(7, review.Criteria.Select(item => item.OriginalReceipt.LeaseId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(package.Mapping.Criteria.Select(item => item.CriterionId).Order(StringComparer.Ordinal),
            review.Criteria.Select(item => item.OriginalReceipt.CriterionId).Order(StringComparer.Ordinal));
        foreach (var criterion in review.Criteria)
        {
            Assert.Null(criterion.OwnerDecision);
            var receipt = criterion.OriginalReceipt;
            var matched = package.Mapping.Criteria.Single(item => item.CriterionId == receipt.CriterionId);
            Assert.Equal(matched.MatchSha256, criterion.MatchSha256);
            if (receipt.CriterionId == "history:1")
            {
                Assert.Equal("NotAddressed", receipt.Verdict);
                Assert.Equal(identity.OriginalReceiptSha256, CanonicalJson.Hash(receipt).Value);
                Assert.Equal("40f053f75dfeb30312b960a85c3bb4a4a231038f0137310f785ecac75dd9b38b", receipt.RationaleSha256);
                Assert.Equal("6526d71f9adc34805a8d4b6ec2141d83839d1861e9e563cc78712aa0d3c22455", receipt.ResponseSha256);
                var discrepancy = Assert.IsType<BehavioralDiscrepancy>(criterion.Discrepancy);
                Assert.Equal(identity.DiscrepancySha256, discrepancy.DiscrepancySha256);
                Assert.Equal(identity.Confirmation, discrepancy.Confirmation);
                Assert.Equal(identity.OriginalReceiptSha256, discrepancy.OriginalReceiptSha256);
            }
            else
            {
                Assert.Equal("Addressed", receipt.Verdict);
                Assert.Null(criterion.Discrepancy);
            }
        }
    }

    private static void RequireD11ResolvedQa(BehavioralAdvisoryView original, BehavioralAdvisoryView resolved)
    {
        Assert.True(resolved.ReadyForCoverageIntegration);
        Assert.Equal(original.Id, resolved.Id);
        Assert.Equal(original.BindingSha256, resolved.BindingSha256);
        Assert.Equal(original.MappingApprovalId, resolved.MappingApprovalId);
        Assert.Equal(original.Model, resolved.Model);
        Assert.Equal(original.ModelDigest, resolved.ModelDigest);
        Assert.Equal(7, resolved.Criteria.Count);
        foreach (var criterion in original.Criteria)
        {
            var current = resolved.Criteria.Single(item => item.OriginalReceipt.CriterionId == criterion.OriginalReceipt.CriterionId);
            Assert.Equal(criterion.OriginalReceipt, current.OriginalReceipt);
            Assert.Equal(criterion.MatchSha256, current.MatchSha256);
            Assert.Equal(criterion.Discrepancy, current.Discrepancy);
            if (criterion.Discrepancy is null)
            {
                Assert.Null(current.OwnerDecision);
            }
            else
            {
                Assert.NotNull(current.OwnerDecision);
                Assert.Equal(criterion.Discrepancy.DiscrepancySha256, current.OwnerDecision.DiscrepancySha256);
                Assert.Equal("AcceptMatchedStaticEvidence", current.OwnerDecision.Decision);
            }
        }
    }

    private static async Task RequireD11IntegrationClosedAsync(IServiceProvider services, D11RetainedCoverageInput input,
        int leases, CancellationToken token)
    {
        await RequireD11CoverageNoExecutionAsync(services, input, token);
        await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
        Assert.False(await db.NativeEvaluationReviews.AnyAsync(token));
        Assert.False(await db.NativeExecutionProposals.AnyAsync(token));
        Assert.False(await db.NativePilotAttempts.AnyAsync(token));
        Assert.Equal(leases, await db.InferenceLeases.CountAsync(token));
        Assert.Equal(2, await db.Jobs.CountAsync(row => row.Kind == BehavioralAdvisoryHandler.JobKind, token));
    }

    private static async Task<int> RequireD11PreIntegrationAsync(IServiceProvider services, D11RetainedCoverageInput input,
        IReadOnlyDictionary<string, BehavioralAdvisoryView> originals, CancellationToken token)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var mappingStore = services.GetRequiredService<IBehavioralMappingStore>();
        var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
        foreach (var package in input.Packages)
        {
            var project = ProjectId.Parse(package.ProjectId);
            var scenario = input.Binding.Scoped.Preparation.Scenarios.Single(item => item.Scenario == package.Scenario);
            var current = await CaptureD11CandidateAsync(services, input.Binding.Scoped, scenario, project, package.FinalRunId,
                token, D11ConsumedCommission, input.Binding.Driver, requireExistingMapping: true);
            Assert.Equal(CanonicalJson.Hash(package), CanonicalJson.Hash(current));
            var mapping = await mappingStore.GetAsync(project, package.Mapping.ApprovalSha256, token);
            Assert.True(mapping.MappingApproved);
            Assert.Equal(CanonicalJson.Hash(package.Mapping.Binding), CanonicalJson.Hash(mapping.Binding));
            Assert.Equal(CanonicalJson.Hash(package.Mapping.Criteria), CanonicalJson.Hash(mapping.Criteria));
            var original = originals[package.Scenario];
            var readback = await advisory.GetAsync(project, original.Id, token);
            Assert.Equal(CanonicalJson.Hash(original), CanonicalJson.Hash(readback));
            await using var db = await contexts.CreateDbContextAsync(token);
            var job = await db.Jobs.AsNoTracking().SingleAsync(row => row.ProjectId == project && row.Kind == BehavioralAdvisoryHandler.JobKind, token);
            Assert.Equal(original.Id, job.Id.Value);
            Assert.Equal(original.BindingSha256, job.BindingSha256);
            Assert.Equal(JobState.Succeeded, job.State);
            Assert.False(await db.ActivityEvents.AnyAsync(row => row.ProjectId == project &&
                (row.Kind == "BehavioralDiscrepancyResolved" || row.Kind == "BehavioralCoverageSealed"), token));
            Assert.Equal(7, await db.InferenceLeases.CountAsync(row => row.ProjectId == project && row.Role == AgentRole.QaEngineer, token));
            foreach (var criterion in original.Criteria)
            {
                var receipt = criterion.OriginalReceipt;
                var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(row =>
                    row.Id == receipt.LeaseId && row.ProjectId == project, token);
                Assert.Equal(AgentRole.QaEngineer, lease.Role);
                Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                Assert.Equal(original.Model, lease.Model);
                Assert.Equal(original.ModelDigest, lease.ModelDigest);
                Assert.Equal(receipt.ResponseSha256, lease.ResponseSha256);
                Assert.Equal(BehavioralReviewHandler.Reference(job.Id, original.BindingSha256, receipt.CriterionId), lease.ReferenceId);
            }
        }

        await using var countDb = await contexts.CreateDbContextAsync(token);
        return await countDb.InferenceLeases.CountAsync(token);
    }

    private static async Task<D11NativeReviewCandidate> D11SealAndPreviewAsync(IServiceProvider services, ModelDefaults defaults,
        D11RetainedCoverageInput input, D11CandidatePackage package, BehavioralAdvisoryView original,
        string confirmation, CancellationToken token)
    {
        var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
        var project = ProjectId.Parse(package.ProjectId);
        var discrepancy = Assert.Single(original.Criteria, item => item.Discrepancy is not null).Discrepancy!;
        var resolved = await advisory.ResolveAsync(project, original.Id, discrepancy.DiscrepancySha256, confirmation, token);
        RequireD11ResolvedQa(original, resolved);
        var authority = await advisory.SealAsync(project, original.Id, token);
        Assert.Equal(package.ProjectId, authority.ProjectId);
        Assert.Equal(package.FinalRunId, authority.RunId);
        Assert.Equal(package.Mapping.ApprovalSha256, authority.MappingApprovalId);
        Assert.Equal(original.Id, authority.AdvisoryReviewId);
        Assert.Equal(original.BindingSha256, authority.AdvisoryBindingSha256);
        Assert.Equal(package.Scope.SourceFingerprint, authority.SourceSha256);
        Assert.Equal(package.Scope.LineageSha256, authority.LineageSha256);
        Assert.Equal(7, authority.CriterionCount);
        Assert.Equal(CanonicalJson.Hash(resolved.Criteria).Value, authority.CriteriaEvidenceSha256);
        Assert.False(authority.ExecutionEnabled || authority.RuntimeQualified || authority.ProductAccepted);
        var identity = await D11OpenNativePreviewAsync(services, defaults, input, package, resolved, authority, token);
        return new(package.Scenario, package.ProjectId, package.FinalRunId, package.ExpectedOutcome,
            package.DeliberateFailureCriteria, D11RetainedIdentities.Single(item => item.Scenario == package.Scenario).ReviewSha256,
            resolved, authority, identity);
    }

    private static async Task<NativeEvaluationIdentity> D11OpenNativePreviewAsync(IServiceProvider services, ModelDefaults defaults,
        D11RetainedCoverageInput input, D11CandidatePackage package, BehavioralAdvisoryView resolved,
        BehavioralCoverageAuthority authority, CancellationToken token)
    {
        using var session = await NativeEvaluationPlanningSession.OpenAsync(
            services.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            services.GetRequiredService<IBehavioralContractInspector>(), defaults,
            services.GetRequiredService<INativeEvaluationPlanning>(), services.GetRequiredService<INativeEvaluationInspector>(),
            TimeProvider.System, ProjectId.Parse(package.ProjectId), package.FinalRunId, resolved.Id, input.Original.BinderPins,
            services.GetRequiredService<IBehavioralAssertionProjector>(), token);
        Assert.Equal(authority.AuthoritySha256, session.Identity.CoverageAuthoritySha256);
        Assert.Equal(package.ArchiveSha256, session.Identity.ArchiveSha256);
        Assert.Equal(package.ArchiveBindingSha256, session.Identity.ArchiveBindingSha256);
        return session.Identity;
    }

    [Fact]
    public async Task D11_retained_discrepancies_seal_and_prepare_native_reviews_without_execution()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D11_INTEGRATE") != "1")
        {
            Assert.Skip("Explicit owner-local D11 coverage integration only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var commit = D11Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(Token);
        budget.CancelAfter(TimeSpan.FromHours(2));
        var token = budget.Token;
        var confirmations = JsonSerializer.Deserialize<string[]>(D11Required("CA_V8_D11_DISCREPANCY_CONFIRMATIONS"), CandidatePreparationJson)!;
        RequireD11Adjudications(confirmations);
        var input = await ReadD11RetainedCoverageAsync(token);
        var qa = Assert.Single(input.Binding.Roles, item => item.Role == AgentRole.QaEngineer);
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        Assert.Equal(defaults.Qa, qa.Model);

        var acceptedPath = Path.GetFullPath(D11Required("CA_V8_D11_QA_VALIDATION"));
        var acceptedHash = BoundedHash(acceptedPath);
        var accepted = await ReadValidationAsync(acceptedPath, token);
        Assert.Equal(D11AcceptedQaCommit, Field(accepted, "commit"));
        Assert.Equal("Passed", Field(accepted, "status"));
        Assert.Equal("Review", Field(accepted, "phase"));
        Assert.Equal("V8_D11_INDEPENDENT_QA_PASS", Field(accepted, "marker"));
        Assert.Equal(D11AcceptedQaBinding, Field(accepted, "bindingSha256"));
        var stages = accepted.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(new[] { "format", "build", "exact-retained-independent-qa" }, stages.Select(item => Field(item, "name")));
        Assert.All(stages, item => Assert.Equal(0, item.GetProperty("exitCode").GetInt32()));
        var acceptedReportPath = Field(accepted, "privateReview");
        var acceptedReportHash = BoundedHash(acceptedReportPath);
        Assert.Equal(Field(accepted, "reportSha256"), acceptedReportHash);
        var acceptedReport = await ReadBoundedJsonAsync(acceptedReportPath, token);
        Assert.Equal(D11AcceptedQaCommit, Field(acceptedReport, "commit"));
        Assert.Equal(D11AcceptedQaBinding, Field(acceptedReport, "bindingSha256"));
        Assert.Equal(D11ConsumedCommission, Field(acceptedReport, "commissionSha256"));
        Assert.Equal(input.LedgerSha256, Field(acceptedReport, "ledgerSha256"));
        Assert.Equal("AwaitingExactDiscrepancyReviewAndCoverageIntegration", Field(acceptedReport, "stage"));
        Assert.True(acceptedReport.GetProperty("passed").GetBoolean());
        Assert.True(acceptedReport.GetProperty("mappingApproved").GetBoolean());
        Assert.True(acceptedReport.GetProperty("actualQaRequested").GetBoolean());
        Assert.Equal(2, acceptedReport.GetProperty("mappingApprovalCount").GetInt32());
        foreach (var flag in new[] { "sourceRegenerated", "generatedSourceExecuted", "executionEnabled",
            "coverageAuthorized", "runtimeQualified", "productAccepted" })
        {
            Assert.False(acceptedReport.GetProperty(flag).GetBoolean());
        }

        var expectedQaBinding = CanonicalJson.Hash(new
        {
            Commit = D11AcceptedQaCommit,
            Commission = D11ConsumedCommission,
            input.LedgerSha256,
            input.CommissionValidationSha256,
            input.CommissionReportSha256,
            input.PreviewValidationSha256,
            input.PreviewReportSha256,
            Confirmations = D11RetainedIdentities.Select(item => item.Confirmation).Order(StringComparer.Ordinal).ToArray(),
            Qa = qa with { Purpose = AgentPurpose.BehavioralContractReview },
        }).Value;
        Assert.Equal(D11AcceptedQaBinding, expectedQaBinding);
        var hostDirectory = D11LiveLedgerPath() + "-host";
        var qaDirectory = hostDirectory + "-coverage";
        var qaLedgerHash = D11QaLedgerSnapshot(qaDirectory);
        Task<JsonElement> ReadQa(string name) => ReadBoundedJsonAsync(Path.Combine(qaDirectory, name), token);
        var claim = await ReadQa("coverage.claim");
        Assert.Equal(D11AcceptedQaBinding, Field(claim, "bindingSha256"));
        RequireD11MappingConfirmations(claim.GetProperty("confirmations").Deserialize<string[]>(CandidatePreparationJson)!);
        var summaries = acceptedReport.GetProperty("candidates").EnumerateArray().ToArray();
        Assert.Equal(2, summaries.Length);
        var originals = new Dictionary<string, BehavioralAdvisoryView>(StringComparer.Ordinal);
        foreach (var package in input.Packages)
        {
            var summary = Assert.Single(summaries, item => Field(item, "scenario") == package.Scenario);
            Assert.Equal(package.ProjectId, Field(summary, "projectId"));
            Assert.Equal(package.FinalRunId, Field(summary, "finalRunId"));
            var original = summary.GetProperty("review").Deserialize<BehavioralAdvisoryView>(CandidatePreparationJson)!;
            RequireD11OriginalQa(package, original, qa);
            Assert.Equal(CanonicalJson.Hash(original), CanonicalJson.Hash(await ReadQa(package.Scenario + ".review.json")));
            var mapping = (await ReadQa(package.Scenario + ".mapping.json")).Deserialize<BehavioralMappingApprovalView>(CandidatePreparationJson)!;
            Assert.True(mapping.MappingApproved);
            Assert.Equal(package.Mapping.ApprovalSha256, mapping.Id);
            Assert.Equal(CanonicalJson.Hash(package.Mapping.Binding), CanonicalJson.Hash(mapping.Binding));
            var admission = await ReadQa(package.Scenario + ".advisory.json");
            Assert.Equal(original.Id, Field(admission, "id"));
            Assert.Equal(original.MappingApprovalId, Field(admission, "mappingApprovalId"));
            Assert.True(admission.GetProperty("created").GetBoolean());
            Assert.Equal("Succeeded", Field(await ReadQa(package.Scenario + ".job-result.json"), "state"));
            originals.Add(package.Scenario, original);
        }

        Assert.Equal(14, originals.Values.SelectMany(item => item.Criteria)
            .Select(item => item.OriginalReceipt.LeaseId).Distinct(StringComparer.Ordinal).Count());
        async Task RequireEnvironment()
        {
            Assert.Equal(input.LedgerSha256, D11CoverageLedgerSnapshot(D11LiveLedgerPath()));
            Assert.Equal(qaLedgerHash, D11QaLedgerSnapshot(qaDirectory));
            Assert.Equal(acceptedHash, BoundedHash(acceptedPath));
            Assert.Equal(acceptedReportHash, BoundedHash(acceptedReportPath));
            var fresh = await ReadD11RetainedCoverageAsync(token);
            Assert.Equal(CanonicalJson.Hash(input), CanonicalJson.Hash(fresh));
            await RequireCommissioningModelsAsync(input.Binding.Scoped.Preparation.ModelPins, defaults, catalog, token);
            Assert.Equal(input.Binding.ServerVersion, await catalog.ReadAsync(token));
            Assert.Equal(qa.Digest, await catalog.DigestAsync(qa.Model, token));
            _ = NativeEvaluationBinderRequest.PrepareInspection(input.Original.BinderPins);
        }

        void Register(IServiceCollection services)
        {
            services.AddSingleton(defaults);
            services.AddSingleton<IModelCatalog>(catalog);
            services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
        }

        var report = Path.GetFullPath(D11Required("CA_V8_D11_INTEGRATION_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        var integrationDirectory = hostDirectory + "-integration";
        Assert.False(Directory.Exists(integrationDirectory) && Directory.EnumerateFileSystemEntries(integrationDirectory).Any());
        PrivateDataDirectory.Ensure(workspace);
        var bindingSha256 = CanonicalJson.Hash(new
        {
            Commit = commit,
            Commission = D11ConsumedCommission,
            QaBinding = D11AcceptedQaBinding,
            input.LedgerSha256,
            QaLedgerSha256 = qaLedgerHash,
            QaValidationSha256 = acceptedHash,
            QaReportSha256 = acceptedReportHash,
            Decisions = confirmations.Order(StringComparer.Ordinal).ToArray(),
        }).Value;
        var stage = "Preflight";
        var passed = false;
        var integrated = false;
        var snapshotControlsPassed = false;
        var results = new List<D11NativeReviewCandidate>();
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        Assert.Null(previous);
        Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
            JsonSerializer.Serialize(input.Original.BinderPins, CandidatePreparationJson));
        try
        {
            await RequireEnvironment();
            stage = "DisposableSnapshotControls";
            var copy = Path.Combine(workspace, "disposable-snapshot");
            var databaseHash = await CopyD11CoverageSnapshotAsync(copy, token);
            int leases;
            using (var snapshot = TestHost.Open(copy, qualificationServices: Register))
            {
                var services = snapshot.Services;
                leases = await RequireD11PreIntegrationAsync(services, input, originals, token);
                await RequireD11IntegrationClosedAsync(services, input, leases, token);
                var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
                foreach (var package in input.Packages)
                {
                    var original = originals[package.Scenario];
                    var project = ProjectId.Parse(package.ProjectId);
                    var identity = D11Adjudications.Single(item => item.Scenario == package.Scenario);
                    var other = D11Adjudications.Single(item => item.Scenario != package.Scenario);
                    await Assert.ThrowsAsync<DomainException>(() => advisory.SealAsync(project, original.Id, token));
                    await Assert.ThrowsAsync<DomainException>(() => advisory.ResolveAsync(project, original.Id,
                        identity.DiscrepancySha256, other.Confirmation, token));
                    await Assert.ThrowsAsync<DomainException>(() => advisory.ResolveAsync(project, original.Id,
                        other.DiscrepancySha256, other.Confirmation, token));
                    Assert.Equal(CanonicalJson.Hash(original), CanonicalJson.Hash(await advisory.GetAsync(project, original.Id, token)));
                    _ = await D11SealAndPreviewAsync(services, defaults, input, package, original,
                        Assert.Single(confirmations, item => item == identity.Confirmation), token);
                }

                await RequireD11IntegrationClosedAsync(services, input, leases, token);
            }

            Assert.Equal(databaseHash, BoundedHash(new SqliteDatabase(hostDirectory).FilePath));
            snapshotControlsPassed = true;
            await RequireEnvironment();
            stage = "ExactRetainedIntegration";
            var writer = new BoundedCommissionLedger(integrationDirectory);
            writer.WriteOnce("integration.claim", new { BindingSha256 = bindingSha256, Confirmations = confirmations });
            using (var local = TestHost.Open(hostDirectory, retainDataDirectory: true, qualificationServices: Register))
            {
                var services = local.Services;
                Assert.Equal(leases, await RequireD11PreIntegrationAsync(services, input, originals, token));
                await RequireD11IntegrationClosedAsync(services, input, leases, token);
                foreach (var package in input.Packages)
                {
                    stage = package.Scenario + ":AdjudicateSealPreview";
                    await RequireEnvironment();
                    var identity = D11Adjudications.Single(item => item.Scenario == package.Scenario);
                    var candidate = await D11SealAndPreviewAsync(services, defaults, input, package, originals[package.Scenario],
                        Assert.Single(confirmations, item => item == identity.Confirmation), token);
                    writer.WriteOnce(package.Scenario + ".native-review.json", candidate);
                    results.Add(candidate);
                }

                await RequireD11IntegrationClosedAsync(services, input, leases, token);
            }

            integrated = true;
            stage = "RestartReadback";
            using (var reopened = TestHost.Open(hostDirectory, retainDataDirectory: true, qualificationServices: Register))
            {
                var services = reopened.Services;
                var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
                foreach (var candidate in results)
                {
                    var package = input.Packages.Single(item => item.Scenario == candidate.Scenario);
                    var project = ProjectId.Parse(package.ProjectId);
                    var readback = await advisory.GetAsync(project, candidate.Review.Id, token);
                    RequireD11ResolvedQa(originals[package.Scenario], readback);
                    Assert.Equal(CanonicalJson.Hash(candidate.Review), CanonicalJson.Hash(readback));
                    var identity = await D11OpenNativePreviewAsync(services, defaults, input, package, readback, candidate.Authority, token);
                    Assert.Equal(candidate.NativeIdentity, identity);
                }

                await RequireD11IntegrationClosedAsync(services, input, leases, token);
                await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
                Assert.Equal(2, await db.ActivityEvents.CountAsync(row => row.Kind == "BehavioralDiscrepancyResolved", token));
                Assert.Equal(2, await db.ActivityEvents.CountAsync(row => row.Kind == "BehavioralCoverageSealed", token));
            }

            await RequireEnvironment();
            Assert.Equal(2, results.Count);
            stage = "AwaitingSeparateExactNativeReviewApprovals";
            passed = true;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
            new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(report), new
            {
                commit,
                stage,
                passed,
                bindingSha256,
                commissionSha256 = D11ConsumedCommission,
                qaBindingSha256 = D11AcceptedQaBinding,
                qaLedgerSha256 = qaLedgerHash,
                snapshotControlsPassed,
                coverageIntegrated = integrated,
                restartReadbackPassed = passed,
                actualInferenceRequested = false,
                sourceRegenerated = false,
                generatedSourceExecuted = false,
                executionEnabled = false,
                executionPlanPrepared = false,
                actualConsentSupplied = false,
                runtimeQualified = false,
                productAccepted = false,
                candidates = results,
            });
        }
    }
}
