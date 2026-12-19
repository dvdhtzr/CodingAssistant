using System.Diagnostics;
using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public async Task Actual_QA_and_pinned_binder_qualify_versioned_coverage_without_execution()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_ACTUAL_COVERAGE") != "1")
        {
            Assert.Skip("Explicit owner-local revised coverage and metadata binder qualification only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing qualification input: " + key);
        var defaults = new ModelDefaults();
        var catalog = new OllamaModelCatalog();
        var root = Required("CA_V8_REPO");
        var report = Required("CA_V8_REPORT");
        var previous = Environment.GetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable);
        var timer = Stopwatch.StartNew();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromMinutes(90));
        var token = deadline.Token;
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
        var observations = new List<object>();
        var facts = new Dictionary<string, object?>
        {
            ["passed"] = false,
            ["classification"] = "OWNER_LOCAL_VERSIONED_COVERAGE_AND_READ_ONLY_BINDER",
            ["commit"] = Required("CA_V8_COMMIT"),
            ["model"] = defaults.Qa,
            ["stage"] = "Inventory",
            ["observations"] = observations,
            ["executionEnabled"] = false,
            ["runtimeQualified"] = false,
            ["productAccepted"] = false,
        };
        async Task SaveAsync()
        {
            facts["elapsedMs"] = timer.ElapsedMilliseconds;
            await File.WriteAllTextAsync(report + ".tmp", JsonSerializer.Serialize(facts, wire), CancellationToken.None);
            File.Move(report + ".tmp", report, overwrite: true);
        }

        var failed = false;
        try
        {
            await SaveAsync();
            Assert.Contains(defaults.Qa, await catalog.ListAsync(token));
            var digest = await catalog.DigestAsync(defaults.Qa, token);
            Assert.True(Sha256Hex.IsValid(digest));
            facts["modelDigest"] = digest;
            facts["serverVersion"] = await catalog.ReadAsync(token);
            string Hash(string file) => Sha256Hex.Of(File.ReadAllBytes(file)).Value;
            var pins = new NativeEvaluationBinderPins(root, Required("CA_V8_NODE"), Required("CA_V8_NODE_SHA256"),
                Required("CA_V8_DOCKER"), Required("CA_V8_DOCKER_SHA256"),
                EvaluationBinderPins.PilotFiles.ToDictionary(name => name, name => Hash(Path.Combine(root, name)), StringComparer.Ordinal),
                Required("CA_V8_RECEIPT_NAME"), Required("CA_V8_RECEIPT_SHA256"));
            Environment.SetEnvironmentVariable(BehavioralDriverEvidenceSource.PinsVariable,
                JsonSerializer.Serialize(pins, wire));
            using var actual = new TestHost
            {
                QualificationNormalLogging = true,
                QualificationChatFactory = (_, loggers) => new ActualQaFactory(loggers, defaults.Qa),
                QualificationServices = services =>
                {
                    services.AddSingleton(defaults);
                    services.AddSingleton<IModelCatalog>(catalog);
                },
            };
            var fixture = new VerificationScopeTests(actual);
            var services = actual.Services;
            var mappings = services.GetRequiredService<IBehavioralMappingStore>();
            var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
            var jobs = services.GetRequiredService<JobRunner>();
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var inspector = services.GetRequiredService<IBehavioralContractInspector>();
            var projector = services.GetRequiredService<IBehavioralAssertionProjector>();

            facts["stage"] = "PositiveApprovedMapping";
            await SaveAsync();
            var (project, run, input, request) = await fixture.CoverageFixtureAsync();
            var proposal = await mappings.PrepareAsync(project, request, token);
            Assert.True(proposal.Preview.StaticSequencesMatch);
            Assert.Equal(7, proposal.Criteria.Count);
            // The test owner explicitly confirms this independently authored fixture mapping, not model-generated obligations.
            var approved = await mappings.ApproveAsync(project, new(request, proposal.Confirmation), token);
            var start = await advisory.StartAsync(project, approved.Id, token);
            facts["advisoryId"] = start.Id;
            facts["mappingId"] = approved.Id;
            facts["stage"] = "ActualAdvisory";
            await SaveAsync();
            var completed = await jobs.WaitAsync(JobId.Parse(start.Id), token);
            facts["advisoryJobState"] = completed.State.ToString();
            facts["advisoryErrorCode"] = completed.ErrorCode;
            var positive = await advisory.GetAsync(project, start.Id, token);
            facts["positiveOriginal"] = positive;
            await SaveAsync();
            Assert.Equal(JobState.Succeeded, completed.State);
            Assert.True(positive.Current);
            Assert.Equal(digest, positive.ModelDigest);
            Assert.Equal(7, positive.Criteria.Count);
            foreach (var criterion in positive.Criteria)
            {
                var original = criterion.OriginalReceipt;
                var expected = approved.Criteria.Single(c => c.CriterionId == original.CriterionId);
                Assert.Equal(expected.MatchSha256, criterion.MatchSha256);
                observations.Add(new
                {
                    criterionId = original.CriterionId,
                    criterionText = proposal.Preview.Criteria.Single(c => c.CriterionId == original.CriterionId).CriterionText,
                    staticStatus = "ExactSequenceMatch",
                    original.Verdict,
                    original.LeaseId,
                    original.ResponseSha256,
                    modelDigest = digest,
                });
            }

            facts["stage"] = "OwnerFixtureDiscrepancyDecisions";
            await SaveAsync();
            var resolved = positive;
            foreach (var criterion in positive.Criteria.Where(c => c.Discrepancy is not null))
            {
                var discrepancy = criterion.Discrepancy!;
                var exact = proposal.Preview.Criteria.Single(c => c.CriterionId == discrepancy.CriterionId);
                Assert.All(exact.Cases, c => Assert.Equal("ExactSequenceMatch", c.Status));
                // Explicit test-owner adjudication on these reviewed synthetic requirements only.
                // The original actual QA verdict/lease is immutable and still visible.
                resolved = await advisory.ResolveAsync(project, start.Id, discrepancy.DiscrepancySha256,
                    discrepancy.Confirmation, token);
                facts["positiveResolved"] = resolved;
                await SaveAsync();
            }

            Assert.True(resolved.ReadyForCoverageIntegration);
            Assert.Equal(positive.Criteria.Select(c => c.OriginalReceipt), resolved.Criteria.Select(c => c.OriginalReceipt));
            var authority = await advisory.SealAsync(project, start.Id, token);
            facts["authority"] = authority;
            facts["positiveResolved"] = resolved;
            Assert.True(Sha256Hex.IsValid(authority.AuthoritySha256));

            facts["stage"] = "UnsupportedCsvControl";
            await SaveAsync();
            var (negativeProject, negativeRun, _) = await fixture.SeedAsync(outline: UncoveredCalculatorOutline);
            var negativeSource = await fixture.ReadSourceAsync(negativeProject, negativeRun);
            var negativeRequest = new BehavioralReviewRequest(negativeRun, negativeSource.State.SourceFingerprint(),
                negativeSource.LineageSha256, [new("export:1", EvaluationCases)]);
            var unsupported = new BehavioralCoveragePreviewRequest(negativeRequest,
                [new("export:1", EvaluationCases.Select(name => new BehavioralCaseObligations(name, null)).ToArray())]);
            await Assert.ThrowsAsync<DomainException>(() => mappings.PrepareAsync(negativeProject, unsupported, token));
            var legacy = services.GetRequiredService<BehavioralReviewService>();
            var negativeStarted = await legacy.StartAsync(negativeProject, negativeRequest, token);
            Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(negativeStarted.Id), token)).State);
            var negative = await legacy.GetAsync(negativeProject, negativeStarted.Id, token);
            Assert.True(negative.Current);
            var csvReceipt = Assert.Single(negative.Receipts);
            Assert.Equal(digest, negative.Binding.ModelDigest);
            await Assert.ThrowsAsync<DomainException>(() => advisory.SealAsync(negativeProject, negative.Id, token));
            observations.Add(new
            {
                criterionId = "diagnostic:csv",
                criterionText = UncoveredCalculatorOutline.Tasks[0].AcceptanceCriteria[0],
                staticStatus = "UnsupportedOrMissing",
                csvReceipt.Verdict,
                csvReceipt.LeaseId,
                csvReceipt.ResponseSha256,
                modelDigest = digest,
            });
            facts["negative"] = new
            {
                original = negative,
                staticRejected = true,
                authorityRejected = true,
            };
            await SaveAsync();

            facts["stage"] = "SupplementalDiagnosticControls";
            await SaveAsync();
            await QualifySupplementalControlsAsync(fixture, services, defaults.Qa, digest!, observations, SaveAsync, token);
            Assert.Equal(14, observations.Count);
            Assert.Equal(digest, await catalog.DigestAsync(defaults.Qa, token));
            facts["diagnosticCount"] = observations.Count;

            facts["stage"] = "PinnedBinder";
            await SaveAsync();
            var native = services.GetRequiredService<INativeEvaluationInspector>();
            var planning = services.GetRequiredService<INativeEvaluationPlanning>();
            // The historical legacy QA-only ID must be rejected before a binder can be opened.
            await Assert.ThrowsAsync<DomainException>(() => NativeEvaluationPlanningSession.OpenAsync(contexts, inspector, defaults,
                planning, native, TimeProvider.System, negativeProject, negativeRun, negative.Id, pins, projector, token));
            using var session = await NativeEvaluationPlanningSession.OpenAsync(contexts, inspector, defaults, planning, native,
                TimeProvider.System, project, run, start.Id, pins, projector, token);
            Assert.Equal(authority.AuthoritySha256, session.Identity.CoverageAuthoritySha256);
            Assert.Equal(input.EvaluatorSha256, session.Identity.EvaluatorSha256);
            var requestId = HexId.New();
            var staged = await session.StageAsync(session.Identity.ReviewSha256, requestId, token);
            Assert.Equal(staged.Id, (await session.StageAsync(session.Identity.ReviewSha256, requestId, token)).Id);
            await Assert.ThrowsAsync<DomainException>(() => session.AcknowledgeAsync(staged.Id, "REVIEW EVALUATION wrong", token));
            var acknowledged = await session.AcknowledgeAsync(staged.Id, "REVIEW EVALUATION " + session.Identity.ReviewSha256, token);
            Assert.Equal("Reviewed", acknowledged.State.ToString());
            var nativeProposal = await session.ProposeAsync(staged.Id, HexId.New(), token);
            Assert.Equal(session.Identity, (await session.CaptureTransportAsync(nativeProposal.Id, token)).Identity);
            var closed = await Assert.ThrowsAsync<DomainException>(() =>
                session.AuthorizeClosedAsync(nativeProposal.Id, "AUTHORIZE EVALUATION " + nativeProposal.AuthorizationSha256, token));
            Assert.Equal(ErrorCode.EvaluationRuntimeUnqualified, closed.Error);
            var delivery = services.GetRequiredService<IDeliveryEvidenceReader>();
            var before = await delivery.ReadAsync(project, token);
            Assert.True(before.BehavioralCoverage!.MatchesCurrentSavedEvidence);
            Assert.False(before.BehavioralCoverage!.DriverRevalidated);
            Assert.True(before.AcceptancePreparation!.NativePlan!.MatchesCurrentSavedSource);
            Assert.False(before.AcceptancePreparation!.NativePlanRevalidated);
            Assert.False(before.DeliveryAllowed);
            await mappings.RevokeAsync(project, approved.Id, "REVOKE COVERAGE MAPPING " + approved.Id, token);
            await Assert.ThrowsAsync<DomainException>(() => session.CaptureTransportAsync(nativeProposal.Id, token));
            await Assert.ThrowsAsync<DomainException>(() => session.AuthorizeClosedAsync(nativeProposal.Id,
                "AUTHORIZE EVALUATION " + nativeProposal.AuthorizationSha256, token));
            var after = await delivery.ReadAsync(project, token);
            Assert.False(after.BehavioralCoverage!.MatchesCurrentSavedEvidence);
            Assert.False(after.AcceptancePreparation!.NativePlan!.MatchesCurrentSavedSource);
            Assert.False(after.Verified);
            Assert.False(after.DeliveryAllowed);
            Assert.False(after.ProductAccepted);
            await using var db = await contexts.CreateDbContextAsync(token);
            Assert.Empty(await db.NativePilotAdmissions.ToListAsync(token));
            Assert.Empty(await db.NativeDispatchObligations.ToListAsync(token));
            facts["native"] = new
            {
                session.Identity.ReviewSha256,
                session.Identity.AdmissionSha256,
                session.Identity.CoverageAuthoritySha256,
                reviewState = acknowledged.State.ToString(),
                proposalState = nativeProposal.State.ToString(),
                revokedMappingBlocked = true,
                generatedSourceExecuted = false,
                executionEnabled = false,
            };
            facts["stage"] = "Complete";
            facts["passed"] = true;
        }
        catch (Exception error)
        {
            failed = true;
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
            try
            {
                await SaveAsync();
            }
            catch (Exception error) when (failed)
            {
                Console.Error.WriteLine("Qualification report write failed: " + error.GetType().Name);
            }
        }
    }

    // The remaining six diagnostic criteria retain their exact prior wording. The first three
    // are subsets of the independently authored complete history case. The latter three
    // demand an explicitly wrong value or target and must fail the production static comparator.
    private static async Task QualifySupplementalControlsAsync(VerificationScopeTests fixture, IServiceProvider services,
        string model, string digest, List<object> observations, Func<Task> save, CancellationToken cancellation)
    {
        string[] texts =
        [
            "After 8+2, Clear and Back recall display 10.",
            "After 8+2, Clear, Back recall, Clear and 7*3, History contains two entries.",
            "After 8+2, Clear, Back recall, Clear, 7*3 and opening History, recalling the entry 8 + 2 = 10 displays 10.",
            "After 8+2, Clear, Back recall, Clear and 7*3, History contains three entries.",
            "After 8+2 and Clear, the Back recall button has accessible name 10.",
            "After 8+2, Clear and Back recall, the calculator output display is 11.",
        ];
        string[] ids = ["back", "count", "entry", "wrong-count", "wrong-button-label", "wrong-result"];
        var outline = new ImplementationOutline("Supplemental exact typed diagnostic controls.",
            [.. QualifiedCalculatorOutline.Tasks, new ImplementationWorkItem("diagnostic", "Diagnostic controls", "Review only.", [], texts)],
            ["Use the independent fixed Calculation Journal evaluator."], []);
        var (project, run, _) = await fixture.SeedAsync(outline: outline);
        var source = await fixture.ReadSourceAsync(project, run);
        var baseMappings = EvaluationCases.Select((name, index) =>
            new BehavioralMapping(index < 4 ? $"arithmetic:{index + 1}" : $"history:{index - 3}", [name])).ToArray();
        var extraMappings = ids.Select((_, index) => new BehavioralMapping($"diagnostic:{index + 1}", [EvaluationCases[4]])).ToArray();
        var review = new BehavioralReviewRequest(run, source.State.SourceFingerprint(), source.LineageSha256,
            [.. baseMappings, .. extraMappings]);
        var obligations = baseMappings.Select((m, i) => new BehavioralCriterionObligations(m.CriterionId,
            [new(m.Cases[0], ExpectedAssertionOperations[i])])).ToList();
        for (var i = 0; i < extraMappings.Length; i++)
        {
            var ops = ExpectedAssertionOperations[4].ToArray();
            if (i == 3)
            {
                ops[11] = Op("RequireHistoryItemCountEquals", "3");
            }
            else if (i == 4)
            {
                ops[4] = Op("ClickExactButton", "10");
            }
            else if (i == 5)
            {
                ops[5] = Op("RequireDisplayEquals", "11");
            }

            obligations.Add(new(extraMappings[i].CriterionId, [new(EvaluationCases[4], ops)]));
        }

        var request = new BehavioralCoveragePreviewRequest(review, obligations);
        var preview = await services.GetRequiredService<BehavioralCoveragePreviewService>().PreviewAsync(project, request, cancellation);
        Assert.False(preview.StaticSequencesMatch);
        Assert.False(preview.CoverageAuthorized);
        await Assert.ThrowsAsync<DomainException>(() => services.GetRequiredService<IBehavioralMappingStore>()
            .PrepareAsync(project, request, cancellation));
        var input = services.GetRequiredService<IBehavioralContractInspector>().Capture(source, review);
        var invoker = services.GetRequiredService<IReceiptBoundAgentInvoker>();
        for (var i = 0; i < ids.Length; i++)
        {
            var criterion = input.Criteria.Single(c => c.Id == extraMappings[i].CriterionId);
            var match = preview.Criteria.Single(c => c.CriterionId == criterion.Id);
            var status = Assert.Single(match.Cases).Status;
            Assert.Equal(i < 3 ? "ExactSequenceMatch" : "SequenceMismatch", status);
            var evidence = BehavioralReviewHandler.CreateEvidence(criterion, input.EvaluatorSource);
            var reference = "coverage-diagnostic:" + CanonicalJson.Hash(new { run, criterion.Id }).Value;
            var call = new AgentCall(project, AgentRole.QaEngineer, AgentPurpose.BehavioralContractReview, model,
                reference, source.State.SourceFingerprint(), BehavioralReviewHandler.Policy, [new AgentMessage(AgentSpeaker.User, evidence)]);
            var reply = await invoker.InvokeBoundAsync(call, digest, cancellation);
            var verdict = LineageRecheckProtocol.Parse(reply.Text);
            Assert.Equal(digest, reply.ModelDigest);
            observations.Add(new
            {
                criterionId = "diagnostic:" + ids[i],
                criterionText = criterion.Text,
                staticStatus = status,
                verdict.Verdict,
                reply.LeaseId,
                reply.ResponseSha256,
                reply.ModelDigest,
                matchSha256 = CanonicalJson.Hash(match).Value,
                authorityIssued = false,
            });
            await save();
        }
    }
}
