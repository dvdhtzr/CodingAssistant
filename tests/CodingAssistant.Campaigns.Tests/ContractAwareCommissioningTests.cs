using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Jobs;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D7FixtureModel = "qwen2.5-coder:14b";

    private static D7CommissionBinding D7FixtureBinding()
    {
        var hash = new string('a', 64);
        var prior = new BoundedCommissionBinding("fixture", D4FailedCommit, BoundedDraftHash, hash, hash,
            hash, hash, hash, hash, hash, JsonSerializer.SerializeToElement(new
            {
                coder = D7FixtureModel,
                coderDigest = Sha256Hex.Of("digest:" + D7FixtureModel).Value,
                qa = "small:3b",
                qaDigest = Sha256Hex.Of("digest:small:3b").Value,
                reviewer = "qwen3-coder:30b",
                reviewerDigest = Sha256Hex.Of("digest:qwen3-coder:30b").Value,
                serverVersion = "fixture",
            }), HexId.New(), HexId.New());
        var preparation = CreateContractAwareBinding(D6ValidatedCommit, prior, hash, hash, hash) with
        {
            ConsumedBindingSha256 = FailedBoundedBinding,
        };
        return new D7CommissionBinding(D7Version, new string('c', 40), preparation, hash, hash);
    }

    private static JsonElement D7Element(D7CommissionBinding binding) =>
        JsonSerializer.SerializeToElement(binding, CandidatePreparationJson);

    private static void ClaimD7Fixture(D7CommissionLedger ledger, D7CommissionBinding binding) =>
        ledger.Claim(D7Element(binding), binding.Digest(), binding.Confirmation());

    private static Task ClaimCommissioningFixtureAsync(D7CommissionLedger ledger, D7CommissionBinding binding,
        D9SuccessorBinding? successor)
    {
        if (successor is not null)
        {
            return ClaimD9FixtureAsync(ledger, successor);
        }

        ClaimD7Fixture(ledger, binding);
        return Task.CompletedTask;
    }

    [Fact]
    public void Contract_aware_commissioning_claim_refuses_stale_tampered_torn_and_replayed_authority()
    {
        var binding = D7FixtureBinding();
        var directory = Path.Combine(Path.GetTempPath(), "ca-d7-" + HexId.New());
        PrivateDataDirectory.Ensure(directory);
        try
        {
            var ledger = new D7CommissionLedger(directory, binding);
            foreach (var changed in new[]
            {
                binding with { Commit = D6ValidatedCommit },
                binding with { PreparationReportSha256 = new string('b', 64) },
                binding with { PreparationValidationSha256 = new string('b', 64) },
                binding with { Preparation = binding.Preparation with { DraftId = BoundedDraftHash } },
                binding with { Preparation = binding.Preparation with { MaximumModelAttemptsPerTask = 4 } },
                binding with { Preparation = binding.Preparation with { MaximumRepairAdmissions = 1 } },
                binding with { Preparation = binding.Preparation with { ModelPins = JsonSerializer.SerializeToElement(new { coder = "other" }) } },
            })
            {
                Assert.Throws<InvalidOperationException>(() => ledger.Claim(D7Element(changed), changed.Digest(), changed.Confirmation()));
                Assert.False(ledger.Consumed);
            }

            Assert.Throws<InvalidOperationException>(() => ledger.Claim(D7Element(binding), binding.Digest(),
                "AUTHORIZE V8 CONTRACT-AWARE COHORT " + binding.Preparation.Digest()));
            Assert.False(ledger.Consumed);
            ClaimD7Fixture(ledger, binding);
            Assert.True(ledger.Consumed);
            Assert.Throws<IOException>(() => ClaimD7Fixture(new D7CommissionLedger(directory, binding), binding));
            Assert.Throws<InvalidOperationException>(() => new D7CommissionLedger(directory, binding).WriteOnce("replayed", new { }));
            var claim = Path.Combine(directory, "commission.claim");
            File.AppendAllText(claim, " ");
            Assert.Throws<InvalidOperationException>(() => ledger.WriteOnce("tampered", new { }));

            var torn = Path.Combine(directory, "torn");
            PrivateDataDirectory.Ensure(torn);
            var tornClaim = Path.Combine(torn, "commission.claim");
            File.WriteAllBytes(tornClaim, []);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tornClaim, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            Assert.Throws<IOException>(() => ClaimD7Fixture(new D7CommissionLedger(torn, binding), binding));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Contract_aware_commissioning_host_requires_exact_live_plan_reservation_and_single_admission(bool useSuccessor)
    {
        var successor = useSuccessor ? D9FixtureBinding() : null;
        var binding = successor?.Effective() ?? D7FixtureBinding();
        var directory = Path.Combine(Path.GetTempPath(), "ca-d7-" + HexId.New());
        var ledger = new D7CommissionLedger(directory, binding, successor);
        try
        {
            using var local = TestHost.Open(qualificationServices: services => services.AddSingleton<IContractAwareAdmissionGate>(ledger));
            ledger.AttachServices(local.Services);
            var positive = binding.Preparation.Scenarios[0];
            var negative = binding.Preparation.Scenarios[1];
            var first = await CreateActualCandidatePlanAsync(local.Services, positive.Scenario, D7FixtureModel, Token,
                boundedRequestId: positive.RequestId, contractAware: true);
            var second = await CreateActualCandidatePlanAsync(local.Services, negative.Scenario, D7FixtureModel, Token,
                boundedRequestId: negative.RequestId, contractAware: true);
            var store = local.Services.GetRequiredService<IEngineeringStore>();
            Task<EngineeringRunState> Admit(EngineeringAdmission admission) =>
                Task.FromResult(EngineeringRunState.Admit(admission.Planning, D7FixtureModel, DateTimeOffset.UtcNow));
            var fabricated = new BoundedGenerationAdmission(ledger.AuthorityDigest, ContractAwareDraftId, positive.Scenario,
                positive.RequestId, first.Project.Value, first.Plan.PlanSha256, D7FixtureModel);
            await Assert.ThrowsAsync<DomainException>(() => store.AdmitAsync(first.Project, Admit, Token));
            Assert.NotNull(await Record.ExceptionAsync(() => store.AdmitAsync(first.Project, Admit, Token, fabricated)));
            await ClaimCommissioningFixtureAsync(ledger, binding, successor);
            Assert.NotNull(await Record.ExceptionAsync(() => store.AdmitAsync(first.Project, Admit, Token, fabricated)));
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(positive.Scenario, HexId.New(), first.Plan));
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(positive.Scenario, positive.RequestId, second.Plan));
            var grant = ledger.Reserve(positive.Scenario, positive.RequestId, first.Plan);
            Assert.Equal(fabricated, grant);
            if (successor is not null)
            {
                Assert.NotNull(await Record.ExceptionAsync(() => store.AdmitAsync(first.Project, Admit, Token,
                    grant with { CommissionBindingSha256 = successor.Prior.Digest() })));
            }
            Assert.Throws<IOException>(() => ledger.Reserve(positive.Scenario, positive.RequestId, first.Plan));
            foreach (var wrong in new[]
            {
                grant with { CommissionBindingSha256 = new string('b', 64) },
                grant with { DraftSha256 = BoundedDraftHash },
                grant with { PlanSha256 = new string('b', 64) },
                grant with { Model = "small:3b" },
                grant with { Scenario = negative.Scenario },
                grant with { ProjectId = second.Project.Value },
            })
            {
                Assert.NotNull(await Record.ExceptionAsync(() => store.AdmitAsync(first.Project, Admit, Token, wrong)));
            }

            var slotPath = Path.Combine(directory, "positive.admission");
            var exactSlot = File.ReadAllBytes(slotPath);
            File.WriteAllText(slotPath, "{}");
            Assert.NotNull(await Record.ExceptionAsync(() => store.AdmitAsync(first.Project, Admit, Token, grant)));
            File.WriteAllBytes(slotPath, exactSlot);
            var contexts = local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using (var db = await contexts.CreateDbContextAsync(Token))
            {
                Assert.False(await db.EngineeringRuns.AnyAsync(row => row.ProjectId == first.Project, Token));
                Assert.False(await db.ActivityEvents.AnyAsync(row => row.ProjectId == first.Project &&
                    row.Kind == "BoundedGenerationAdmitted", Token));
            }

            var admitted = await store.AdmitAsync(first.Project, Admit, Token, grant);
            Assert.True(File.Exists(Path.Combine(directory, "positive.host-admission")));
            Assert.False(await store.AdmitContractAwareJobAsync(first.Project, JobId.Parse(HexId.New()),
                new EngineeringRunJob(first.Project.Value, admitted.Run.Id, grant.Digest()), Token));
            await Assert.ThrowsAsync<DomainException>(() => store.AdmitAsync(first.Project, Admit, Token, grant));
            ledger.WriteOnce("positive.job-result", new { State = "Succeeded" });
            ledger.WriteOnce("positive.complete.json", new { Fabricated = true });
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
            Assert.Equal(0, local.Chat.EngineerCalls);
            await using var final = await contexts.CreateDbContextAsync(Token);
            Assert.Equal(1, await final.EngineeringRuns.CountAsync(row => row.ProjectId == first.Project, Token));
            Assert.False(await final.EngineeringRuns.AnyAsync(row => row.ProjectId == second.Project, Token));
            Assert.False(await final.InferenceLeases.AnyAsync(Token));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Contract_aware_commissioning_exhaustion_and_interruption_are_terminal(bool interrupt, bool useSuccessor)
    {
        var successor = useSuccessor ? D9FixtureBinding() : null;
        var binding = successor?.Effective() ?? D7FixtureBinding();
        var directory = Path.Combine(Path.GetTempPath(), "ca-d7-" + HexId.New());
        var ledger = new D7CommissionLedger(directory, binding, successor);
        try
        {
            using var local = TestHost.Open(qualificationServices: services => services.AddSingleton<IContractAwareAdmissionGate>(ledger));
            ledger.AttachServices(local.Services);
            await ClaimCommissioningFixtureAsync(ledger, binding, successor);
            var positive = binding.Preparation.Scenarios[0];
            var negative = binding.Preparation.Scenarios[1];
            var first = await CreateActualCandidatePlanAsync(local.Services, positive.Scenario, D7FixtureModel, Token,
                boundedRequestId: positive.RequestId, contractAware: true);
            var second = await CreateActualCandidatePlanAsync(local.Services, negative.Scenario, D7FixtureModel, Token,
                boundedRequestId: negative.RequestId, contractAware: true);
            var grant = ledger.Reserve(positive.Scenario, positive.RequestId, first.Plan);
            local.Chat.EngineerReply = "{}";
            var gate = new ScriptedChat.ReplyGate();
            if (interrupt)
            {
                local.Chat.EngineerGate = gate;
            }

            var service = local.Services.GetRequiredService<EngineeringService>();
            var started = await service.StartAsync(first.Project, new StartEngineeringRunRequest(first.Plan.Revision, first.Plan.PlanSha256),
                Token, grant);
            var jobId = started.Run.JobId!.Value;
            try
            {
                if (interrupt)
                {
                    await gate.Entered.Task.WaitAsync(TestLimits.Stuck, Token);
                    await service.CancelAsync(first.Project, started.Run.Id, Token);
                }
            }
            finally
            {
                gate.Release.TrySetResult();
            }

            var jobs = local.Services.GetRequiredService<JobRunner>();
            var job = await jobs.WaitAsync(jobId, Token);
            Assert.NotEqual(JobState.Succeeded, job.State);
            Assert.Equal(interrupt ? 1 : 3, local.Chat.EngineerCalls);
            Assert.True(File.Exists(Path.Combine(directory, "positive.dispatch")));
            await jobs.RecoverAsync(Token);
            await service.RecoverAsync(Token);
            Assert.Equal(interrupt ? 1 : 3, local.Chat.EngineerCalls);
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
            await Assert.ThrowsAsync<IOException>(() => ClaimCommissioningFixtureAsync(
                new D7CommissionLedger(directory, binding, successor), binding, successor));
            await Assert.ThrowsAsync<DomainException>(() => service.StartAsync(first.Project,
                new StartEngineeringRunRequest(first.Plan.Revision, first.Plan.PlanSha256, started.Run.Id), Token, grant));
            await using var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            Assert.False(await db.EngineeringSourceWrites.AnyAsync(row => row.RunId == started.Run.Id, Token));
            Assert.False(await db.EngineeringSourceProvenance.AnyAsync(row => row.RunId == started.Run.Id, Token));
            Assert.False(await db.EngineeringRuns.AnyAsync(row => row.ProjectId == second.Project, Token));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static string D7FixtureReply(bool history)
    {
        // Inert source text for host/provenance tests, NOT a behavioral calculator or
        // evidence of mandatory independent source diagnostics. No script is run.
        var html = "<!DOCTYPE html><html><head><title>Fixture</title><script src=\"app.js\" defer></script></head>" +
            "<body><output id=\"display\">0</output><button>2</button><button>3</button><button>Add</button>" +
            "<button>Equals</button><button>Clear</button><button>Back recall</button><button>History</button>" +
            (history ? "<section aria-label=\"Calculation history\"><ul></ul></section>" : "") + "</body></html>";
        return JsonSerializer.Serialize(new
        {
            summary = history ? "Add the inert history fixture." : "Add the inert arithmetic fixture.",
            files = new[]
            {
                new { path = "index.html", purpose = "Offline markup fixture", content = html },
                new { path = "app.js", purpose = "Inert linked script fixture", content = history ? "const historyEntries = [];" : "const arithmetic = 0;" },
            },
            verificationNotes = new[] { "Source-only fixture; do not execute." },
        });
    }

    private static async Task<ActualCandidateReviewPackage> D7FixtureCandidateAsync(TestHost local, D7CommissionLedger ledger,
        D7CommissionBinding binding, ContractAwareScenario scenario, ProjectId project, string runId, CancellationToken token)
    {
        var contexts = local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(token);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, token);
        var scope = StaticWebVerificationScope.Preview(source);
        Assert.Equal("SCOPE_CANDIDATE", scope.Status);
        Assert.False(scope.ExecutionEnabled);
        var archive = StaticWebSourceArchive.Build(source, scope.ReviewBindingSha256!);
        var files = source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray();
        ledger.WriteOnce(scenario.Scenario + ".source.json", new { Scope = scope, SourceFiles = files });
        var packageHash = BoundedHash(Path.Combine(ledger.DirectoryPath, scenario.Scenario + ".source.json"));
        // Synthetic diagnostic only for isolated model-free receipt integration tests.
        // The actual adapter has no path that fabricates this result.
        var diagnostic = JsonSerializer.SerializeToElement(new
        {
            version = BoundedSourceDiagnostic.Version,
            classification = "SOURCE_ONLY_CONTRACT_DIAGNOSTIC",
            sourceSha256 = scope.SourceFingerprint,
            packageSha256 = packageHash,
            disposition = "NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS",
            generatedSourceExecuted = false,
            executionEnabled = false,
            runtimeQualified = false,
            productAccepted = false,
            coverageApproved = false,
            findings = Array.Empty<object>(),
            buildPreflight = new { passed = true },
            criterionDiagnostics = QualifiedCalculatorOutline.Tasks.SelectMany(task =>
                task.AcceptanceCriteria.Select((criterion, index) => new
                {
                    id = task.Id + ":" + (index + 1),
                    text = criterion,
                    verification = "NOT_VERIFIED",
                    findings = Array.Empty<object>(),
                })).ToArray(),
        });
        ledger.WriteOnce(scenario.Scenario + ".diagnostic.json", diagnostic);
        var receipt = new BoundedSourceDiagnosticReceipt(BoundedSourceDiagnostic.Version, project.Value, runId,
            scope.SourceFingerprint!, scope.LineageSha256!, scope.PlanSha256, scope.SpecificationSha256, scope.ArchitectureSha256,
            BoundedSourceDiagnostic.CriteriaSha256(source), ledger.AuthorityDigest, binding.Preparation.DiagnosticSha256,
            packageHash, CanonicalJson.Hash(diagnostic).Value, "NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS");
        await EfBoundedSourceDiagnosticEvidence.RecordAsync(db, project, receipt, token);
        ledger.WriteOnce(scenario.Scenario + ".diagnostic-receipt.json", receipt);
        var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(row => row.RunId == runId)
            .OrderBy(row => row.Sequence).ToArrayAsync(token);
        var provenance = new List<ActualCandidateSourceReceipt>();
        foreach (var write in writes)
        {
            var proof = await db.EngineeringSourceProvenance.AsNoTracking().SingleAsync(row =>
                row.RunId == runId && row.LeaseId == write.LeaseId, token);
            var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(row => row.ProjectId == project && row.Id == write.LeaseId, token);
            provenance.Add(new ActualCandidateSourceReceipt(write.Sequence, proof.WorkItemId, lease.Id, lease.Model,
                lease.ModelDigest!, lease.ResponseSha256!, write.BeforeSourceSha256, write.AfterSourceSha256, proof.ChangesSha256));
        }

        var mappings = EvaluationCases.Select((name, index) =>
            new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
        var request = new BehavioralCoveragePreviewRequest(new BehavioralReviewRequest(runId, scope.SourceFingerprint!,
            scope.LineageSha256, mappings), mappings.Select((item, index) =>
                new BehavioralCriterionObligations(item.CriterionId, [new(item.Cases[0], ExpectedAssertionOperations[index])])).ToArray());
        var mapping = await local.Services.GetRequiredService<IBehavioralMappingStore>().PrepareAsync(project, request, token);
        var hash = new string('a', 64);
        var fixturePins = new NativeEvaluationBinderPins("fixture", "fixture", hash, "fixture", hash,
            new Dictionary<string, string>(), "fixture", hash);
        return new ActualCandidateReviewPackage(CandidatePreparationVersion, binding.Commit, scenario.Scenario,
            scenario.ExpectedOutcome, project.Value, runId, D7FixtureModel, Field(binding.Preparation.ModelPins, "coderDigest"),
            Field(binding.Preparation.ModelPins, "qa"), Field(binding.Preparation.ModelPins, "qaDigest"),
            Field(binding.Preparation.ModelPins, "serverVersion"), scenario.Specification, scenario.Outline,
            scope, archive.ArchiveSha256, archive.BindingSha256, provenance, files, request, mapping, fixturePins, [],
            JsonSerializer.SerializeToElement(new { fixture = true }));
    }

    [Theory]
    [InlineData("valid", false)]
    [InlineData("valid", true)]
    [InlineData("diagnostic", false)]
    [InlineData("diagnostic", true)]
    [InlineData("provenance", false)]
    [InlineData("provenance", true)]
    [InlineData("mapping", false)]
    [InlineData("mapping", true)]
    [InlineData("files-after-completion", false)]
    [InlineData("files-after-completion", true)]
    [InlineData("database-after-completion", false)]
    [InlineData("database-after-completion", true)]
    public async Task Contract_aware_commissioning_positive_gate_requires_diagnostic_provenance_and_mapping(string control, bool useSuccessor)
    {
        var successor = useSuccessor ? D9FixtureBinding() : null;
        var binding = successor?.Effective() ?? D7FixtureBinding();
        var directory = Path.Combine(Path.GetTempPath(), "ca-d7-" + HexId.New());
        var ledger = new D7CommissionLedger(directory, binding, successor);
        try
        {
            using var local = TestHost.Open(qualificationServices: services =>
            {
                services.AddSingleton<IContractAwareAdmissionGate>(ledger);
                services.AddSingleton<IBehavioralDriverEvidenceSource>(new MappingDriverFixture());
            });
            ledger.AttachServices(local.Services);
            await ClaimCommissioningFixtureAsync(ledger, binding, successor);
            var positive = binding.Preparation.Scenarios[0];
            var negative = binding.Preparation.Scenarios[1];
            var first = await CreateActualCandidatePlanAsync(local.Services, positive.Scenario, D7FixtureModel, Token,
                boundedRequestId: positive.RequestId, contractAware: true);
            var second = await CreateActualCandidatePlanAsync(local.Services, negative.Scenario, D7FixtureModel, Token,
                boundedRequestId: negative.RequestId, contractAware: true);
            var service = local.Services.GetRequiredService<EngineeringService>();
            var jobs = local.Services.GetRequiredService<JobRunner>();
            async Task<string> GenerateAsync(ContractAwareScenario scenario, ProjectId project, CodingAssistant.Domain.Planning.ImplementationPlan plan,
                BoundedGenerationAdmission grant)
            {
                local.Chat.EngineerScript.Enqueue((D7FixtureReply(false), null));
                local.Chat.EngineerScript.Enqueue((D7FixtureReply(true), null));
                var state = await service.StartAsync(project, new StartEngineeringRunRequest(plan.Revision, plan.PlanSha256), Token, grant);
                var id = state.Run.JobId!.Value;
                ledger.WriteOnce(scenario.Scenario + ".run", new { ProjectId = project.Value, RunId = state.Run.Id, JobId = id.Value });
                var job = await jobs.WaitAsync(id, Token);
                ledger.WriteOnce(scenario.Scenario + ".job-result", new { State = job.State.ToString(), job.ErrorCode });
                Assert.Equal(JobState.Succeeded, job.State);
                return state.Run.Id;
            }

            var positiveRun = await GenerateAsync(positive, first.Project, first.Plan,
                ledger.Reserve(positive.Scenario, positive.RequestId, first.Plan));
            Assert.Equal(2, local.Chat.EngineerCalls);
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
            var candidate = await D7FixtureCandidateAsync(local, ledger, binding, positive, first.Project, positiveRun, Token);
            if (control == "diagnostic")
            {
                File.WriteAllText(Path.Combine(directory, "positive.diagnostic.json"), "{}");
            }
            else if (control == "provenance")
            {
                candidate = candidate with { Provenance = candidate.Provenance.Take(1).ToArray() };
            }
            else if (control == "mapping")
            {
                candidate = candidate with
                {
                    Mapping = candidate.Mapping with
                    {
                        Binding = candidate.Mapping.Binding with { PlanSha256 = new string('f', 64) },
                    },
                };
            }

            ledger.WriteOnce("positive.review.json", candidate);
            if (control is "diagnostic" or "provenance" or "mapping")
            {
                Assert.NotNull(await Record.ExceptionAsync(() => ledger.CompleteAsync(candidate, Token)));
                Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
                Assert.False(File.Exists(Path.Combine(directory, "negative-history-persistence.admission")));
                Assert.Equal(2, local.Chat.EngineerCalls);
                return;
            }

            await ledger.CompleteAsync(candidate, Token);
            if (control == "files-after-completion")
            {
                File.AppendAllText(Path.Combine(directory, "positive.diagnostic.json"), " ");
                Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
                Assert.Equal(2, local.Chat.EngineerCalls);
                return;
            }

            var negativeGrant = ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan);
            if (control == "database-after-completion")
            {
                await using (var db = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
                {
                    await db.ActivityEvents.Where(row => row.ProjectId == first.Project && row.Kind == "BoundedSourceDiagnosticRecorded")
                        .ExecuteUpdateAsync(set => set.SetProperty(row => row.PayloadJson, "{}"), Token);
                }

                Assert.NotNull(await Record.ExceptionAsync(() => service.StartAsync(second.Project,
                    new StartEngineeringRunRequest(second.Plan.Revision, second.Plan.PlanSha256), Token, negativeGrant)));
                Assert.False(File.Exists(Path.Combine(directory, "negative-history-persistence.host-admission")));
                Assert.Equal(2, local.Chat.EngineerCalls);
                return;
            }

            var negativeRun = await GenerateAsync(negative, second.Project, second.Plan, negativeGrant);
            var negativeCandidate = await D7FixtureCandidateAsync(local, ledger, binding, negative, second.Project, negativeRun, Token);
            ledger.WriteOnce(negative.Scenario + ".review.json", negativeCandidate);
            await ledger.CompleteAsync(negativeCandidate, Token);
            Assert.Equal(4, local.Chat.EngineerCalls);
            Assert.NotEqual(candidate.ProjectId, negativeCandidate.ProjectId);
            Assert.NotEqual(candidate.RunId, negativeCandidate.RunId);
            Assert.Throws<IOException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
            await using var final = await local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
            Assert.Equal(2, await final.EngineeringRuns.CountAsync(Token));
            Assert.Equal(4, await final.EngineeringSourceProvenance.CountAsync(Token));
            Assert.False(await final.ActivityEvents.AnyAsync(row => row.Kind == "BehavioralMappingApproved", Token));
            Assert.Empty(await final.NativePilotAdmissions.ToListAsync(Token));
            Assert.Empty(await final.NativeDispatchObligations.ToListAsync(Token));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
