using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Projects;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string CandidatePreparationVersion = "actual-calculation-journal-source-preparation-v1";
    private static readonly JsonSerializerOptions CandidatePreparationJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // Unlike SeedAsync, this harness never inserts synthetic inference leases or source writes.
    // Planning is an independently authored qualification fixture, not model-generated planning.
    // It has no executable confirmation input and no call to the qualification dispatch path.
    [Fact]
    public async Task Actual_local_engineer_prepares_distinct_inert_qualification_candidates()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_ACTUAL_CANDIDATE_PREPARATION") != "1")
        {
            Assert.Skip("Explicit Windows local-model source-only preparation.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing qualification input: " + key);
        var root = Required("CA_V8_REPO");
        var report = Required("CA_V8_REPORT");
        var commit = Required("CA_V8_COMMIT");
        var workspace = Path.Combine(Path.GetDirectoryName(report)!, "private-candidates");
        Assert.False(Directory.Exists(workspace), "A fresh retained workspace is required; never overwrite prior evidence.");
        PrivateDataDirectory.Ensure(workspace);
        var replacement = IsReplacementCohort;
        Assert.True(replacement, "The original cohort is retired; use replacement preparation.");
        var hostDirectory = CohortHostDirectory(workspace, replacement);
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var receipts = Required("CODINGASSISTANT_TEST_PILOT_RECEIPTS").Split(';');
        Assert.Equal(10, receipts.Length);
        Assert.Equal(10, receipts.Distinct(StringComparer.Ordinal).Count());
        static string Hash(string file) => Sha256Hex.Of(File.ReadAllBytes(file)).Value;
        var pins = new NativeEvaluationBinderPins(root, Required("CA_V8_NODE"), Required("CA_V8_NODE_SHA256"),
            Required("CA_V8_DOCKER"), Required("CA_V8_DOCKER_SHA256"),
            EvaluationBinderPins.PilotFiles.ToDictionary(name => name, name => Hash(Path.Combine(root, name)), StringComparer.Ordinal),
            Required("CA_V8_RECEIPT_NAME"), Required("CA_V8_RECEIPT_SHA256"));
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(90));
        var token = deadline.Token;
        var timer = Stopwatch.StartNew();
        var candidates = new List<ActualCandidateSummary>();
        var rejected = new List<object>();
        var facts = new Dictionary<string, object?>
        {
            ["passed"] = false,
            ["commit"] = commit,
            ["classification"] = "OWNER_LOCAL_ACTUAL_SOURCE_PREPARATION_NO_EXECUTION",
            ["version"] = CandidatePreparationVersion,
            ["cohort"] = ReplacementCohort,
            ["originalDispositionSha256"] = OriginalDisposition,
            ["originalCleanupReceiptSha256"] = OriginalCleanup,
            ["stage"] = "Inventory",
            ["workspace"] = workspace,
            ["model"] = defaults.Coder,
            ["qaModel"] = defaults.Qa,
            ["candidates"] = candidates,
            ["preflightRejectedGenerations"] = rejected,
            ["fixturePlanning"] = true,
            ["actualInferenceRequested"] = false,
            ["generatedSourceExecuted"] = false,
            ["coverageApproved"] = false,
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
        }

        // There is no scripted chat fallback. Only the actual source-generation role is admitted.
        void Register(IServiceCollection services)
        {
            services.AddSingleton(defaults);
            services.AddSingleton<IModelCatalog>(catalog);
            services.AddSingleton<IChatClientFactory>(provider =>
                new ActualCandidateEngineerFactory(provider.GetRequiredService<ILoggerFactory>(), defaults.Coder));
        }

        try
        {
            await SaveAsync();
            facts["stage"] = "OriginalEvidenceReadback";
            await SaveAsync();
            await RequireReplacementHistoryAsync(workspace, commit, false, token);
            facts["originalEvidenceReadbackPassed"] = true;
            var originalPackage = JsonSerializer.Deserialize<ActualCandidateReviewPackage>(
                await File.ReadAllBytesAsync(Path.Combine(OriginalWorkspace, "positive.review.json"), token), CandidatePreparationJson)!;
            Assert.Equal(CanonicalJson.Hash(originalPackage.BinderPins), CanonicalJson.Hash(pins));
            Assert.Equal(originalPackage.HistoricalReceiptNames, receipts);
            var inventory = await catalog.ListAsync(token);
            Assert.Contains(defaults.Coder, inventory);
            Assert.Contains(defaults.Qa, inventory);
            var digest = await catalog.DigestAsync(defaults.Coder, token);
            var qaDigest = await catalog.DigestAsync(defaults.Qa, token);
            var version = await catalog.ReadAsync(token);
            Assert.True(Sha256Hex.IsValid(digest));
            Assert.True(Sha256Hex.IsValid(qaDigest));
            Assert.True(EngineerProtocolQualification.IsVersion(version));
            Assert.Equal(originalPackage.Model, defaults.Coder);
            Assert.Equal(originalPackage.ModelDigest, digest);
            Assert.Equal(originalPackage.QaModel, defaults.Qa);
            Assert.Equal(originalPackage.QaModelDigest, qaDigest);
            Assert.Equal(originalPackage.ServerVersion, version);
            facts["modelDigest"] = digest;
            facts["qaModelDigest"] = qaDigest;
            facts["serverVersion"] = version;
            var resumed = await ReadReplacementResumeAsync(defaults.Coder, digest!, defaults.Qa, qaDigest!, version!, token);
            facts["resumedFromReportSha256"] = resumed?.ReportSha256;
            facts["resumedSourceRun"] = resumed?.RunId;
            facts["resumedGeneration"] = resumed?.Generation;
            facts["resumedSourceRevalidated"] = false;
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
                JsonSerializer.Serialize(pins, CandidatePreparationJson));

            using (var local = TestHost.Open(hostDirectory, retainDataDirectory: true, qualificationServices: Register))
            {
                var services = local.Services;
                Assert.NotNull(resumed);
                facts["stage"] = "PriorRejectedGenerationReadback";
                await SaveAsync();
                var resumedHints = await RevalidatePriorRejectedGenerationsAsync(services, resumed, workspace,
                    defaults.Coder, digest!, defaults.Qa, qaDigest!, version!, pins, receipts, rejected, token);
                facts["priorRejectedGenerationsRevalidated"] = true;
                await SaveAsync();
                foreach (var scenario in new[] { "positive", "negative-history-persistence" })
                {
                    var firstGeneration = scenario == "positive" ? resumed.Generation : 1;
                    string[] priorHints = scenario == "positive" ? resumedHints : [];
                    // Count all prior rejected generations against the original budget.
                    // Only a well-formed build-contract rejection admits another run.
                    for (var generation = firstGeneration; generation <= 3; generation++)
                    {
                        facts["generation"] = generation;
                        ProjectId project;
                        string runId;
                        var reuse = scenario == "positive" && generation == resumed.Generation;
                        if (reuse)
                        {
                            project = ProjectId.Parse(resumed!.ProjectId);
                            runId = resumed.RunId;
                            facts["activeProject"] = project.Value;
                            facts["activeRun"] = runId;
                            facts["stage"] = scenario + ":RetainedSourceReadback";
                            await SaveAsync();
                        }
                        else
                        {
                            facts["stage"] = scenario + ":Planning";
                            await SaveAsync();
                            var planned = await CreateActualCandidatePlanAsync(services, scenario, defaults.Coder, token, priorHints);
                            project = planned.Project;
                            facts["activeProject"] = project.Value;
                            facts["stage"] = scenario + ":ActualEngineering";
                            facts["actualInferenceRequested"] = true;
                            await SaveAsync();
                            var started = await services.GetRequiredService<EngineeringService>().StartAsync(project,
                                new StartEngineeringRunRequest(planned.Plan.Revision, planned.Plan.PlanSha256), token);
                            runId = started.Run.Id;
                            facts["activeRun"] = runId;
                            await SaveAsync();
                            var jobId = started.Run.JobId ?? throw new InvalidOperationException("Engineering job was not attached.");
                            var completed = await services.GetRequiredService<JobRunner>().WaitAsync(jobId, token);
                            facts["lastJobState"] = completed.State.ToString();
                            facts["lastJobError"] = completed.ErrorCode;
                            await SaveAsync();
                            Assert.Equal(JobState.Succeeded, completed.State);
                        }

                        facts["stage"] = scenario + ":SourceProvenanceAndMapping";
                        await SaveAsync();
                        ActualCandidateReviewPackage package;
                        try
                        {
                            package = await CaptureActualCandidateAsync(services, scenario, project, runId,
                                commit, defaults.Coder, digest!, defaults.Qa, qaDigest!, version!, pins, receipts, token,
                                allowScopeRejection: true);
                            if (reuse)
                            {
                                facts["resumedSourceRevalidated"] = true;
                            }
                        }
                        catch (CandidateScopeRejectedException rejection)
                        {
                            // The source, exact current plan, job and full write lineage have
                            // already been validated; only source compatibility is rejected.
                            var nameOfRejection = scenario + ".generation-" + generation + ".scope-rejected.json";
                            var pathOfRejection = Path.Combine(workspace, nameOfRejection);
                            Assert.False(File.Exists(pathOfRejection));
                            await File.WriteAllTextAsync(pathOfRejection, JsonSerializer.Serialize(rejection.Evidence, CandidatePreparationJson), token);
                            PrivateDataDirectory.ValidateFile(pathOfRejection);
                            rejected.Add(new
                            {
                                Scenario = scenario,
                                Generation = generation,
                                ProjectId = project.Value,
                                RunId = runId,
                                rejection.Evidence.SourceFingerprint,
                                Hints = rejection.Evidence.Hints,
                                ReviewFile = nameOfRejection,
                                ReviewFileSha256 = Hash(pathOfRejection),
                            });
                            priorHints = rejection.Evidence.Hints;
                            facts["lastScopeBlockers"] = rejection.Evidence.Scope.Blockers;
                            facts["lastSourcePreflightFindings"] = rejection.Evidence.FindingCodes;
                            if (reuse)
                            {
                                facts["resumedSourceRevalidated"] = true;
                            }

                            await SaveAsync();
                            continue;
                        }

                        // Source is written only as inert JSON text to an owner-private directory,
                        // not as runnable HTML/JS or extracted files. The durable DB is the authority.
                        var name = scenario + ".review.json";
                        var path = Path.Combine(workspace, scenario + ".generation-" + generation + ".review.json");
                        Assert.False(File.Exists(path));
                        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(package, CandidatePreparationJson), token);
                        PrivateDataDirectory.ValidateFile(path);
                        facts["stage"] = scenario + ":FrozenBuildPreflight";
                        await SaveAsync();
                        RequireReplacementPackagePlan(package);
                        var preflight = await InspectSourcePreflightAsync(package, path, token);
                        if (!preflight.Passed)
                        {
                            rejected.Add(new
                            {
                                Scenario = scenario,
                                Generation = generation,
                                ProjectId = project.Value,
                                RunId = runId,
                                package.Scope.SourceFingerprint,
                                package.ArchiveSha256,
                                package.PackageSha256,
                                ReviewFile = Path.GetFileName(path),
                                ReviewFileSha256 = Hash(path),
                                preflight.Hints,
                            });
                            priorHints = preflight.Hints;
                            await SaveAsync();
                            continue;
                        }

                        var accepted = Path.Combine(workspace, name);
                        File.Copy(path, accepted, overwrite: false);
                        candidates.Add(new ActualCandidateSummary(scenario, project.Value, runId, package.ExpectedOutcome,
                            package.Scope.SourceFingerprint!, package.Scope.LineageSha256!, package.ArchiveSha256,
                            package.Provenance.Count, package.Mapping.ApprovalSha256, name, Hash(accepted), package.PackageSha256));
                        await SaveAsync();
                        break;
                    }

                    facts["stage"] = scenario + ":GenerationBudgetCheck";
                    await SaveAsync();
                    Assert.Single(candidates, candidate => candidate.Scenario == scenario);
                }
            }

            // Reopen the exact retained database. Reconstruct source/lineage and the mapping
            // proposal from durable rows and real pinned metadata, not from exported source.
            facts["stage"] = "RestartReadback";
            await SaveAsync();
            using (var reopened = TestHost.Open(hostDirectory, retainDataDirectory: true, qualificationServices: Register))
            {
                foreach (var candidate in candidates)
                {
                    var path = Path.Combine(workspace, candidate.ReviewFile);
                    PrivateDataDirectory.ValidateFile(path);
                    Assert.Equal(candidate.ReviewFileSha256, Hash(path));
                    var recaptured = await CaptureActualCandidateAsync(reopened.Services, candidate.Scenario,
                        ProjectId.Parse(candidate.ProjectId), candidate.RunId, commit, defaults.Coder, digest!,
                        defaults.Qa, qaDigest!, version!, pins, receipts, token);
                    Assert.Equal(candidate.PackageSha256, recaptured.PackageSha256);
                    Assert.Equal(candidate.MappingApprovalSha256, recaptured.Mapping.ApprovalSha256);
                }

                await using var db = await reopened.Services.GetRequiredService<IDbContextFactory<AppDbContext>>()
                    .CreateDbContextAsync(token);
                Assert.Equal(3, await db.NativePilotAdmissions.CountAsync(token));
                Assert.Equal(2, await db.NativeDispatchObligations.CountAsync(token));
                Assert.Single(await db.NativeCleanupReceipts.ToListAsync(token));
                foreach (var candidate in candidates)
                {
                    var project = ProjectId.Parse(candidate.ProjectId);
                    Assert.False(await db.ActivityEvents.AnyAsync(e => e.ProjectId == project && e.Kind == "BehavioralMappingApproved", token));
                }
            }

            Assert.Equal(2, candidates.Count);
            Assert.NotEqual(candidates[0].ProjectId, candidates[1].ProjectId);
            Assert.NotEqual(candidates[0].RunId, candidates[1].RunId);
            Assert.NotEqual(candidates[0].SourceSha256, candidates[1].SourceSha256);
            Assert.NotEqual(candidates[0].ArchiveSha256, candidates[1].ArchiveSha256);
            Assert.Equal(digest, await catalog.DigestAsync(defaults.Coder, token));
            Assert.Equal(qaDigest, await catalog.DigestAsync(defaults.Qa, token));
            Assert.Equal(version, await catalog.ReadAsync(token));
            await RequireReplacementHistoryAsync(workspace, commit, false, token);
            facts["sourceBuildPreflightPassed"] = true;
            facts["restartReadbackPassed"] = true;
            facts["stage"] = "Complete";
            facts["passed"] = true;
        }
        catch (Exception error)
        {
            facts["failureType"] = error.GetType().FullName;
            facts["failureSourceFrames"] = new StackTrace(error, true).GetFrames()
                .Where(frame => frame.GetFileName() is { } name && Path.GetFileName(name).StartsWith("Actual", StringComparison.Ordinal))
                .Take(8).Select(frame => new { File = Path.GetFileName(frame.GetFileName()), Line = frame.GetFileLineNumber() }).ToArray();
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

    private static (string Specification, string Control, ImplementationOutline Outline) ActualCandidatePlanningInputs(
        string scenario, IReadOnlyList<string>? priorHints, bool bounded, bool contractAware = false)
    {
        if (contractAware && (!bounded || priorHints is { Count: > 0 }))
        {
            throw new InvalidOperationException("D6 requires fresh bounded planning without historical correction hints.");
        }

        var negative = scenario switch
        {
            "positive" => false,
            "negative-history-persistence" => true,
            _ => throw new InvalidOperationException("Unknown qualification scenario."),
        };
        var control = negative
            ? "This is a deliberately nonconforming qualification control: implement arithmetic and in-session history normally, but intentionally keep history in memory only, with no persistence across reload or restart. The unmodified acceptance criteria remain the independent oracle; do not claim that those two criteria pass."
            : "Implement all arithmetic and history requirements including persistence across page reload and a new browser process using browser localStorage.";
        var prefix = bounded ? BoundedSpecificationPrefix : ReplacementSpecificationPrefix;
        if (contractAware)
        {
            prefix = BoundedSourceDiagnostic.PreparationSpecificationPrefix;
        }

        var specification = prefix +
            "Build a small offline calculator in TWO separate complete files: index.html and app.js (optional styles.css). In index.html use a classic external script tag with src=\"app.js\" and defer; no text inside the script tag. No HTML onclick or other on* attributes, style attributes, self-closing tags, unquoted attributes, inline JavaScript, external resources, requests, dependencies, eval, Function, dynamic code execution, service workers or tests embedded in the application. Use linked CSS or a style element without imports, URLs or escapes. Use only allowed simple HTML elements, quoted attributes and balanced explicit tags. " +
            "Use exactly one output element with id display, initially 0. Use native button elements with exact accessible names 2, 3, Add, Equals, Clear, Back recall, History; provide the other digit and arithmetic controls as needed. " +
            "Keyboard handles digits, decimal point, +, -, *, /, Enter and Backspace without requiring focus on a specific input. Round decimal results sensibly, display Cannot divide by zero exactly, and Clear returns to 0 without deleting history. " +
            "History opens one section with aria-label Calculation history; use one li per successful calculation and one native button with exact text such as 8 + 2 = 10. Recalling history displays its saved result without adding a calculation. Back recall after Clear retrieves the last successful calculation. " +
            control + (priorHints is { Count: > 0 }
                ? " Prior independently rejected source-only generation had these build-contract diagnostics: " + string.Join(", ", priorHints) + ". Correct them in this fresh run."
                : "") + "\n\nIndependent acceptance criteria:\n" +
            string.Join("\n", QualifiedCalculatorOutline.Tasks.SelectMany(t => t.AcceptanceCriteria).Select(c => "- " + c));
        // Keep the complete scenario control in the specification. D6 task descriptions
        // repeat only its bounded policy; the historical fixture text stays unchanged.
        var taskControl = contractAware && negative ? ContractAwareNegativeTaskControl : control;
        var outline = QualifiedCalculatorOutline with
        {
            TestStrategy = !bounded ? QualifiedCalculatorOutline.TestStrategy :
                [.. QualifiedCalculatorOutline.TestStrategy, StaticWebTaskAssetContract.PlanMarker, BoundedSourceDiagnostic.Marker],
            Tasks = QualifiedCalculatorOutline.Tasks.Select(t => t with
            {
                Description = t.Description + " " + taskControl + (t.Id == "arithmetic"
                    ? " REQUIRED: return both complete index.html and app.js in the files array. Link app.js in index.html; no inline script, style attribute or inline event handler. Implement arithmetic without eval or Function. Mouse Equals and keyboard Enter must invoke the same calculation logic. Use output id display."
                    : " Extend the existing linked app.js and index.html only as needed. Preserve all arithmetic and keyboard behavior. Keep the separate classic JavaScript asset linked. Implement the history container and recall buttons, including clear/back recall and the specified persistence policy. Do not collapse files into a single HTML file or use eval or inline handlers."),
            }).ToArray(),
        };
        if (contractAware)
        {
            outline = ContractAwareOutline(outline);
        }

        return (specification, control, contractAware ? ImplementationOutline.Validate(outline) : outline);
    }

    private static async Task<(ProjectId Project, ImplementationPlan Plan)> CreateActualCandidatePlanAsync(
        IServiceProvider services, string scenario, string model, CancellationToken cancellation, IReadOnlyList<string>? priorHints = null,
        string? boundedRequestId = null, bool contractAware = false)
    {
        var (specification, control, outline) = ActualCandidatePlanningInputs(scenario, priorHints,
            boundedRequestId is not null, contractAware);
        var project = await services.GetRequiredService<ProjectService>().CreateAsync(new CreateProjectRequest(
            boundedRequestId ?? HexId.New(), "V8 qualification — " + scenario, "Produce source only for independent Calculation Journal qualification. " + control), cancellation);
        var (interview, planning, plan) = BuildCandidatePlanning(project.Id, model, specification, outline, DateTimeOffset.UtcNow);
        await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellation);
        db.AddRange(interview.Added);
        db.AddRange(planning.Added);
        await db.SaveChangesAsync(cancellation);
        return (project.Id, plan);
    }

    private static (Interview Interview, PlanningState Planning, ImplementationPlan Plan) BuildCandidatePlanning(
        ProjectId project, string model, string specification, ImplementationOutline outline, DateTimeOffset now)
    {
        var interview = new Interview(project, null, [], []);
        interview.CommitTurn(0, null, model, new InterviewReply("What is the intended scope of this qualification project?", false), now);
        interview.CommitTurn(1, "An offline Calculation Journal static-web source-only qualification fixture.", model,
            new InterviewReply("The independently authored specification will define the exact requirements.", false), now);
        var spec = interview.CommitDraft(3, model, specification, now);
        interview.Approve(spec.Version, spec.Sha256, now);
        var planning = new PlanningState(project, interview.ApprovedSpecification, [], []);
        PlanningScenario.Approved(planning, now);
        var plan = planning.ProposePlan(0, spec.Version, spec.Sha256, planning.Architecture.Sha256, model, outline, now);
        planning.ApprovePlan(plan.Revision, plan.PlanSha256, "APPROVE " + plan.PlanSha256, now);
        return (interview, planning, plan);
    }

    private static async Task<ActualCandidateReviewPackage> CaptureActualCandidateAsync(IServiceProvider services,
        string scenario, ProjectId project, string runId, string commit, string model, string digest, string qaModel,
        string qaDigest, string version, NativeEvaluationBinderPins pins, string[] receipts, CancellationToken cancellation,
        bool allowScopeRejection = false,
        Func<VerificationSource, StaticWebVerificationScopePreview, CancellationToken, Task>? sourceDiagnosticGate = null)
    {
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        VerificationSource source;
        StaticWebVerificationScopePreview scope;
        StaticWebSourceArchive archive;
        var provenance = new List<ActualCandidateSourceReceipt>();
        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellation))
        {
            source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, cancellation);
            scope = StaticWebVerificationScope.Preview(source);
            Assert.False(scope.ExecutionEnabled);
            var bounded = source.State.Planning.Specification!.Content.StartsWith(BoundedSpecificationPrefix, StringComparison.Ordinal);
            Assert.Equal(bounded, sourceDiagnosticGate is not null);
            if (!allowScopeRejection || !IsSourceOnlyScopeRejection(scope.Status, scope.Blockers))
            {
                Assert.True(scope.Status == "SCOPE_CANDIDATE", "Scope blockers: " + string.Join(", ", scope.Blockers));
                Assert.Empty(scope.Blockers);
            }

            Assert.True(Sha256Hex.IsValid(source.LineageSha256));
            Assert.Equal(model, source.State.Run.Model);
            Assert.Equal(EngineeringRunStatus.Generated, source.State.Run.Status);
            Assert.Equal(2, source.State.Tasks.Count);
            Assert.False(await db.EngineeringSourceInheritance.AnyAsync(i => i.RunId == runId, cancellation));
            if (allowScopeRejection)
            {
                Assert.StartsWith(bounded ? BoundedSpecificationPrefix : ReplacementSpecificationPrefix,
                    source.State.Planning.Specification!.Content, StringComparison.Ordinal);
                var outline = source.State.Planning.LatestPlan!.Outline;
                Assert.Equal(QualifiedCalculatorOutline.Tasks.Select(t => t.Id), outline.Tasks.Select(t => t.Id));
                Assert.Equal(QualifiedCalculatorOutline.Tasks.SelectMany(t => t.AcceptanceCriteria), outline.Tasks.SelectMany(t => t.AcceptanceCriteria));
                var jobId = source.State.Run.JobId ?? throw new InvalidOperationException("Missing retained job.");
                var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == jobId, cancellation);
                Assert.Equal<ProjectId?>(project, job.ProjectId);
                Assert.Equal(JobState.Succeeded, job.State);
                Assert.False(await db.ActivityEvents.AnyAsync(e => e.ProjectId == project && e.Kind == "BehavioralMappingApproved", cancellation));
            }

            var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(w => w.RunId == runId)
                .OrderBy(w => w.Sequence).ToListAsync(cancellation);
            Assert.Equal(source.State.Tasks.Count, writes.Count);
            foreach (var write in writes)
            {
                Assert.True(HexId.IsValid(write.LeaseId));
                var proof = await db.EngineeringSourceProvenance.AsNoTracking().SingleAsync(p =>
                    p.RunId == runId && p.LeaseId == write.LeaseId, cancellation);
                var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(l =>
                    l.ProjectId == project && l.Id == write.LeaseId, cancellation);
                Assert.Equal(AgentRole.SoftwareEngineer, lease.Role);
                Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
                Assert.Equal(model, lease.Model);
                Assert.Equal(digest, lease.ModelDigest);
                Assert.True(Sha256Hex.IsValid(lease.ResponseSha256));
                Assert.Equal(source.State.Run.PlanSha256, proof.PlanSha256);
                Assert.Equal(EngineeringRunState.ReferenceFor(runId, proof.WorkItemId), lease.ReferenceId);
                Assert.Equal(write.BeforeSourceSha256, lease.SourceSha256);
                Assert.Equal(write.BeforeSourceSha256, proof.BeforeSourceSha256);
                Assert.Equal(write.AfterSourceSha256, proof.AfterSourceSha256);
                Assert.True(Sha256Hex.IsValid(proof.ChangesSha256));
                provenance.Add(new ActualCandidateSourceReceipt(write.Sequence, proof.WorkItemId, lease.Id, lease.Model,
                    lease.ModelDigest!, lease.ResponseSha256!, write.BeforeSourceSha256, write.AfterSourceSha256, proof.ChangesSha256));
            }

            Assert.Equal(writes.Count, provenance.Select(p => p.LeaseId).Distinct().Count());
            Assert.Equal(SourceFingerprints.OfAny([]), provenance[0].BeforeSourceSha256);
            var sourceFingerprint = SourceFingerprints.Of(source.State.Sources);
            Assert.Equal(sourceFingerprint, provenance[^1].AfterSourceSha256);
            if (scope.Status != "SCOPE_CANDIDATE")
            {
                Assert.True(allowScopeRejection && IsSourceOnlyScopeRejection(scope.Status, scope.Blockers));
                var findings = StaticWebSourcePreflight.Inspect(new SourceSnapshot(
                    new SourceSnapshotRun(runId, source.State.Run.Status.ToString()), source.State.Sources));
                var codes = findings.Findings.Select(finding => finding.Code).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                var hints = scope.Blockers.Concat(codes).Distinct(StringComparer.Ordinal).ToArray();
                await transaction.CommitAsync(cancellation);
                throw new CandidateScopeRejectedException(new CandidateScopeRejection(project.Value, runId, sourceFingerprint,
                    scope, codes, hints, provenance, source.State.Sources));
            }

            Assert.Equal(scope.SourceFingerprint, sourceFingerprint);
            archive = StaticWebSourceArchive.Build(source, scope.ReviewBindingSha256!);
            await transaction.CommitAsync(cancellation);
        }

        if (sourceDiagnosticGate is not null)
        {
            await sourceDiagnosticGate(source, scope, cancellation);
        }

        var mappings = EvaluationCases.Select((name, index) =>
            new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
        var review = new BehavioralReviewRequest(runId, scope.SourceFingerprint!, scope.LineageSha256, mappings);
        var obligations = mappings.Select((m, i) =>
            new BehavioralCriterionObligations(m.CriterionId, [new(m.Cases[0], ExpectedAssertionOperations[i])])).ToArray();
        var request = new BehavioralCoveragePreviewRequest(review, obligations);
        var mapping = await services.GetRequiredService<IBehavioralMappingStore>().PrepareAsync(project, request, cancellation);
        Assert.True(mapping.Preview.StaticSequencesMatch);
        Assert.Equal(7, mapping.Criteria.Count);
        Assert.False(mapping.CoverageAuthorized);
        Assert.Equal(scope.SourceFingerprint, mapping.Binding.SourceSha256);
        Assert.Equal(scope.LineageSha256, mapping.Binding.LineageSha256);
        var cleanupPins = NativeCleanupObservationPins.RequiredFiles.Except(EvaluationBinderPins.PilotFiles, StringComparer.Ordinal)
            .Append(NativeActiveCleanupRequest.ScriptPath).ToDictionary(name => name,
                name => Sha256Hex.Of(File.ReadAllBytes(Path.Combine(pins.RepositoryRoot, name))).Value, StringComparer.Ordinal);
        var additionalPins = new
        {
            Inspector = Sha256Hex.Of(File.ReadAllBytes(Path.Combine(pins.RepositoryRoot, PilotInspectorBinding.InspectorPath))).Value,
            TransportBridge = Sha256Hex.Of(File.ReadAllBytes(Path.Combine(pins.RepositoryRoot, PilotInspectorBinding.BridgePath))).Value,
            LaunchBridge = Sha256Hex.Of(File.ReadAllBytes(Path.Combine(pins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath))).Value,
            Cleanup = cleanupPins,
        };
        return new ActualCandidateReviewPackage(CandidatePreparationVersion, commit, scenario,
            scenario == "positive" ? "ChecksPassedNotVerified" : "TestsFailed", project.Value, runId, model, digest, qaModel, qaDigest,
            version, source.State.Planning.Specification!.Content, source.State.Planning.LatestPlan!.Outline, scope,
            archive.ArchiveSha256, archive.BindingSha256, provenance,
            source.State.Sources.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray(), request, mapping, pins,
            receipts, JsonSerializer.SerializeToElement(additionalPins, CandidatePreparationJson));
    }

    private sealed record ActualCandidateSourceReceipt(long Sequence, string WorkItemId, string LeaseId, string Model,
        string ModelDigest, string ResponseSha256, string BeforeSourceSha256, string AfterSourceSha256, string ChangesSha256);

    private sealed record ActualCandidateReviewPackage(string Version, string Commit, string Scenario, string ExpectedOutcome,
        string ProjectId, string RunId, string Model, string ModelDigest, string QaModel, string QaModelDigest,
        string ServerVersion, string Specification, ImplementationOutline Outline, StaticWebVerificationScopePreview Scope,
        string ArchiveSha256, string ArchiveBindingSha256, IReadOnlyList<ActualCandidateSourceReceipt> Provenance,
        IReadOnlyList<EngineeringSourceFile> SourceFiles, BehavioralCoveragePreviewRequest MappingRequest,
        BehavioralMappingProposal Mapping, NativeEvaluationBinderPins BinderPins, IReadOnlyList<string> HistoricalReceiptNames,
        JsonElement AdditionalPins)
    {
        // Hash explicit properties rather than recursively serializing this computed property.
        public string PackageSha256 => CanonicalJson.Hash(new
        {
            Version,
            Commit,
            Scenario,
            ExpectedOutcome,
            ProjectId,
            RunId,
            Model,
            ModelDigest,
            QaModel,
            QaModelDigest,
            ServerVersion,
            Specification,
            Outline,
            Scope,
            ArchiveSha256,
            ArchiveBindingSha256,
            Provenance,
            SourceFiles,
            MappingRequest,
            Mapping,
            BinderPins,
            HistoricalReceiptNames,
            AdditionalPins,
        }).Value;
        public bool ExecutionEnabled => false;
        public bool MappingApproved => false;
    }

    private sealed record ActualCandidateSummary(string Scenario, string ProjectId, string RunId, string ExpectedOutcome,
        string SourceSha256, string LineageSha256, string ArchiveSha256, int SourceReceiptCount,
        string MappingApprovalSha256, string ReviewFile, string ReviewFileSha256, string PackageSha256);

    private sealed class ActualCandidateEngineerFactory(ILoggerFactory logs, string model) : IChatClientFactory
    {
        public IChatClient Create(string requested, AgentPurpose purpose)
        {
            if (requested != model || purpose != AgentPurpose.SoftwareEngineer)
            {
                throw new InvalidOperationException("Only the fixed actual local Software Engineer is admitted.");
            }

            return new OllamaChatClient(model, purpose, logs.CreateLogger<OllamaChatClient>());
        }
    }
}
