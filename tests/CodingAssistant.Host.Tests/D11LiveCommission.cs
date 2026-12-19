using System.Text.Json;
using CodingAssistant.Agents;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D11CommissionPreparationAcceptedCommit = "73cda2616c2144a63c89312d4b5f98922dd93279";

    private static readonly string[] D11CommissionPreparationStages =
        ["format", "build", "scoped-adapter", "role-pin-controls", "backend", "ef", "owner-read-only-scoped-preparation",
            "frozen-diagnostic-controls", "owner-read-only-commission-preparation"];

    private static readonly string[] D11LiveValidationStages =
        ["format", "build", "live-authority-controls", "backend", "ef", "owner-read-only-live-preview"];

    private sealed class D11CorrectiveRequiredException : Exception
    {
    }

    private sealed record D11LiveBinding(string Version, string Commit, D11ScopedBinding Scoped,
        string PreparationValidationSha256, string PreparationReviewSha256, string FrozenValidationSha256,
        string FrozenReviewSha256, string OriginalCandidateSha256, string ScriptedControlEvidenceSha256,
        D11RolePin[] Roles, string ServerVersion, BehavioralDriverBinding Driver, string CorrectivePolicy)
    {
        public string Digest() => CanonicalJson.Hash(this).Value;

        public string Confirmation() => "AUTHORIZE V8 D11 LIVE SOURCE ONLY " + Digest();
    }

    private sealed class D11ActualClientFactory(ILoggerFactory logs, IReadOnlyList<D11RolePin> pins) : IChatClientFactory
    {
        public IChatClient Create(string model, AgentPurpose purpose)
        {
            if (!pins.Any(pin => pin.Model == model && pin.Purpose == purpose))
            {
                throw new DomainException(ErrorCode.LocalModelUnavailable);
            }

            return new OllamaChatClient(model, purpose, logs.CreateLogger<OllamaChatClient>());
        }
    }

    private static string D11Required(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value : throw new InvalidOperationException("Missing D11 live input: " + name);

    private static void RequireD11InertReport(JsonElement report)
    {
        Assert.True(report.GetProperty("passed").GetBoolean());
        foreach (var flag in new[] { "cohortCommissioned", "actualInferenceRequested", "generatedSourceExecuted",
            "executionEnabled", "coverageApproved", "runtimeQualified", "productAccepted", "generationAdmissionEnabled",
            "correctiveAdmissionEnabled" })
        {
            Assert.False(report.GetProperty(flag).GetBoolean());
        }
    }

    private static void RequireD11LiveConfirmation(D11LiveBinding expected, JsonElement supplied, string hash, string confirmation)
    {
        if (hash != expected.Digest() || CanonicalJson.Hash(supplied).Value != hash || confirmation != expected.Confirmation())
        {
            throw new InvalidOperationException("Exact D11 live source-only authorization required.");
        }
    }

    [Fact]
    public void D11_live_authority_refuses_wrong_confirmation_stale_binding_and_replay()
    {
        var scoped = D11FixtureBinding();
        var hash = new string('a', 64);
        var roles = D11RolePins(scoped.Preparation.ModelPins, D7FixtureModel, Field(scoped.Preparation.ModelPins, "coderDigest"));
        var binding = new D11LiveBinding("v8-d11-live-source-only-v1", scoped.Commit, scoped, hash, hash,
            hash, hash, hash, hash, roles, Field(scoped.Preparation.ModelPins, "serverVersion"),
            new BehavioralDriverBinding("fixture", hash, hash, ["FreshIsolatedSession"]), "fixture policy");
        var supplied = JsonSerializer.SerializeToElement(binding, CandidatePreparationJson);
        var directory = Path.Combine(Path.GetTempPath(), "ca-d11-live-" + HexId.New());
        try
        {
            var ledger = new D11ScopedLedger(directory, scoped, requireReviewPackage: true, live: binding);
            Assert.Throws<InvalidOperationException>(() => RequireD11LiveConfirmation(binding, supplied, binding.Digest(), scoped.Confirmation()));
            var modified = binding with { ServerVersion = "changed" };
            Assert.Throws<InvalidOperationException>(() => RequireD11LiveConfirmation(binding,
                JsonSerializer.SerializeToElement(modified, CandidatePreparationJson), binding.Digest(), binding.Confirmation()));
            Assert.Throws<InvalidOperationException>(() => ledger.Claim(
                JsonSerializer.SerializeToElement(scoped, CandidatePreparationJson), scoped.Digest(), scoped.Confirmation()));
            Assert.False(Directory.Exists(directory));
            RequireD11LiveConfirmation(binding, supplied, binding.Digest(), binding.Confirmation());
            ledger.Claim(supplied, binding.Digest(), binding.Confirmation());
            Assert.Throws<IOException>(() => new D11ScopedLedger(directory, scoped, true, binding)
                .Claim(supplied, binding.Digest(), binding.Confirmation()));
            var stored = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "commission.claim")));
            using (stored)
            {
                Assert.Equal(binding.Digest(), CanonicalJson.Hash(stored.RootElement.GetProperty("binding")).Value);
            }
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // Metadata and historical readback only. This method neither consumes a claim nor
    // opens the live cohort host. The disposable inspector never has a real chat client.
    private static async Task<(D11LiveBinding Binding, ActualCandidateReviewPackage Original)> CaptureD11LiveBindingAsync(
        string commit, CancellationToken cancellation)
    {
        var acceptedPath = Path.GetFullPath(D11Required("CA_V8_D11_COMMISSION_PREPARATION_EVIDENCE"));
        var acceptedHash = BoundedHash(acceptedPath);
        var validation = await ReadValidationAsync(acceptedPath, cancellation);
        RequireModelFreeValidation(validation, D11CommissionPreparationAcceptedCommit,
            "V8_D11_COMMISSION_PREPARATION_PASS", D11CommissionPreparationStages);
        Assert.True(validation.GetProperty("rolePinControlsPassed").GetBoolean());
        Assert.True(validation.GetProperty("scriptedOrchestrationAndMappingControlsPassed").GetBoolean());
        var reviewPath = Path.GetFullPath(Field(validation, "privateReview"));
        var reviewHash = BoundedHash(reviewPath);
        var review = await ReadBoundedJsonAsync(reviewPath, cancellation);
        RequireD11InertReport(review);
        Assert.Equal(D11CommissionPreparationAcceptedCommit, Field(review, "commit"));
        Assert.Equal("AwaitingExactLiveCommissionEntryPointAndAuthorization", Field(review, "stage"));
        Assert.True(review.GetProperty("roleMetadataPinned").GetBoolean());
        Assert.True(review.GetProperty("scriptedControlsOnly").GetBoolean());
        var prepared = review.GetProperty("binding").Deserialize<D11CommissionPreparationBinding>(CandidatePreparationJson)!;
        Assert.Equal("v8-d11-commission-preparation-v1", prepared.Version);
        Assert.Equal(D11CommissionPreparationAcceptedCommit, prepared.Commit);
        Assert.Equal(prepared.Digest(), Field(validation, "bindingSha256"));
        Assert.Equal(prepared.Digest(), Field(review, "bindingSha256"));
        Assert.Equal(prepared.Digest(), CanonicalJson.Hash(review.GetProperty("binding")).Value);

        var foundationPath = Path.GetFullPath(D11Required("CA_V8_D11_PREPARATION_EVIDENCE"));
        var repository = Path.GetFullPath(D11Required("CA_V8_REPO"));
        var scoped = await ReadD11ScopedBindingAsync(commit, foundationPath, repository, cancellation);
        Assert.Equal(prepared.Scoped.Digest(), (scoped with { Commit = D11CommissionPreparationAcceptedCommit }).Digest());
        var refreshedPath = Path.GetFullPath(Field(validation, "refreshedScopedReview"));
        Assert.Equal(prepared.RefreshedScopedReviewSha256, BoundedHash(refreshedPath));
        var refreshed = await ReadBoundedJsonAsync(refreshedPath, cancellation);
        RequireD11InertReport(refreshed);
        Assert.Equal(prepared.Scoped.Digest(), CanonicalJson.Hash(refreshed.GetProperty("binding")).Value);

        var frozenPath = Path.GetFullPath(D11Required("CA_V8_D11_FROZEN_EVIDENCE"));
        var frozenHash = BoundedHash(frozenPath);
        Assert.Equal(prepared.AcceptedFrozenValidationSha256, frozenHash);
        var frozen = await ReadValidationAsync(frozenPath, cancellation);
        RequireModelFreeValidation(frozen, D11FrozenAcceptedCommit, "V8_D11_FROZEN_CONTROLS_PASS",
            ["format", "build", "scoped-adapter", "backend", "ef", "owner-read-only-scoped-preparation", "frozen-diagnostic-controls"]);
        var frozenReviewPath = Path.GetFullPath(Field(frozen, "privateReview"));
        Assert.Equal(prepared.AcceptedFrozenReviewSha256, BoundedHash(frozenReviewPath));

        var controls = new List<object>();
        var controlRoot = Path.GetFullPath(Field(validation, "controlDirectory"));
        foreach (var control in new[] { "clean", "corrected", "tampered-files", "tampered-database" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(controlRoot, control)).Order(StringComparer.Ordinal))
            {
                PrivateDataDirectory.ValidateFile(file);
                controls.Add(new { Control = control, Name = Path.GetFileName(file), Sha256 = BoundedHash(file) });
            }
        }

        Assert.Equal(prepared.ScriptedControlEvidenceSha256, CanonicalJson.Hash(controls).Value);
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        await RequireCommissioningModelsAsync(scoped.Preparation.ModelPins, defaults, catalog, cancellation);
        var technicalLeadDigest = await catalog.DigestAsync(defaults.Interview, cancellation);
        Assert.NotNull(technicalLeadDigest);
        var roles = D11RolePins(scoped.Preparation.ModelPins, defaults.Interview, technicalLeadDigest!);
        Assert.Equal(CanonicalJson.Hash(prepared.RolePins), CanonicalJson.Hash(roles));
        Assert.Equal(prepared.ServerVersion, await catalog.ReadAsync(cancellation));

        var originalPath = Path.Combine(OriginalWorkspace, "positive.review.json");
        var originalHash = BoundedHash(originalPath);
        var original = (await ReadBoundedJsonAsync(originalPath, cancellation))
            .Deserialize<ActualCandidateReviewPackage>(CandidatePreparationJson)!;
        var pins = original.BinderPins;
        Assert.Equal(repository, pins.RepositoryRoot);
        _ = NativeEvaluationBinderRequest.PrepareInspection(pins);
        foreach (var file in original.AdditionalPins.GetProperty("cleanup").EnumerateObject())
        {
            EvaluationBinderPins.RequireFile(Path.Combine(repository, file.Name), file.Value.GetString()!);
        }

        EvaluationBinderPins.RequireFile(Path.Combine(repository, PilotInspectorBinding.InspectorPath), Field(original.AdditionalPins, "inspector"));
        EvaluationBinderPins.RequireFile(Path.Combine(repository, PilotInspectorBinding.BridgePath), Field(original.AdditionalPins, "transportBridge"));
        BehavioralDriverBinding driver;
        using (var inspector = TestHost.Open())
        {
            await using var db = await inspector.Services.GetRequiredService<IDbContextFactory<AppDbContext>>()
                .CreateDbContextAsync(cancellation);
            try
            {
                var observation = await NativeDriverQualification.InspectAsync(db, pins,
                    original.Mapping.Binding.Driver.EvaluatorSha256, cancellation);
                driver = BehavioralDriverEvidenceSource.Bind(observation, pins);
            }
            catch (DomainException error) when (error.Error == ErrorCode.PilotTransportResponseInvalid)
            {
                // The pinned transport already filters the BLOCKED reason to a bounded
                // allowlisted category. Never print raw child stdout, stderr or source.
                var exitCode = error.Data["TransportExitCode"] is int code ? code.ToString() : "unavailable";
                var stdoutBytes = error.Data["TransportStdoutBytes"] is int stdout ? stdout.ToString() : "unavailable";
                var stderrBytes = error.Data["TransportStderrBytes"] is int stderr ? stderr.ToString() : "unavailable";
                var reason = error.Data["TransportBlockedReason"] as string ?? "unavailable";
                throw new InvalidOperationException(
                    $"D11 real-driver inspection refused: PILOT_TRANSPORT_RESPONSE_INVALID; exit={exitCode}; stdoutBytes={stdoutBytes}; stderrBytes={stderrBytes}; blockedReason={reason}.",
                    error);
            }

            Assert.Equal(CanonicalJson.Hash(original.Mapping.Binding.Driver), CanonicalJson.Hash(driver));
            Assert.False(await db.InferenceLeases.AnyAsync(cancellation));
            Assert.False(await db.NativePilotAdmissions.AnyAsync(cancellation));
            Assert.False(await db.NativeDispatchObligations.AnyAsync(cancellation));
        }

        Assert.Equal(acceptedHash, BoundedHash(acceptedPath));
        Assert.Equal(reviewHash, BoundedHash(reviewPath));
        Assert.Equal(frozenHash, BoundedHash(frozenPath));
        Assert.Equal(originalHash, BoundedHash(originalPath));
        Assert.Equal(prepared.RefreshedScopedReviewSha256, BoundedHash(refreshedPath));
        Assert.Equal(prepared.AcceptedFrozenReviewSha256, BoundedHash(frozenReviewPath));
        return (new D11LiveBinding("v8-d11-live-source-only-v1", commit, scoped, acceptedHash, reviewHash,
            frozenHash, prepared.AcceptedFrozenReviewSha256, originalHash, prepared.ScriptedControlEvidenceSha256,
            roles, prepared.ServerVersion, driver, prepared.CorrectivePolicy), original);
    }

    private static string D11LiveLedgerPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodingAssistant-V8-CorrectiveCohort", D11Draft);

    [Fact]
    public async Task D11_live_preview_or_exact_source_only_commission()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D11_LIVE_ADAPTER") != "1")
        {
            Assert.Skip("Explicit owner-local live adapter; no inference in normal validation.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var commit = D11Required("CA_V8_COMMIT");
        Assert.Matches("^[a-f0-9]{40}$", commit);
        var phase = D11Required("CA_V8_D11_LIVE_PHASE");
        Assert.Contains(phase, new[] { "Prepare", "Commission" });
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(Token);
        budget.CancelAfter(TimeSpan.FromHours(2));
        var token = budget.Token;
        var directory = D11LiveLedgerPath();
        var hostDirectory = directory + "-host";
        Assert.False(Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any());
        Assert.False(Directory.Exists(hostDirectory));
        var (binding, original) = await CaptureD11LiveBindingAsync(commit, token);
        var report = Path.GetFullPath(D11Required("CA_V8_D11_LIVE_REPORT"));
        var reportDirectory = Path.GetDirectoryName(report)!;
        Assert.False(Directory.Exists(reportDirectory));
        PrivateDataDirectory.Ensure(reportDirectory);
        if (phase == "Prepare")
        {
            new BoundedCommissionLedger(reportDirectory).WriteOnce(Path.GetFileName(report), new
            {
                commit,
                phase,
                stage = "AwaitingExactD11LiveSourceOnlyAuthorization",
                passed = true,
                binding,
                bindingSha256 = binding.Digest(),
                confirmation = binding.Confirmation(),
                historicalEvidenceReadbackPassed = true,
                realDriverInspected = true,
                cohortCommissioned = false,
                actualInferenceRequested = false,
                generatedSourceExecuted = false,
                executionEnabled = false,
                coverageApproved = false,
                runtimeQualified = false,
                productAccepted = false,
                generationAdmissionEnabled = false,
                correctiveAdmissionEnabled = false,
            });
            return;
        }

        var validationPath = Path.GetFullPath(D11Required("CA_V8_D11_LIVE_VALIDATION"));
        var validationHash = BoundedHash(validationPath);
        var validation = await ReadValidationAsync(validationPath, token);
        RequireModelFreeValidation(validation, commit, "V8_D11_LIVE_ADAPTER_PASS", D11LiveValidationStages);
        var previewPath = Path.GetFullPath(Field(validation, "privateReview"));
        var previewHash = BoundedHash(previewPath);
        var preview = await ReadBoundedJsonAsync(previewPath, token);
        RequireD11InertReport(preview);
        Assert.Equal(commit, Field(preview, "commit"));
        Assert.Equal("Prepare", Field(preview, "phase"));
        Assert.Equal("AwaitingExactD11LiveSourceOnlyAuthorization", Field(preview, "stage"));
        Assert.True(preview.GetProperty("realDriverInspected").GetBoolean());
        Assert.True(preview.GetProperty("historicalEvidenceReadbackPassed").GetBoolean());
        Assert.Equal(binding.Digest(), Field(validation, "bindingSha256"));
        Assert.Equal(binding.Confirmation(), Field(preview, "confirmation"));
        var consent = D11Required("CA_V8_D11_LIVE_CONFIRMATION");
        RequireD11LiveConfirmation(binding, preview.GetProperty("binding"), Field(preview, "bindingSha256"), consent);

        // All report, model, historical DB and real-driver evidence is recaptured before
        // a one-way draft-keyed claim; no recovery branch may reopen the budget.
        var (fresh, _) = await CaptureD11LiveBindingAsync(commit, token);
        RequireD11LiveConfirmation(binding, JsonSerializer.SerializeToElement(fresh, CandidatePreparationJson),
            fresh.Digest(), consent);
        Assert.Equal(validationHash, BoundedHash(validationPath));
        Assert.Equal(previewHash, BoundedHash(previewPath));
        var ledger = new D11ScopedLedger(directory, binding.Scoped, requireReviewPackage: true, live: binding);
        ledger.Claim(preview.GetProperty("binding"), binding.Digest(), consent);
        var writer = new BoundedCommissionLedger(directory);
        writer.WriteOnce("validated-preview.json", new { ValidationSha256 = validationHash, PreviewSha256 = previewHash });

        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        async Task RequireEnvironmentAsync(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            Assert.Equal(validationHash, BoundedHash(validationPath));
            Assert.Equal(previewHash, BoundedHash(previewPath));
            Assert.Equal(binding.PreparationValidationSha256, BoundedHash(D11Required("CA_V8_D11_COMMISSION_PREPARATION_EVIDENCE")));
            Assert.Equal(binding.FrozenValidationSha256, BoundedHash(D11Required("CA_V8_D11_FROZEN_EVIDENCE")));
            Assert.Equal(binding.OriginalCandidateSha256, BoundedHash(Path.Combine(OriginalWorkspace, "positive.review.json")));
            _ = NativeEvaluationBinderRequest.PrepareInspection(original.BinderPins);
            await RequireCommissioningModelsAsync(binding.Scoped.Preparation.ModelPins, defaults, catalog, cancellation);
            Assert.Equal(binding.ServerVersion, await catalog.ReadAsync(cancellation));
            var lead = binding.Roles.Single(pin => pin.Purpose == AgentPurpose.TechnicalLead);
            Assert.Equal(lead.Model, defaults.Interview);
            Assert.Equal(lead.Digest, await catalog.DigestAsync(defaults.Interview, cancellation));
        }

        void Register(IServiceCollection services)
        {
            services.AddSingleton<IContractAwareAdmissionGate>(ledger);
            services.AddSingleton<ICorrectiveQualificationAdmissionGate>(ledger);
            services.AddSingleton(defaults);
            services.AddSingleton<IModelCatalog>(catalog);
            services.AddSingleton<IChatClientFactory>(provider =>
                new D11ActualClientFactory(provider.GetRequiredService<ILoggerFactory>(), binding.Roles));
            services.AddSingleton(provider => new D11PinnedInvoker(provider.GetRequiredService<AgentInvoker>(),
                binding.Roles, async (call, cancellation) =>
                {
                    await ledger.RequireActiveCallAsync(call, cancellation);
                    await RequireEnvironmentAsync(cancellation);
                }));
            services.AddSingleton<IAgentInvoker>(provider => provider.GetRequiredService<D11PinnedInvoker>());
            services.AddSingleton<IReceiptBoundAgentInvoker>(provider => provider.GetRequiredService<D11PinnedInvoker>());
        }

        var previousPins = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        Assert.Null(previousPins);
        Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
            JsonSerializer.Serialize(original.BinderPins, CandidatePreparationJson));
        var packages = new List<D11CandidatePackage>();
        var stage = "ClaimConsumed";
        var actualInferenceRequested = false;
        var passed = false;
        try
        {
            using var local = TestHost.Open(hostDirectory, retainDataDirectory: true, qualificationServices: Register);
            var services = local.Services;
            var workflow = new VerificationScopeTests(local);
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var jobs = services.GetRequiredService<JobRunner>();
            var engineering = services.GetRequiredService<EngineeringService>();
            foreach (var scenario in binding.Scoped.Preparation.Scenarios)
            {
                stage = scenario.Scenario + ":Preflight";
                await RequireEnvironmentAsync(token);
                var scoped = await ReadD11ScopedBindingAsync(commit, D11Required("CA_V8_D11_PREPARATION_EVIDENCE"),
                    D11Required("CA_V8_REPO"), token, requireUnconsumed: false);
                Assert.Equal(binding.Scoped.Digest(), scoped.Digest());
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    Assert.False(await db.Projects.AnyAsync(row => row.RequestId == scenario.RequestId, token));
                }

                var planned = await CreateD11PlanAsync(services, scenario, token, defaults.Coder);
                var grant = ledger.Reserve(scenario.Scenario, scenario.RequestId, planned.Plan);
                stage = scenario.Scenario + ":InitialEngineering";
                actualInferenceRequested = true;
                var started = await engineering.StartAsync(planned.Project,
                    new StartEngineeringRunRequest(planned.Plan.Revision, planned.Plan.PlanSha256), token, grant);
                var job = started.Run.JobId ?? throw new InvalidOperationException("Missing exact D11 initial job.");
                writer.WriteOnce(scenario.Scenario + ".run", new { ProjectId = planned.Project.Value, RunId = started.Run.Id, JobId = job.Value });
                var result = await jobs.WaitAsync(job, token);
                writer.WriteOnce(scenario.Scenario + ".job-result", new { State = result.State.ToString(), result.ErrorCode });
                Assert.Equal(JobState.Succeeded, result.State);

                var final = started.Run.Id;
                stage = scenario.Scenario + ":FrozenDiagnostic";
                if (scenario.Scenario == "positive")
                {
                    try
                    {
                        await using var db = await contexts.CreateDbContextAsync(token);
                        await ledger.CompletePositiveAsync(db, planned.Project, final, original, token);
                    }
                    catch (D11CorrectiveRequiredException)
                    {
                        stage = "positive:BoundedCorrectiveConvergence";
                        final = await workflow.D11ConvergePositiveAsync(ledger, planned.Project, final, token);
                        stage = "positive:FinalChildDiagnostic";
                        await using var db = await contexts.CreateDbContextAsync(token);
                        await ledger.CompletePositiveAsync(db, planned.Project, final, original, token);
                    }
                }
                else
                {
                    await using var db = await contexts.CreateDbContextAsync(token);
                    await ledger.CompleteNegativeAsync(db, planned.Project, final, original, token);
                }

                stage = scenario.Scenario + ":IndependentMappingPreparation";
                await RequireEnvironmentAsync(token);
                var package = await CaptureD11CandidateAsync(services, binding.Scoped, scenario, planned.Project, final,
                    token, binding.Digest(), binding.Driver);
                ledger.RecordReviewPackage(package);
                packages.Add(package);
            }

            Assert.Equal(2, packages.Count);
            Assert.NotEqual(packages[0].ProjectId, packages[1].ProjectId);
            Assert.Equal("ChecksPassedNotVerified", packages[0].ExpectedOutcome);
            Assert.Equal("TestsFailed", packages[1].ExpectedOutcome);
            Assert.Equal(new[] { "history:2", "history:3" }, packages[1].DeliberateFailureCriteria);
            Assert.All(packages, package => Assert.False(package.MappingApproved || package.ExecutionEnabled));
            await RequireEnvironmentAsync(token);
            stage = "AwaitingSeparateExactMappingApprovals";
            passed = true;
        }
        finally
        {
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable, previousPins);
            // One terminal immutable result. A process interruption or failed stage never
            // refunds the claim or permits another commission. Private ledger holds source.
            new BoundedCommissionLedger(reportDirectory).WriteOnce(Path.GetFileName(report), new
            {
                commit,
                phase,
                stage,
                passed,
                bindingSha256 = binding.Digest(),
                ledgerDirectory = directory,
                hostDirectory,
                cohortCommissioned = true,
                actualInferenceRequested,
                generatedSourceExecuted = false,
                executionEnabled = false,
                coverageApproved = false,
                runtimeQualified = false,
                productAccepted = false,
                candidates = packages.Select(package => new
                {
                    package.Scenario,
                    package.ProjectId,
                    package.RootRunId,
                    package.FinalRunId,
                    package.ExpectedOutcome,
                    package.Mapping.ApprovalSha256,
                    package.Mapping.Confirmation,
                    ReviewFile = Path.Combine(directory, package.Scenario + ".review-package.json"),
                }).ToArray(),
            });
        }
    }
}
