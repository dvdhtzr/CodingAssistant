using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Agents;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D11ScopedAcceptedCommit = "c3209f242ec4f1eb654ec31ada8cda30b6ae9350";

    private static string D11DiagnosticFixtureReply(bool history, bool badDisplay)
    {
        // Scripted inert source only. These snippets are never launched and are not a
        // working calculator or evidence of the positive/negative behavioral outcomes.
        var reply = JsonNode.Parse(D7FixtureReply(history))!.AsObject();
        var html = reply["files"]!.AsArray()[0]!.AsObject();
        if (badDisplay)
        {
            var text = html["content"]!.GetValue<string>();
            Assert.Contains(">0</output>", text);
            html["content"] = text.Replace(">0</output>", ">1</output>", StringComparison.Ordinal);
        }

        return reply.ToJsonString();
    }

    [Theory]
    [InlineData("clean")]
    [InlineData("corrected")]
    [InlineData("tampered-files")]
    [InlineData("tampered-database")]
    public async Task D11_frozen_diagnostic_to_negative_model_free(string control)
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D11_FROZEN_CONTROL") != "1")
        {
            Assert.Skip("Requires the owner's independently pinned frozen diagnostic; scripted replies only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing D11 control input: " + key);
        var validationPath = Path.GetFullPath(Required("CA_V8_D11_SCOPED_EVIDENCE"));
        var validationHash = BoundedHash(validationPath);
        var validation = await ReadValidationAsync(validationPath, Token);
        RequireModelFreeValidation(validation, D11ScopedAcceptedCommit, "V8_D11_SCOPED_ADAPTER_PASS",
            ["format", "build", "scoped-adapter", "backend", "ef", "owner-read-only-scoped-preparation"]);
        var previewPath = Path.GetFullPath(Field(validation, "privateReview"));
        var previewHash = BoundedHash(previewPath);
        var preview = await ReadBoundedJsonAsync(previewPath, Token);
        var accepted = preview.GetProperty("binding").Deserialize<D11ScopedBinding>(CandidatePreparationJson)!;
        Assert.Equal(D11ScopedAcceptedCommit, accepted.Commit);
        Assert.Equal(accepted.Digest(), Field(validation, "bindingSha256"));
        Assert.Equal(accepted.Digest(), Field(preview, "bindingSha256"));
        Assert.Equal(accepted.Digest(), CanonicalJson.Hash(preview.GetProperty("binding")).Value);
        Assert.True(preview.GetProperty("historicalEvidenceReadbackPassed").GetBoolean());
        Assert.True(preview.GetProperty("environmentalPreflightPassed").GetBoolean());
        foreach (var flag in new[] { "cohortCommissioned", "actualInferenceRequested", "generatedSourceExecuted",
            "executionEnabled", "coverageApproved", "runtimeQualified", "productAccepted", "generationAdmissionEnabled",
            "correctiveAdmissionEnabled" })
        {
            Assert.False(preview.GetProperty(flag).GetBoolean());
        }

        // Fresh disposable fixture authority uses scripted catalog identities, but the
        // original owner-reviewed diagnostic, preflight, Node and module pins are real.
        // Do not use the real cohort directory or substitute fixture evidence into it.
        var fixture = D11FixtureBinding();
        var binding = fixture with
        {
            Preparation = fixture.Preparation with
            {
                DiagnosticSha256 = accepted.Preparation.DiagnosticSha256,
                PreflightSha256 = accepted.Preparation.PreflightSha256,
                BinderPinsSha256 = accepted.Preparation.BinderPinsSha256,
            },
        };
        var original = (await ReadBoundedJsonAsync(Path.Combine(OriginalWorkspace, "positive.review.json"), Token))
            .Deserialize<ActualCandidateReviewPackage>(CandidatePreparationJson)!;
        Assert.Equal(Path.GetFullPath(Required("CA_V8_REPO")), original.BinderPins.RepositoryRoot);
        var directory = Path.Combine(Path.GetFullPath(Required("CA_V8_D11_CONTROL_DIRECTORY")), control);
        Assert.False(Directory.Exists(directory));
        PrivateDataDirectory.Ensure(directory);
        var mappingControl = Environment.GetEnvironmentVariable("CA_V8_D11_MAPPING_CONTROL") == "1";
        var ledger = new D11ScopedLedger(directory, binding, requireReviewPackage: mappingControl);
        using var local = TestHost.Open(qualificationServices: services =>
        {
            services.AddSingleton<IContractAwareAdmissionGate>(ledger);
            services.AddSingleton<ICorrectiveQualificationAdmissionGate>(ledger);
            if (mappingControl)
            {
                var pins = D11RolePins(binding.Preparation.ModelPins, D7FixtureModel, Field(binding.Preparation.ModelPins, "coderDigest"));
                services.AddSingleton(provider => new D11PinnedInvoker(provider.GetRequiredService<AgentInvoker>(), pins, ledger.RequireActiveCallAsync));
                services.AddSingleton<IAgentInvoker>(provider => provider.GetRequiredService<D11PinnedInvoker>());
                services.AddSingleton<IReceiptBoundAgentInvoker>(provider => provider.GetRequiredService<D11PinnedInvoker>());
                services.AddSingleton<IBehavioralDriverEvidenceSource>(new MappingDriverFixture());
            }
        });
        var workflow = new VerificationScopeTests(local);
        var positive = binding.Preparation.Scenarios[0];
        var negative = binding.Preparation.Scenarios[1];
        var first = await CreateD11PlanAsync(local.Services, positive, Token);
        var second = await CreateD11PlanAsync(local.Services, negative, Token);
        var jobs = local.Services.GetRequiredService<JobRunner>();
        var engineering = local.Services.GetRequiredService<EngineeringService>();
        var contexts = local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        ledger.Claim(JsonSerializer.SerializeToElement(binding, CandidatePreparationJson), binding.Digest(), binding.Confirmation());

        async Task<string> GenerateAsync(ProjectId project, CodingAssistant.Domain.Planning.ImplementationPlan plan,
            BoundedGenerationAdmission grant, bool badDisplay)
        {
            local.Chat.EngineerScript.Enqueue((D11DiagnosticFixtureReply(false, badDisplay), null));
            local.Chat.EngineerScript.Enqueue((D11DiagnosticFixtureReply(true, badDisplay), null));
            var started = await engineering.StartAsync(project, new StartEngineeringRunRequest(plan.Revision, plan.PlanSha256), Token, grant);
            var result = await jobs.WaitAsync(started.Run.JobId!.Value, Token);
            Assert.Equal(JobState.Succeeded, result.State);
            return started.Run.Id;
        }

        var root = await GenerateAsync(first.Project, first.Plan, ledger.Reserve(positive.Scenario, positive.RequestId, first.Plan),
            control == "corrected");
        var finalRun = root;
        if (mappingControl)
        {
            Assert.NotNull(await Record.ExceptionAsync(() => CaptureD11CandidateAsync(local.Services, binding, positive, first.Project, root, Token)));
        }

        Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
        if (control == "corrected")
        {
            await using (var db = await contexts.CreateDbContextAsync(Token))
            {
                Assert.NotNull(await Record.ExceptionAsync(() => ledger.CompletePositiveAsync(db, first.Project, root, original, Token)));
                Assert.False((await EfEngineeringVerificationReader.ReadAsync(db, first.Project, root, Token)).SourceDiagnosticCurrent);
            }

            var rejectedPath = Path.Combine(directory, "positive." + root + ".diagnostic.json");
            var rejectedHash = BoundedHash(rejectedPath);
            var rejection = await ReadBoundedJsonAsync(rejectedPath, Token);
            Assert.Equal("SOURCE_CONTRACT_VIOLATIONS", Field(rejection, "disposition"));
            Assert.Contains(rejection.GetProperty("findings").EnumerateArray(), item => Field(item, "code") == "DISPLAY_INITIAL_ZERO_REQUIRED");
            Assert.False(File.Exists(Path.Combine(directory, "positive.complete.json")));
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));

            using var client = local.CreateAuthenticatedClient();
            local.Chat.LeadFileReplies["app.js"] = local.Chat.LeadReply;
            var finding = RepairLeadFinding.Replace("<h1>Notes</h1>", ">1</output>", StringComparison.Ordinal)
                .Replace("notes entry page", "calculator initial display", StringComparison.Ordinal);
            var source = await workflow.ReadSourceAsync(first.Project, root);
            var html = source.State.Sources.Single(file => file.Path == "index.html");
            local.Chat.EngineerReply = JsonSerializer.Serialize(new
            {
                summary = "Correct the exact initial display literal.",
                files = new[]
                {
                    new
                    {
                        path = html.Path,
                        purpose = html.Purpose,
                        content = html.Content.Replace(">1</output>", ">0</output>", StringComparison.Ordinal),
                    },
                },
                verificationNotes = new[] { "Static source recheck only." },
            });
            local.Chat.LineageRecheckReply = """
                {"verdict":"Addressed","rationale":"The exact cited initial display literal is now zero; the required native output remains."}
                """;
            if (mappingControl)
            {
                local.Chat.LeadFileReplies["index.html"] = finding;
                local.Chat.TriageReply = """
                    {"classification":"ImplementationDefect","rationale":"The native output literal is not zero.","rootCauseHypothesis":"Incorrect initial display markup."}
                    """;
                local.Chat.DecisionReply = """
                    {"toAgent":"ProductOwner","kind":"RepairRequested","summary":"Correct the exact classified initial display defect.","requestedRole":"SoftwareEngineer"}
                    """;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
                timeout.CancelAfter(TimeSpan.FromMinutes(3));
                finalRun = await workflow.D11ConvergePositiveAsync(ledger, first.Project, root, timeout.Token);
            }
            else
            {
                var (session, authority, request) = await workflow.PrepareLineageRepairAsync(first.Project, root, client, 2, finding);
                var cycle = await AdmitLineageAsync(client, LineageUrl(first.Project, session), request);
                Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(cycle.Id), Token)).State);
                var lineages = local.Services.GetRequiredService<ILineageRepairStore>();
                var final = await AwaitLineageStateAsync(lineages, first.Project, request.GrantId!,
                    view => view.Convergence?.State == "StaticConcernsAddressed");
                Assert.Equal(authority.ApprovalSha256, final.ApprovalSha256);
                finalRun = Assert.Single(final.Admissions).ChildRunId;
                Assert.Equal(cycle.RunId, finalRun);
            }

            Assert.NotEqual(root, finalRun);
            Assert.Equal(rejectedHash, BoundedHash(rejectedPath));
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
        }

        await using (var db = await contexts.CreateDbContextAsync(Token))
        {
            await ledger.CompletePositiveAsync(db, first.Project, finalRun, original, Token);
            var source = await EfEngineeringVerificationReader.ReadAsync(db, first.Project, finalRun, Token);
            Assert.True(source.SourceDiagnosticCurrent);
            Assert.False(StaticWebVerificationScope.Preview(source).ExecutionEnabled);
        }

        if (mappingControl)
        {
            var package = await CaptureD11CandidateAsync(local.Services, binding, positive, first.Project, finalRun, Token);
            Assert.Equal(root, package.RootRunId);
            Assert.Equal(finalRun, package.FinalRunId);
            Assert.Equal(control == "corrected" ? 2 : 1, package.Revisions.Count);
            Assert.Equal(control == "corrected" ? 3 : 2, package.Revisions.Sum(item => item.Receipts.Count));
            if (control == "corrected")
            {
                Assert.NotNull(await Record.ExceptionAsync(() => CaptureD11CandidateAsync(local.Services, binding, positive, first.Project, root, Token)));
            }

            ledger.RecordReviewPackage(package);
        }

        var diagnosticPath = Path.Combine(directory, "positive." + finalRun + ".diagnostic.json");
        var diagnostic = await ReadBoundedJsonAsync(diagnosticPath, Token);
        Assert.Equal("NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS", Field(diagnostic, "disposition"));
        Assert.True(File.Exists(Path.Combine(directory, "positive.complete.json")));
        if (control == "tampered-files")
        {
            // Preserve the original fixture completion while testing byte-level tampering.
            File.AppendAllText(diagnosticPath, " ");
            Assert.Throws<InvalidOperationException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
        }
        else
        {
            var grant = ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan);
            if (control == "tampered-database")
            {
                await using (var db = await contexts.CreateDbContextAsync(Token))
                {
                    await db.ActivityEvents.Where(row => row.ProjectId == first.Project && row.Kind == "BoundedSourceDiagnosticRecorded")
                        .ExecuteUpdateAsync(set => set.SetProperty(row => row.PayloadJson, "{}"), Token);
                }

                Assert.NotNull(await Record.ExceptionAsync(() => engineering.StartAsync(second.Project,
                    new StartEngineeringRunRequest(second.Plan.Revision, second.Plan.PlanSha256), Token, grant)));
            }
            else
            {
                var negativeRun = await GenerateAsync(second.Project, second.Plan, grant, false);
                Assert.NotEqual(finalRun, negativeRun);
                Assert.Equal(new[] { "history:2", "history:3" }, negative.DeliberateFailureCriteria);
                Assert.Equal("TestsFailed", negative.ExpectedOutcome);
                Assert.Equal(positive.Outline.Tasks.SelectMany(task => task.AcceptanceCriteria),
                    negative.Outline.Tasks.SelectMany(task => task.AcceptanceCriteria));
                await using (var db = await contexts.CreateDbContextAsync(Token))
                {
                    await ledger.CompleteNegativeAsync(db, second.Project, negativeRun, original, Token);
                    var source = await EfEngineeringVerificationReader.ReadAsync(db, second.Project, negativeRun, Token);
                    Assert.True(source.SourceDiagnosticCurrent);
                    Assert.False(StaticWebVerificationScope.Preview(source).ExecutionEnabled);
                    Assert.False(await db.Jobs.AnyAsync(row => row.ProjectId == second.Project && row.Kind == RepairCycleHandler.JobKind, Token));
                }

                if (mappingControl)
                {
                    var package = await CaptureD11CandidateAsync(local.Services, binding, negative, second.Project, negativeRun, Token);
                    Assert.Equal(negativeRun, package.RootRunId);
                    Assert.Single(package.Revisions);
                    Assert.Equal(new[] { "history:2", "history:3" }, package.DeliberateFailureCriteria);
                    ledger.RecordReviewPackage(package);
                }

                Assert.True(File.Exists(Path.Combine(directory, "negative-history-persistence.complete.json")));
                Assert.Throws<IOException>(() => ledger.Reserve(negative.Scenario, negative.RequestId, second.Plan));
            }
        }

        await using (var db = await contexts.CreateDbContextAsync(Token))
        {
            var refused = control.StartsWith("tampered-", StringComparison.Ordinal);
            Assert.Equal(refused ? 2 : control == "corrected" ? 5 : 4, local.Chat.EngineerCalls);
            Assert.Equal(refused ? 0 : 1, await db.EngineeringRuns.CountAsync(row => row.ProjectId == second.Project, Token));
            Assert.Empty(await db.NativePilotAdmissions.ToListAsync(Token));
            Assert.Empty(await db.NativeDispatchObligations.ToListAsync(Token));
            Assert.False(await db.ActivityEvents.AnyAsync(row => row.Kind == "BehavioralMappingApproved", Token));
        }

        Assert.Equal(validationHash, BoundedHash(validationPath));
        Assert.Equal(previewHash, BoundedHash(previewPath));
    }
}
