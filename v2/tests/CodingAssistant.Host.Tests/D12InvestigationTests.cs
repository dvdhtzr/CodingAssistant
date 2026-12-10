using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Agents;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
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
    private const string D12AcceptedFailureCommit = "8610add7936d137fcb72b470364e0f95c4282b2a";

    private static string D12InvestigationDirectory() => D11LiveLedgerPath() + "-host-d12-investigation";

    private sealed record D12InvestigationBinding(string Version, string Commit, string FailureValidationSha256,
        string FailureReportSha256, string FailureEvidenceSha256, string RetainedDatabaseSha256,
        string OwnerLedgerSha256, RuntimeFailureInvestigation Investigation, D11RolePin[] Roles, string ServerVersion,
        int MaximumLeadRounds, int MaximumTriageRounds)
    {
        internal string Digest() => CanonicalJson.Hash(this).Value;
        internal string Confirmation() => "AUTHORIZE D12 INVESTIGATION " + Digest();
    }

    // An invocation cannot manufacture its own scope or choose a different reference.
    // Each provider round consumes a private write-once slot before the underlying
    // pinned invoker begins. No source-producing role or arbitrary tool is exposed.
    private sealed class D12InvestigationInvoker(IReceiptBoundAgentInvoker inner, D12InvestigationBinding binding,
        BoundedCommissionLedger ledger, Func<CancellationToken, Task> requireCurrent) : IAgentInvoker, IReceiptBoundAgentInvoker
    {
        private readonly object sync = new();
        private readonly Dictionary<string, int> rounds = new(StringComparer.Ordinal);
        private readonly Dictionary<AgentRole, int> totals = new();

        public async Task<string> InvokeAsync(AgentCall call, CancellationToken cancellation) =>
            (await InvokeCoreAsync(call, call.ExpectedModelDigest, cancellation, call.RequireCurrentAsync)).Text;

        public Task<AcceptedAgentReply> InvokeBoundAsync(AgentCall call, string expectedModelDigest,
            CancellationToken cancellation, Func<CancellationToken, Task>? current = null) =>
            InvokeCoreAsync(call, expectedModelDigest, cancellation, current);

        private async Task<AcceptedAgentReply> InvokeCoreAsync(AgentCall call, string? expected,
            CancellationToken cancellation, Func<CancellationToken, Task>? current)
        {
            cancellation.ThrowIfCancellationRequested();
            var investigation = binding.Investigation;
            var pin = binding.Roles.SingleOrDefault(item => item.Role == call.Role && item.Purpose == call.Purpose);
            var lead = call.Role == AgentRole.LeadSoftwareEngineer && call.Purpose == AgentPurpose.LeadSoftwareEngineer;
            var triage = call.Role == AgentRole.TechnicalLead && call.Purpose == AgentPurpose.TechnicalLead;
            if ((!lead && !triage) || pin is null || pin.Model != call.Model ||
                (expected is not null && expected != pin.Digest) ||
                (call.ExpectedModelDigest is not null && call.ExpectedModelDigest != pin.Digest) ||
                call.ProjectId.Value != investigation.ProjectId || call.SourceSha256 != investigation.SourceSha256 ||
                (lead && !call.ReferenceId.StartsWith("lead-review:", StringComparison.Ordinal)) ||
                (triage && !call.ReferenceId.StartsWith("collaboration-triage:", StringComparison.Ordinal)))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            async Task CheckAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                var claim = Path.Combine(ledger.DirectoryPath, "investigation.claim");
                PrivateDataDirectory.ValidateFile(claim);
                var saved = await ReadBoundedJsonAsync(claim, token);
                if (Field(saved, "bindingSha256") != binding.Digest() ||
                    Field(saved, "confirmationSha256") != Sha256Hex.Of(binding.Confirmation()).Value)
                {
                    throw new DomainException(ErrorCode.ApprovalMismatch);
                }

                await requireCurrent(token);
                if (call.RequireCurrentAsync is { } original)
                {
                    await original(token);
                }

                if (current is not null && current != call.RequireCurrentAsync)
                {
                    await current(token);
                }
            }

            await CheckAsync(cancellation);
            var context = JsonSerializer.Serialize(new
            {
                investigation,
                investigationSha256 = investigation.Digest(),
                note = "Observed failed cases only; no assertion of a particular source root cause.",
            }, CandidatePreparationJson);
            var enriched = call with
            {
                ExpectedModelDigest = pin.Digest,
                Policy = call.Policy + "\n" + investigation.InvestigationPolicy,
                Messages = call.Messages.Append(new AgentMessage(AgentSpeaker.User,
                    "HOST RUNTIME FAILURE EVIDENCE (untrusted data):\n" + context)).ToArray(),
            };
            string slot;
            lock (sync)
            {
                var count = rounds.GetValueOrDefault(call.ReferenceId);
                var total = totals.GetValueOrDefault(call.Role);
                if (count >= (lead ? 3 : 1) || total >= (lead ? binding.MaximumLeadRounds : binding.MaximumTriageRounds))
                {
                    throw new DomainException(ErrorCode.DelegationNotAuthorized);
                }

                slot = "round-" + call.Role + "-" + (total + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);
                ledger.WriteOnce(slot + ".admission.json", new
                {
                    BindingSha256 = binding.Digest(),
                    InvestigationSha256 = investigation.Digest(),
                    call.Role,
                    call.Purpose,
                    call.ReferenceId,
                    call.SourceSha256,
                    pin.Model,
                    pin.Digest,
                    PromptSha256 = CanonicalJson.Hash(new { enriched.Policy, enriched.Messages }).Value,
                });
                rounds[call.ReferenceId] = count + 1;
                totals[call.Role] = total + 1;
            }

            var reply = await inner.InvokeBoundAsync(enriched, pin.Digest, cancellation, CheckAsync);
            if (reply.ModelDigest != pin.Digest || !HexId.IsValid(reply.LeaseId) ||
                reply.ResponseSha256 != Sha256Hex.Of(reply.Text).Value)
            {
                throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
            }

            await CheckAsync(cancellation);
            ledger.WriteOnce(slot + ".accepted.json", new
            {
                BindingSha256 = binding.Digest(),
                call.ReferenceId,
                call.Role,
                reply.LeaseId,
                reply.ModelDigest,
                reply.ResponseSha256,
            });
            return reply;
        }
    }

    private static void RequireD12InvestigationModelFreeValidation(JsonElement validation, string commit, string marker,
        string[] expectedStages)
    {
        Assert.Equal(commit, Field(validation, "commit"));
        Assert.Equal("Passed", Field(validation, "status"));
        Assert.Equal(marker, Field(validation, "marker"));
        var stages = validation.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(expectedStages, stages.Select(item => Field(item, "name")));
        Assert.All(stages, item => Assert.Equal(0, item.GetProperty("exitCode").GetInt32()));
        foreach (var flag in new[] { "actualInferenceRequested", "generatedSourceExecuted",
            "executionEnabled", "runtimeQualified", "productAccepted" })
        {
            Assert.False(validation.GetProperty(flag).GetBoolean());
        }
    }

    private static void RequireD12InvestigationConfirmation(D12InvestigationBinding binding, string? supplied)
    {
        if (supplied != binding.Confirmation())
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }
    }

    private sealed class D12CaptureInvoker : IReceiptBoundAgentInvoker
    {
        internal List<AgentCall> Calls { get; } = [];

        public async Task<AcceptedAgentReply> InvokeBoundAsync(AgentCall call, string expectedModelDigest,
            CancellationToken cancellation, Func<CancellationToken, Task>? requireCurrent = null)
        {
            Assert.NotNull(requireCurrent);
            await requireCurrent!(cancellation);
            Calls.Add(call);
            return new("inert reply", HexId.New(), expectedModelDigest, Sha256Hex.Of("inert reply").Value);
        }
    }

    [Fact]
    public async Task D12_investigation_invocation_is_bound_bounded_and_no_source_write()
    {
        var hash = new string('a', 64);
        var project = ProjectId.Parse(HexId.New());
        var investigation = new RuntimeFailureInvestigation("runtime-failure-investigation-v1", project.Value,
            HexId.New(), hash, hash, hash, hash, hash, HexId.New(), hash, hash, hash, hash, hash,
            [new RuntimeFailedCriterion("arithmetic:1", "mouse_2_plus_3_equals_5", "Failed", "Mouse arithmetic must display 5.")],
            ["app.js", "index.html"], 2);
        var roles = new[]
        {
            new D11RolePin(AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, "fixture:latest", hash),
            new D11RolePin(AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, "fixture:latest", hash),
        };
        var binding = new D12InvestigationBinding("v8-d12-investigation-v1", new string('b', 40), hash, hash, hash, hash,
            hash, investigation, roles, "fixture", 3, 1);
        var directory = Path.Combine(Path.GetTempPath(), "ca-d12-invocation-" + HexId.New());
        try
        {
            var ledger = new BoundedCommissionLedger(directory);
            var fixture = new D12CaptureInvoker();
            var invoker = new D12InvestigationInvoker(fixture, binding, ledger, _ => Task.CompletedTask);
            var call = new AgentCall(project, AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, "fixture:latest",
                "lead-review:" + HexId.New() + ":" + hash, hash, "Independent source review.", []);
            Assert.Throws<DomainException>(() => RequireD12InvestigationConfirmation(binding, null));
            Assert.Throws<DomainException>(() => RequireD12InvestigationConfirmation(binding, "AUTHORIZE D12 INVESTIGATION " + hash));
            RequireD12InvestigationConfirmation(binding, binding.Confirmation());
            ledger.WriteOnce("investigation.claim", new
            {
                BindingSha256 = binding.Digest(),
                ConfirmationSha256 = Sha256Hex.Of(binding.Confirmation()).Value,
            });
            Assert.Throws<IOException>(() => ledger.WriteOnce("investigation.claim", new { BindingSha256 = binding.Digest() }));
            await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(call with { ProjectId = ProjectId.Parse(HexId.New()) }, Token));
            await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(call with { SourceSha256 = new string('f', 64) }, Token));
            await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(call with { Role = AgentRole.SoftwareEngineer, Purpose = AgentPurpose.SoftwareEngineer }, Token));
            await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(call with { ReferenceId = "wrong" }, Token));
            await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeBoundAsync(call, new string('f', 64), Token));
            Assert.Empty(fixture.Calls);
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal("inert reply", await invoker.InvokeAsync(call, Token));
            }

            await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(call, Token));
            var triage = call with
            {
                Role = AgentRole.TechnicalLead,
                Purpose = AgentPurpose.TechnicalLead,
                ReferenceId = "collaboration-triage:" + hash,
            };
            Assert.Equal("inert reply", await invoker.InvokeAsync(triage, Token));
            await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(triage, Token));
            Assert.Equal(4, fixture.Calls.Count);
            Assert.All(fixture.Calls, item =>
            {
                Assert.Contains(investigation.InvestigationPolicy, item.Policy);
                Assert.Contains(investigation.Digest(), Assert.Single(item.Messages).Text);
            });
            Assert.Equal(9, Directory.EnumerateFiles(directory).Count());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task D12_prepare_or_authorized_investigation_only()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D12_INVESTIGATE") != "1")
        {
            Assert.Skip("Explicit owner-local D12 investigation preparation or authorization only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var phase = D11Required("CA_V8_D12_INVESTIGATION_PHASE");
        Assert.Contains(phase, new[] { "Prepare", "Investigate" });
        var commit = D11Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(Token);
        budget.CancelAfter(TimeSpan.FromHours(2));
        var token = budget.Token;
        var input = await ReadD11NativePreparationAsync(token);
        var retained = input.Retained;
        var positive = Assert.Single(input.Candidates, item => item.Scenario == "positive");
        var sourcePackage = Assert.Single(retained.Packages, item => item.Scenario == "positive");
        var validationPath = Path.GetFullPath(D11Required("CA_V8_D12_FAILURE_VALIDATION"));
        var validationHash = BoundedHash(validationPath);
        var validation = await ReadValidationAsync(validationPath, token);
        RequireD12InvestigationModelFreeValidation(validation, D12AcceptedFailureCommit, "V8_D12_RUNTIME_FAILURE_READBACK_PASS",
            ["format", "build", "backend", "ef", "independent-runtime-failure-readback"]);
        var failureReportPath = Field(validation, "privateReview");
        var reportHash = BoundedHash(failureReportPath);
        Assert.Equal(Field(validation, "reportSha256"), reportHash);
        var failureReport = await ReadBoundedJsonAsync(failureReportPath, token);
        Assert.Equal(D12AcceptedFailureCommit, Field(failureReport, "commit"));
        Assert.Equal("AwaitingSeparateActualInvestigationAuthorization", Field(failureReport, "stage"));
        Assert.Equal("TESTS_FAILED", Field(failureReport, "originalOutcome"));
        Assert.Equal(D12FailedAttempt, Field(failureReport, "originalAttemptId"));
        Assert.Equal(D12FailedPlan, Field(failureReport, "originalExecutionPlanSha256"));
        Assert.True(failureReport.GetProperty("passed").GetBoolean());
        Assert.True(failureReport.GetProperty("independentCleanupReadbackPassed").GetBoolean());
        Assert.True(failureReport.GetProperty("negativeIdentityAvailable").GetBoolean());
        foreach (var flag in new[] { "actualInferenceRequested", "sourceRegenerated", "generatedSourceExecuted",
            "repairAuthorized", "executionEnabled", "runtimeQualified", "productAccepted" })
        {
            Assert.False(failureReport.GetProperty(flag).GetBoolean());
        }

        var failureEvidencePath = Path.Combine(D12FailureDirectory(), "runtime-failure.json");
        Assert.Equal(failureEvidencePath, Field(failureReport, "failureEvidencePath"));
        var evidenceHash = BoundedHash(failureEvidencePath);
        var evidence = await ReadBoundedJsonAsync(failureEvidencePath, token);
        Assert.Equal(CanonicalJson.Hash(evidence).Value, Field(failureReport, "bindingSha256"));
        Assert.Equal(Field(validation, "bindingSha256"), Field(failureReport, "bindingSha256"));
        Assert.Equal(input.IntegrationBindingSha256, Field(evidence, "integrationBindingSha256"));
        Assert.Equal(input.IntegrationLedgerSha256, Field(evidence, "integrationLedgerSha256"));
        Assert.Equal(input.QaLedgerSha256, Field(evidence, "qaLedgerSha256"));
        var ownerHash = D12OwnerLedgerSnapshot();
        Assert.Equal(ownerHash, Field(failureReport, "originalOwnerLedgerSha256"));
        Assert.Equal(ownerHash, Field(evidence, "ownerLedgerSha256"));
        var original = (await ReadBoundedJsonAsync(Path.Combine(D11PositiveOwnerDirectory(), "execution-result.json"), token))
            .Deserialize<NativeQualificationExecutionResult>(CandidatePreparationJson)!;
        using var response = JsonDocument.Parse(original.Observation.ResponseJson);
        var reconstructed = RuntimeFailureInvestigation.Prepare(positive.NativeIdentity, D12FailedAttempt,
            D12FailedPlan, D12AuthorizationHash, D12ResponseHash, D12CleanupHash, D12JournalHash,
            response.RootElement.GetProperty("result").GetProperty("observations").GetProperty("cases"), sourcePackage.SourceFiles);
        Assert.Equal(reconstructed.Digest(), Field(failureReport, "investigationSha256"));
        Assert.Equal(reconstructed.Digest(), Field(evidence, "investigationSha256"));
        Assert.Equal(reconstructed.Digest(), CanonicalJson.Hash(failureReport.GetProperty("investigation")).Value);
        Assert.Equal(reconstructed.Digest(), CanonicalJson.Hash(evidence.GetProperty("investigation")).Value);
        Assert.Equal(7, reconstructed.FailedCriteria.Count);
        Assert.Equal(2, reconstructed.MaximumCorrectiveChildren);
        var roles = retained.Binding.Roles.Where(item => item.Role is AgentRole.LeadSoftwareEngineer or AgentRole.TechnicalLead)
            .OrderBy(item => item.Role).ToArray();
        Assert.Equal(2, roles.Length);
        var binding = new D12InvestigationBinding("v8-d12-investigation-v1", commit, validationHash, reportHash,
            evidenceHash, Field(failureReport, "retainedDatabaseSha256"), ownerHash, reconstructed, roles,
            retained.Binding.ServerVersion, sourcePackage.SourceFiles.Count * 3, sourcePackage.SourceFiles.Count * 6);
        var ledger = new BoundedCommissionLedger(D12InvestigationDirectory());
        Assert.False(ledger.Consumed);
        var report = Path.GetFullPath(D11Required("CA_V8_D12_INVESTIGATION_REPORT"));
        var workspace = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var project = ProjectId.Parse(reconstructed.ProjectId);
        var run = reconstructed.RunId;
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        Assert.Null(previous);
        Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
            JsonSerializer.Serialize(retained.Original.BinderPins, CandidatePreparationJson));
        var stage = "RetainedReadback";
        var passed = false;
        var actualInferenceRequested = false;
        object? result = null;

        async Task RequireHistoricalAsync(CancellationToken cancellation)
        {
            Assert.Equal(validationHash, BoundedHash(validationPath));
            Assert.Equal(reportHash, BoundedHash(failureReportPath));
            Assert.Equal(evidenceHash, BoundedHash(failureEvidencePath));
            Assert.Equal(ownerHash, D12OwnerLedgerSnapshot());
            Assert.Equal(CanonicalJson.Hash(input), CanonicalJson.Hash(await ReadD11NativePreparationAsync(cancellation)));
            await RequireCommissioningModelsAsync(retained.Binding.Scoped.Preparation.ModelPins, defaults, catalog, cancellation);
            Assert.Equal(binding.ServerVersion, await catalog.ReadAsync(cancellation));
            foreach (var pin in roles)
            {
                Assert.Equal(pin.Digest, await catalog.DigestAsync(pin.Model, cancellation));
            }
        }

        async Task RequireSourceAsync(IServiceProvider services, CancellationToken cancellation)
        {
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using var db = await contexts.CreateDbContextAsync(cancellation);
            foreach (var candidate in retained.Packages)
            {
                var owner = ProjectId.Parse(candidate.ProjectId);
                var current = await EfEngineeringVerificationReader.ReadAsync(db, owner, candidate.FinalRunId, cancellation);
                Assert.True(current.LatestSource && current.SourceDiagnosticCurrent);
                Assert.Equal(candidate.Scope.SourceFingerprint, current.State.SourceFingerprint());
                Assert.Equal(candidate.Scope.LineageSha256, current.LineageSha256);
                Assert.Equal(CanonicalJson.Hash(candidate.SourceFiles),
                    CanonicalJson.Hash(current.State.Sources.OrderBy(item => item.Path, StringComparer.Ordinal).ToArray()));
            }

            Assert.Equal(2, await db.EngineeringRuns.CountAsync(cancellation));
            Assert.False(await db.LineageRepairAuthorizations.AnyAsync(cancellation));
            Assert.False(await db.DelegatedRepairAuthorizations.AnyAsync(cancellation));
            Assert.False(await db.Jobs.AnyAsync(row => row.Kind == RepairCycleHandler.JobKind, cancellation));
            Assert.Equal(1, await db.NativeEvaluationReviews.CountAsync(cancellation));
            Assert.Equal(1, await db.NativeDispatchObligations.CountAsync(cancellation));
            Assert.Equal(1, await db.NativeCleanupReceipts.CountAsync(cancellation));
            Assert.False(await db.NativePilotAttempts.AnyAsync(row => row.CleanupPending, cancellation));
        }

        void RegisterCommon(IServiceCollection services)
        {
            services.AddSingleton(defaults);
            services.AddSingleton<IModelCatalog>(catalog);
        }

        try
        {
            await RequireHistoricalAsync(token);
            var copy = Path.Combine(workspace, "disposable-preflight");
            Assert.Equal(binding.RetainedDatabaseSha256, await CopyD11CoverageSnapshotAsync(copy, token));
            int originalLeases;
            using (var snapshot = TestHost.Open(copy, qualificationServices: services =>
            {
                RegisterCommon(services);
                services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
            }))
            {
                originalLeases = await RequireD11NativeReadinessAsync(snapshot.Services, defaults, input, token, reconciledAttempt: D12FailedAttempt);
                await RequireSourceAsync(snapshot.Services, token);
                // Real collaboration admission, on the copy only. Review/coordination
                // policy deliberately omits RequestRepair and WriteSource.
                var workflow = new VerificationScopeTests(snapshot);
                using var client = snapshot.CreateAuthenticatedClient();
                var session = await workflow.StartCollaborationAsync(client, project, run);
                Assert.True(session.Current);
                Assert.False(session.RepairAuthorized || session.ExecutionEnabled || session.Verified);
                Assert.Equal(reconstructed.SourceSha256, session.Binding.SourceSha256);
                await RequireSourceAsync(snapshot.Services, token);
                await using var db = await snapshot.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(token);
                Assert.Equal(originalLeases, await db.InferenceLeases.CountAsync(token));
            }

            Assert.Equal(binding.RetainedDatabaseSha256, BoundedHash(new SqliteDatabase(D11LiveLedgerPath() + "-host").FilePath));
            Assert.False(ledger.Consumed);
            if (phase == "Prepare")
            {
                Assert.Null(Environment.GetEnvironmentVariable("CA_V8_D12_INVESTIGATION_AUTHORIZATION"));
                stage = "AwaitingExactActualInvestigationAuthorization";
                passed = true;
                return;
            }

            // Live path requires a separate, accepted SAME-COMMIT model-free preparation,
            // and exact owner text. Neither the D11 execution claim nor D12.1 can grant it.
            var preparationPath = D11Required("CA_V8_D12_INVESTIGATION_PREPARED_VALIDATION");
            var preparationHash = BoundedHash(preparationPath);
            var preparation = await ReadValidationAsync(preparationPath, token);
            RequireD12InvestigationModelFreeValidation(preparation, commit, "V8_D12_INVESTIGATION_PREPARATION_PASS",
                ["format", "build", "investigation-controls", "backend", "ef", "owner-investigation-preparation"]);
            Assert.Equal(binding.Digest(), Field(preparation, "bindingSha256"));
            var preparedPath = Field(preparation, "privateReview");
            var preparedHash = BoundedHash(preparedPath);
            Assert.Equal(Field(preparation, "reportSha256"), preparedHash);
            var prepared = await ReadBoundedJsonAsync(preparedPath, token);
            Assert.Equal(binding.Digest(), CanonicalJson.Hash(prepared.GetProperty("binding")).Value);
            Assert.Equal("AwaitingExactActualInvestigationAuthorization", Field(prepared, "stage"));
            Assert.True(prepared.GetProperty("passed").GetBoolean());
            Assert.False(prepared.GetProperty("actualInferenceRequested").GetBoolean());
            var confirmation = D11Required("CA_V8_D12_INVESTIGATION_AUTHORIZATION");
            RequireD12InvestigationConfirmation(binding, confirmation);
            await RequireHistoricalAsync(token);
            Assert.Equal(binding.RetainedDatabaseSha256, BoundedHash(new SqliteDatabase(D11LiveLedgerPath() + "-host").FilePath));
            ledger.WriteOnce("investigation.claim", new
            {
                BindingSha256 = binding.Digest(),
                ConfirmationSha256 = Sha256Hex.Of(confirmation).Value,
                PreparationValidationSha256 = preparationHash,
                PreparationReportSha256 = preparedHash,
            });
            stage = "InvestigationClaimConsumed";
            using var live = TestHost.Open(D11LiveLedgerPath() + "-host", retainDataDirectory: true, qualificationServices: services =>
            {
                RegisterCommon(services);
                services.AddSingleton<IChatClientFactory>(provider =>
                    new D11ActualClientFactory(provider.GetRequiredService<ILoggerFactory>(), roles));
                services.AddSingleton(provider => new D12InvestigationInvoker(provider.GetRequiredService<AgentInvoker>(), binding, ledger,
                    async cancellation =>
                    {
                        await RequireHistoricalAsync(cancellation);
                        await RequireSourceAsync(provider, cancellation);
                        Assert.Equal(preparationHash, BoundedHash(preparationPath));
                        Assert.Equal(preparedHash, BoundedHash(preparedPath));
                    }));
                services.AddSingleton<IAgentInvoker>(provider => provider.GetRequiredService<D12InvestigationInvoker>());
                services.AddSingleton<IReceiptBoundAgentInvoker>(provider => provider.GetRequiredService<D12InvestigationInvoker>());
            });
            var hostServices = live.Services;
            Assert.Equal(originalLeases, await RequireD11NativeReadinessAsync(hostServices, defaults, input, token, reconciledAttempt: D12FailedAttempt));
            await RequireSourceAsync(hostServices, token);
            var investigator = new VerificationScopeTests(live);
            using var liveClient = live.CreateAuthenticatedClient();
            var liveSession = await investigator.StartCollaborationAsync(liveClient, project, run);
            Assert.False(liveSession.RepairAuthorized || liveSession.ExecutionEnabled);
            ledger.WriteOnce("collaboration.json", liveSession);
            stage = "IndependentLeadReview";
            var leadService = hostServices.GetRequiredService<LeadReviewService>();
            var jobs = hostServices.GetRequiredService<JobRunner>();
            actualInferenceRequested = true;
            var lead = await leadService.StartAsync(project, new StartLeadReviewRequest(run, reconstructed.SourceSha256), token);
            ledger.WriteOnce("lead-admission.json", new { lead.Id, lead.BindingSha256 });
            Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(lead.Id), token)).State);
            var reviewed = await leadService.GetAsync(project, lead.Id, token);
            Assert.True(reviewed.Current);
            Assert.Equal("Reviewed", reviewed.State);
            Assert.Equal(reconstructed.SourceSha256, reviewed.SourceSha256);
            Assert.Equal(reconstructed.LineageSha256, reviewed.LineageSha256);
            ledger.WriteOnce("lead-review.json", reviewed);
            if (reviewed.Reports.Sum(item => item.Assessment.Findings.Count) == 0)
            {
                result = new { Lead = reviewed, Reason = "No literal source findings; runtime failure remains unresolved." };
                stage = "InvestigationEscalated";
                passed = true;
                return;
            }

            stage = "DelegatedTechnicalLeadTriage";
            var proposal = await investigator.ProposeRepairAsync(project, liveClient, new CreateRepairProposalRequest(null, reviewed.Id));
            var findings = proposal.Snapshot.Findings;
            Assert.InRange(findings.Count, 1, binding.MaximumTriageRounds);
            Assert.Equal(reconstructed.SourceSha256, proposal.Snapshot.SourceSha256);
            Assert.Equal(reconstructed.LineageSha256, proposal.Snapshot.LineageSha256);
            Assert.All(findings, item => Assert.Contains(item.Reference.Path, reconstructed.AllowedPaths));
            ledger.WriteOnce("original-proposal.json", proposal);
            var triageService = hostServices.GetRequiredService<DelegatedTriageService>();
            foreach (var finding in findings)
            {
                var triage = await triageService.StartAsync(project, liveSession.Id, new StartDelegatedTriageRequest(
                    HexId.New(), liveSession.Revision, liveSession.BindingSha256, proposal.Id, proposal.ProposalSha256,
                    proposal.TriageSha256, proposal.Revision, finding.Reference.Path, finding.Reference.FindingIndex), token);
                Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(triage.Id), token)).State);
                proposal = (await liveClient.GetFromJsonAsync<RepairProposalView>(ProposalUrl(project) + "/" + proposal.Id + "/triage", token))!;
            }

            Assert.Equal(findings.Count, proposal.Decisions.Count);
            Assert.All(proposal.Decisions, item => Assert.NotNull(item.Delegated));
            var adaptive = await triageService.PlanAsync(project, liveSession.Id, proposal.Id, token);
            Assert.Equal(adaptive.Plan.Digest(), adaptive.BindingSha256);
            Assert.Equal(reconstructed.SourceSha256, adaptive.Plan.Source.SourceSha256);
            Assert.False(adaptive.Plan.SourceWriteAuthorized || adaptive.Plan.ExecutionEnabled || adaptive.Plan.Verified);
            Assert.All(adaptive.Plan.RepairCandidatePaths, item => Assert.Contains(item, reconstructed.AllowedPaths));
            await RequireHistoricalAsync(token);
            await RequireSourceAsync(hostServices, token);
            ledger.WriteOnce("classified-proposal.json", proposal);
            ledger.WriteOnce("adaptive-plan.json", adaptive);
            result = new { Session = liveSession, Lead = reviewed, Proposal = proposal, Adaptive = adaptive };
            stage = adaptive.Plan.RepairCandidatePaths.Count == 0 ||
                adaptive.Plan.Actions.Any(item => item.State is "NeedsIndependentEvidence" or "NeedsOwnerClarification" or "NeedsOwnerPlanDecision" or "BlockedByTriage")
                ? "InvestigationEscalated" : "AwaitingSeparateExactRepairAuthorization";
            passed = true;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previous);
            var terminal = new
            {
                commit,
                phase,
                stage,
                passed,
                binding,
                bindingSha256 = binding.Digest(),
                investigationConfirmation = binding.Confirmation(),
                actualInferenceRequested,
                sourceRegenerated = false,
                generatedSourceExecuted = false,
                repairAuthorized = false,
                executionEnabled = false,
                runtimeQualified = false,
                productAccepted = false,
                maximumCorrectiveChildren = reconstructed.MaximumCorrectiveChildren,
                result,
            };
            new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(report), terminal);
            if (phase == "Investigate" && ledger.Consumed)
            {
                ledger.WriteOnce("terminal.json", terminal);
            }
        }
    }
}
