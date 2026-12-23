using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Agents.Engineering;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class SoftwareEngineerTests
{
    private const string Valid = """
        {"summary":"Creates the notes page entry point.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><title>Notes</title>"}],"verificationNotes":["Open the page"]}
        """;

    private const string Inspect = """{"toolRequest":{"name":"atlas.find_symbols","argument":"Notes"}}""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly EngineeringSourceFile Prior = new("index.html", "Entry", "<!doctype html>", Sha256Hex.Of("x").Value, "t", "2026");

    private static (SoftwareEngineerRequest Request, List<string> Receipts) Request(bool staticWeb = true, bool withPrior = false, bool linkedApp = false, string? taskContract = null)
    {
        var receipts = new List<string>();
        var plan = TestPlan.Approved(linkedApp, taskContract);
        var architecture = new ArchitectureBinding(ArchitectureReadinessStatus.Ready, plan.ArchitectureSha256, [],
        [
            new("technology-stack", 1, Sha256Hex.Of("a").Value, "s", "Static", "b", "t", staticWeb ? "static-web" : null),
            new("architecture-style", 1, Sha256Hex.Of("b").Value, "m", "Modules", "b", "t", null),
        ]);
        var request = new SoftwareEngineerRequest(ProjectId.New(), "qwen2.5-coder:14b", "Notes", "# Spec", plan, architecture,
            plan.Outline.Tasks[0], withPrior ? [Prior] : [], "engineering:r:notes-page",
            inspection => { receipts.Add("inspect " + inspection.Name); return Task.CompletedTask; },
            (attempt, category) => { receipts.Add($"reject {attempt} {category}"); return Task.CompletedTask; });
        return (request, receipts);
    }

    private static SoftwareEngineerAgent Agent(ScriptedInvoker invoker) =>
        new(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance), new FakeInspector());

    [Fact]
    public async Task Source_quality_delivers_approved_contract_and_corrects_dynamic_evaluation()
    {
        var (request, receipts) = Request(taskContract: EngineeringSourceQuality.PlanMarker);
        const string rejected = """
            {"summary":"Creates the notes page.","files":[{"path":"index.html","purpose":"Entry","content":"<!doctype html><title>Notes</title>"},{"path":"app.js","purpose":"Script","content":"let secret = eval('private-rejected-canary');"}],"verificationNotes":[]}
            """;
        var invoker = new ScriptedInvoker(rejected, Valid);
        var accepted = await Agent(invoker).ImplementAsync(request, Token);

        Assert.Equal(Sha256Hex.Of(Valid).Value, accepted.ResponseSha256);
        Assert.Equal(["reject 1 TASK_SOURCE_CONTRACT"], receipts);
        Assert.Equal(2, invoker.Calls.Count);
        Assert.Contains(invoker.Calls[0].Messages, message => message.Text.Contains(EngineeringSourceQuality.PlanMarker, StringComparison.Ordinal));
        Assert.Contains(invoker.Calls[0].Messages, message => message.Text.Contains("APPROVED SOURCE QUALITY", StringComparison.Ordinal));
        Assert.Contains("TASK_SOURCE_CONTRACT:", invoker.Calls[1].Messages[^1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("private-rejected-canary", invoker.Calls[1].Messages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Approved_linked_app_retries_a_missing_asset_before_accepting_the_complete_changeset()
    {
        var (request, receipts) = Request(linkedApp: true);
        const string missing = """
            {"summary":"Creates a linked entry page.","files":[{"path":"index.html","purpose":"Browser entry point",
             "content":"<!doctype html><script src=\"app.js\"></script>"}],"verificationNotes":[]}
            """;
        const string complete = """
            {"summary":"Creates a complete linked app.","files":[{"path":"index.html","purpose":"Browser entry point",
             "content":"<!doctype html><script src=\"app.js\"></script>"},{"path":"app.js","purpose":"Browser script",
             "content":"let x = 1;"}],"verificationNotes":[]}
            """;
        var invoker = new ScriptedInvoker(missing, complete);
        var accepted = await Agent(invoker).ImplementAsync(request, Token);

        Assert.Equal(Sha256Hex.Of(complete).Value, accepted.ResponseSha256);
        Assert.Equal(["reject 1 STATIC_WEB_ASSET_LINKS"], receipts);
        Assert.Equal(2, invoker.Calls.Count);
        Assert.Contains(invoker.Calls[0].Messages, message => message.Text.Contains("APPROVED LINKED-APP CONTRACT", StringComparison.Ordinal));
        Assert.Contains(invoker.Calls[1].Messages, message => message.Text.Contains(StaticWebTaskAssetContract.RejectionCategory, StringComparison.Ordinal));
        Assert.Equal(["index.html", "app.js"], accepted.Changes.Files.Select(file => file.Path));
    }

    [Fact]
    public async Task Task_source_contract_corrects_rejected_markup_within_existing_attempt_budget()
    {
        var (request, receipts) = Request(taskContract: TestPlan.TaskMarkupDeclaration);
        var runId = HexId.New();
        request = request with
        {
            ReferenceId = EngineeringRunState.ReferenceFor(runId, request.WorkItem.Id),
            WorkBinding = new AgentWorkBinding(runId, request.WorkItem.Id, HexId.New()),
        };
        var invoker = new ScriptedInvoker(TestPlan.TaskMarkupRejectedReply, TestPlan.TaskMarkupReply);
        var activity = new TraceActivity();
        var observer = new OperationalTrace(activity, activity, TimeProvider.System, NullLogger<OperationalTrace>.Instance);
        var agent = new SoftwareEngineerAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer),
            new FakeInspector());
        var accepted = await agent.ImplementAsync(request, Token);

        Assert.Equal(Sha256Hex.Of(TestPlan.TaskMarkupReply).Value, accepted.ResponseSha256);
        Assert.Equal(["reject 1 TASK_SOURCE_CONTRACT"], receipts);
        Assert.Equal(2, invoker.Calls.Count);
        Assert.Contains(invoker.Calls[0].Messages, message =>
            message.Text.Contains("APPROVED TASK SOURCE CONTRACT v1", StringComparison.Ordinal) &&
            message.Text.Contains("notes-page criterion 1", StringComparison.Ordinal));
        Assert.Contains("TASK_SOURCE_CONTRACT:", invoker.Calls[1].Messages[^1].Text, StringComparison.Ordinal);
        Assert.Contains("<output>", invoker.Calls[1].Messages[^1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("private-rejected-canary", invoker.Calls[1].Messages[^1].Text, StringComparison.Ordinal);
        using var rejection = System.Text.Json.JsonDocument.Parse(activity.Events.Single(e =>
            e.PayloadJson.Contains("ValidationRejected", StringComparison.Ordinal)).PayloadJson);
        var decision = rejection.RootElement.GetProperty("decision");
        Assert.Equal(TaskSourceContract.RejectionCategory, decision.GetProperty("category").GetString());
        Assert.True(decision.GetProperty("willRetry").GetBoolean());
        Assert.All(activity.Events, item =>
        {
            Assert.DoesNotContain("private-rejected-canary", item.PayloadJson, StringComparison.Ordinal);
            Assert.DoesNotContain("requires exactly one literal", item.PayloadJson, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task Task_source_contract_exhaustion_never_creates_a_fourth_attempt()
    {
        var (request, receipts) = Request(taskContract: TestPlan.TaskMarkupDeclaration);
        var invoker = new ScriptedInvoker(TestPlan.TaskMarkupRejectedReply, TestPlan.TaskMarkupRejectedReply,
            TestPlan.TaskMarkupRejectedReply);
        var error = await Assert.ThrowsAsync<DomainException>(() => Agent(invoker).ImplementAsync(request, Token));
        Assert.Equal(ErrorCode.ModelOutputRejected, error.Error);
        Assert.Equal(["reject 1 TASK_SOURCE_CONTRACT", "reject 2 TASK_SOURCE_CONTRACT", "reject 3 TASK_SOURCE_CONTRACT"], receipts);
        Assert.Equal(3, invoker.Calls.Count);
        Assert.All(invoker.Calls.Skip(1), call =>
            Assert.DoesNotContain("private-rejected-canary", call.Messages[^1].Text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Operational_trace_correlates_consultation_correction_and_acceptance_without_content()
    {
        var (request, receipts) = Request(withPrior: true);
        var runId = HexId.New();
        var jobId = HexId.New();
        request = request with
        {
            ReferenceId = EngineeringRunState.ReferenceFor(runId, request.WorkItem.Id),
            WorkBinding = new AgentWorkBinding(runId, request.WorkItem.Id, jobId),
        };
        var invoker = new ScriptedInvoker(Inspect, "{\"summary\":\"private-canary\"}", Valid);
        var activity = new TraceActivity();
        var observer = new OperationalTrace(activity, activity, TimeProvider.System, NullLogger<OperationalTrace>.Instance);
        var agent = new SoftwareEngineerAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer),
            new FakeInspector());

        var result = await agent.ImplementAsync(request, Token);

        Assert.Equal(Sha256Hex.Of(Valid).Value, result.ResponseSha256);
        Assert.Equal(2, receipts.Count);
        var ids = invoker.Calls.Select(c => c.Trace!).ToArray();
        Assert.All(ids, id => Assert.Equal(ids[0].InvocationId, id.InvocationId));
        Assert.Equal([1, 2, 3], ids.Select(id => id.Round));
        Assert.Equal([1, 1, 2], ids.Select(id => id.Attempt));
        var manifests = invoker.Calls.Select(call => call.ContextManifest!).ToArray();
        Assert.Equal("AtlasConsultation", manifests[1].Categories[^1]);
        Assert.Equal("ContractCorrection", manifests[2].Categories[^1]);
        Assert.Equal(manifests[0].Categories.Count + 2, manifests[2].Categories.Count);
        Assert.All(invoker.Calls, call => Assert.Equal(call.Messages.Count, call.ContextManifest!.Categories.Count));
        Assert.All(activity.Events, e =>
        {
            Assert.Equal(request.ProjectId, e.ProjectId);
            Assert.Equal(ids[0].InvocationId, e.ReferenceId);
            Assert.DoesNotContain("private-canary", e.PayloadJson, StringComparison.Ordinal);
            Assert.DoesNotContain("Notes", e.PayloadJson, StringComparison.Ordinal);
            using var json = System.Text.Json.JsonDocument.Parse(e.PayloadJson);
            var binding = json.RootElement.GetProperty("workBinding");
            Assert.Equal(runId, binding.GetProperty("runId").GetString());
            Assert.Equal(jobId, binding.GetProperty("jobId").GetString());
            Assert.Equal(request.WorkItem.Id, binding.GetProperty("workItemId").GetString());
        });
        Assert.Equal(["InvocationStarted", "RoundStarted", "TransportReturned", "ConsultationAppended",
            "RoundStarted", "TransportReturned", "ValidationRejected", "CorrectionAppended", "RoundStarted", "TransportReturned",
            "CandidateAccepted"], activity.Events.Select(e =>
                System.Text.Json.JsonDocument.Parse(e.PayloadJson).RootElement.GetProperty("stage").GetString()));
        using var atlas = System.Text.Json.JsonDocument.Parse(activity.Events.Single(e =>
            e.PayloadJson.Contains("ConsultationAppended", StringComparison.Ordinal)).PayloadJson);
        var decision = atlas.RootElement.GetProperty("decision");
        Assert.Equal("atlas.find_symbols", decision.GetProperty("tool").GetString());
        Assert.Equal(Sha256Hex.Of("rev").Value, decision.GetProperty("sourceRevision").GetString());
        Assert.Equal(1, decision.GetProperty("resultCount").GetInt32());
        Assert.Equal(1, decision.GetProperty("consultationOrdinal").GetInt32());
        Assert.Equal(2, decision.GetProperty("consultationLimit").GetInt32());
    }

    [Fact]
    public async Task Context_manifest_matches_actual_prior_source_excerpts_without_paths_or_text()
    {
        var (request, _) = Request();
        static EngineeringSourceFile File(string path, int length) =>
            new(path, "private-purpose", new string('x', length), Sha256Hex.Of(path).Value, "t", "2026");

        request = request with
        {
            ExistingFiles = [File("z-private.js", 50), File("a-private.js", 3000), File("index.html", 13000)],
        };
        var activity = new TraceActivity();
        var observer = new OperationalTrace(activity, activity, TimeProvider.System, NullLogger<OperationalTrace>.Instance);
        var invoker = new ScriptedInvoker(Valid);
        var agent = new SoftwareEngineerAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer),
            new FakeInspector());

        await agent.ImplementAsync(request, Token);

        var call = Assert.Single(invoker.Calls);
        var manifest = call.ContextManifest!;
        Assert.False(manifest.LaunchPreparation);
        Assert.Equal(12000, manifest.PerFileLimit);
        Assert.Equal(14000, manifest.TotalBudget);
        Assert.Equal(request.Plan.PlanSha256, manifest.PlanSha256);
        Assert.Equal(request.Plan.SpecificationSha256, manifest.SpecificationSha256);
        Assert.Equal(request.Plan.ArchitectureSha256, manifest.ArchitectureSha256);
        Assert.Equal(call.Messages.Count, manifest.Categories.Count);
        Assert.Equal([12000, 2000, 0], manifest.SourceFiles.Select(file => file.IncludedCharacters));
        Assert.Equal(["PerFileLimit", "TotalBudget", "TotalBudget"], manifest.SourceFiles.Select(file => file.Reason));
        var prior = call.Messages[manifest.Categories.ToList().IndexOf("PriorSource")].Text;
        using var actual = System.Text.Json.JsonDocument.Parse(prior[prior.IndexOf('\n')..]);
        var files = actual.RootElement.EnumerateArray().ToArray();
        Assert.Equal(manifest.SourceFiles.Count, files.Length);
        for (var i = 0; i < files.Length; i++)
        {
            Assert.Equal(files[i].GetProperty("Sha256").GetString(), manifest.SourceFiles[i].Sha256);
            Assert.Equal(files[i].GetProperty("originalLength").GetInt32(), manifest.SourceFiles[i].OriginalCharacters);
            Assert.Equal(files[i].GetProperty("content").GetString()!.Length, manifest.SourceFiles[i].IncludedCharacters);
        }

        var round = Assert.Single(activity.Events, e => e.PayloadJson.Contains("RoundStarted", StringComparison.Ordinal));
        Assert.DoesNotContain("private", round.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain("index.html", round.PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 100), round.PayloadJson, StringComparison.Ordinal);
        Assert.True(round.PayloadJson.Length <= ActivityEvent.MaxPayloadLength);
        using var observed = System.Text.Json.JsonDocument.Parse(round.PayloadJson);
        Assert.Equal(3, observed.RootElement.GetProperty("contextManifest").GetProperty("sourceFiles").GetArrayLength());
    }

    [Fact]
    public async Task Operational_trace_failure_does_not_change_engineering_result()
    {
        var (request, _) = Request();
        var activity = new TraceActivity { FailWrites = true };
        var observer = new OperationalTrace(activity, activity, TimeProvider.System, NullLogger<OperationalTrace>.Instance);
        var agent = new SoftwareEngineerAgent(new AgentPipeline(new ScriptedInvoker(Valid),
            NullLogger<AgentPipeline>.Instance, observer), new FakeInspector());

        var result = await agent.ImplementAsync(request, Token);

        Assert.Equal(Sha256Hex.Of(Valid).Value, result.ResponseSha256);
        Assert.Empty(activity.Events);
    }

    [Fact]
    public async Task Operational_trace_does_not_mark_a_terminal_rejection_as_accepted()
    {
        var (request, _) = Request();
        var activity = new TraceActivity();
        var observer = new OperationalTrace(activity, activity, TimeProvider.System, NullLogger<OperationalTrace>.Instance);
        var invoker = new ScriptedInvoker("{\"summary\":\"invalid\"}", "{\"summary\":\"invalid\"}", "{\"summary\":\"invalid\"}");
        var agent = new SoftwareEngineerAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer),
            new FakeInspector());

        var error = await Assert.ThrowsAsync<DomainException>(() => agent.ImplementAsync(request, Token));

        Assert.Equal(ErrorCode.ModelOutputRejected, error.Error);
        Assert.Contains("InvocationStopped", activity.Events[^1].PayloadJson, StringComparison.Ordinal);
        Assert.DoesNotContain(activity.Events, e => e.PayloadJson.Contains("CandidateAccepted", StringComparison.Ordinal));
        Assert.Equal(3, invoker.Calls.Count);
        Assert.Equal(2, activity.Events.Count(e => e.PayloadJson.Contains("\"stage\":\"CorrectionAppended\"", StringComparison.Ordinal)));
        using var final = System.Text.Json.JsonDocument.Parse(activity.Events[^2].PayloadJson);
        Assert.Equal("ValidationRejected", final.RootElement.GetProperty("stage").GetString());
        Assert.False(final.RootElement.GetProperty("decision").GetProperty("willRetry").GetBoolean());
    }

    [Fact]
    public async Task Disabled_observer_keeps_original_call_contract()
    {
        var (request, _) = Request();
        var invoker = new ScriptedInvoker(Valid);

        await Agent(invoker).ImplementAsync(request, Token);

        var call = Assert.Single(invoker.Calls);
        Assert.Null(call.Trace);
        Assert.Null(call.ContextManifest);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Optional_storage_failure_stops_observing_only_that_invocation(bool slow)
    {
        var (request, receipts) = Request(withPrior: true);
        var activity = new FaultingObservationActivity { FailWrites = true, Slow = slow };
        var observer = new OperationalTrace(activity, activity, TimeProvider.System, NullLogger<OperationalTrace>.Instance);
        var invoker = new ScriptedInvoker(Inspect, "{\"summary\":\"invalid\"}", Valid);
        var agent = new SoftwareEngineerAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer),
            new FakeInspector());

        var result = await agent.ImplementAsync(request, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(Sha256Hex.Of(Valid).Value, result.ResponseSha256);
        Assert.Equal(2, receipts.Count);
        Assert.Equal(3, invoker.Calls.Count);
        Assert.Equal(1, activity.WriteAttempts);
        Assert.Equal(0, activity.HintAttempts);
        Assert.Empty(activity.Events);
        Assert.All(invoker.Calls, call => Assert.True(call.Trace!.ObservationHealth.WritesSuppressed));
        if (slow)
        {
            Assert.True(activity.WriteCancelled);
        }

        activity.FailWrites = false;
        var next = new ScriptedInvoker(Valid);
        var nextAgent = new SoftwareEngineerAgent(new AgentPipeline(next, NullLogger<AgentPipeline>.Instance, observer),
            new FakeInspector());
        var accepted = await nextAgent.ImplementAsync(request, Token);

        Assert.Equal(Sha256Hex.Of(Valid).Value, accepted.ResponseSha256);
        Assert.False(Assert.Single(next.Calls).Trace!.ObservationHealth.WritesSuppressed);
        Assert.Equal(4, activity.Events.Count);
        Assert.Equal(3, activity.HintAttempts);
    }

    [Fact]
    public async Task Optional_notification_failure_does_not_suppress_durable_observations()
    {
        var (request, _) = Request(withPrior: true);
        var activity = new FaultingObservationActivity { FailHints = true, Slow = true };
        var observer = new OperationalTrace(activity, activity, TimeProvider.System, NullLogger<OperationalTrace>.Instance);
        var invoker = new ScriptedInvoker(Inspect, "{\"summary\":\"invalid\"}", Valid);
        var agent = new SoftwareEngineerAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer),
            new FakeInspector());

        var result = await agent.ImplementAsync(request, Token).WaitAsync(TestLimits.Stuck, Token);

        Assert.Equal(Sha256Hex.Of(Valid).Value, result.ResponseSha256);
        Assert.Equal(11, activity.Events.Count);
        Assert.Equal(9, activity.WriteAttempts);
        Assert.Equal(1, activity.HintAttempts);
        Assert.True(activity.HintCancelled);
        Assert.All(invoker.Calls, call =>
        {
            var trace = Assert.IsType<AgentTraceContext>(call.Trace);
            Assert.True(trace.ObservationHealth.HintsSuppressed);
            Assert.False(trace.ObservationHealth.WritesSuppressed);
        });
    }

    [Fact]
    public async Task Optional_storage_failure_cannot_turn_terminal_rejection_into_acceptance()
    {
        var (request, receipts) = Request();
        var activity = new FaultingObservationActivity { FailWrites = true };
        var observer = new OperationalTrace(activity, activity, TimeProvider.System, NullLogger<OperationalTrace>.Instance);
        var invoker = new ScriptedInvoker("invalid", "invalid", "invalid");
        var agent = new SoftwareEngineerAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer),
            new FakeInspector());

        var error = await Assert.ThrowsAsync<DomainException>(() => agent.ImplementAsync(request, Token));

        Assert.Equal(ErrorCode.ModelOutputRejected, error.Error);
        Assert.Equal(3, invoker.Calls.Count);
        Assert.Equal(3, receipts.Count);
        Assert.Equal(1, activity.WriteAttempts);
        Assert.Empty(activity.Events);
    }

    private sealed class FaultingObservationActivity : IActivityWriter, IObservatoryObservationPairWriter, IActivityNotifier
    {
        public bool FailWrites { get; set; }

        public bool FailHints { get; init; }

        public bool Slow { get; init; }

        public int WriteAttempts { get; private set; }

        public int HintAttempts { get; private set; }

        public bool WriteCancelled { get; private set; }

        public bool HintCancelled { get; private set; }

        public List<ActivityEvent> Events { get; } = [];

        public Task AppendAsync(ActivityEvent activity, CancellationToken cancellation) =>
            WriteAsync([activity], cancellation);

        public Task AppendPairAsync(ActivityEvent first, ActivityEvent second, CancellationToken cancellation) =>
            WriteAsync([first, second], cancellation);

        private async Task WriteAsync(ActivityEvent[] rows, CancellationToken cancellation)
        {
            WriteAttempts++;
            if (FailWrites)
            {
                if (Slow)
                {
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
                    }
                    catch (OperationCanceledException)
                    {
                        WriteCancelled = true;
                        throw;
                    }
                }

                throw new IOException("Synthetic private-canary storage error.");
            }

            Events.AddRange(rows);
        }

        public async Task NotifyAsync(ProjectId projectId, CancellationToken cancellation)
        {
            HintAttempts++;
            if (FailHints)
            {
                if (Slow)
                {
                    try
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
                    }
                    catch (OperationCanceledException)
                    {
                        HintCancelled = true;
                        throw;
                    }
                }

                throw new IOException("Synthetic private-canary notification error.");
            }
        }
    }

    private sealed class TraceActivity : IActivityWriter, IActivityNotifier
    {
        public List<ActivityEvent> Events { get; } = [];

        public bool FailWrites { get; init; }

        public Task AppendAsync(ActivityEvent activity, CancellationToken cancellation)
        {
            if (FailWrites)
            {
                throw new InvalidOperationException("Synthetic observation failure.");
            }

            Events.Add(activity);
            return Task.CompletedTask;
        }

        public Task NotifyAsync(ProjectId projectId, CancellationToken cancellation) => Task.CompletedTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Repair_retry_preserves_required_scope_and_does_not_echo_rejected_content(bool staged)
    {
        var (request, _) = Request();
        var original = "<!doctype html><title>Old</title>\n";
        var prior = new EngineeringSourceFile("index.html", "Browser entry point", original, Sha256Hex.Of(original).Value, "notes-page", "2026");
        var repair = new SoftwareRepairRequest(request.ProjectId, request.Model, request.Objective, request.ApprovedSpecification,
            request.Plan, request.Architecture, [prior], ["index.html"], [], request.ReferenceId)
        {
            StagedPaths = staged ? ["index.html", "app.js"] : null,
            WebTestResults = "RESULT-CANARY",
        };
        var invoker = new ScriptedInvoker("private-canary-invalid-json", Valid);
        var agent = new SoftwareRepairAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance));

        var result = await agent.RepairAsync(repair, Token);
        Assert.Contains(invoker.Calls[0].Messages, m => m.Text.StartsWith("OBSERVED TEST RESULTS OF THE SAVED FILES", StringComparison.Ordinal) &&
            m.Text.Contains("RESULT-CANARY", StringComparison.Ordinal));

        Assert.Equal("index.html", Assert.Single(result.Changes.Files).Path);
        var correction = invoker.Calls[1].Messages[^1].Text;
        Assert.Contains("JSON_SYNTAX", correction, StringComparison.Ordinal);
        Assert.Contains(staged ? "exactly one complete replacement" : "every changed file necessary", correction, StringComparison.Ordinal);
        if (staged)
        {
            Assert.DoesNotContain("every changed file necessary", correction, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("return fewer files", correction, StringComparison.Ordinal);
        Assert.DoesNotContain("private-canary", correction, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public async Task Repair_asks_for_its_exact_shape_and_generation_does_not(bool staged, int files)
    {
        var (request, _) = Request();
        const string html = "<!doctype html><title>Old</title>\n";
        var prior = new EngineeringSourceFile("index.html", "Browser entry point", html, Sha256Hex.Of(html).Value, "notes-page", "2026");
        var script = prior with { Path = "app.js", Content = "const a = 1;\n", Sha256 = Sha256Hex.Of("const a = 1;\n").Value };
        var repair = new SoftwareRepairRequest(request.ProjectId, request.Model, request.Objective, request.ApprovedSpecification,
            request.Plan, request.Architecture, [script, prior], staged ? ["index.html"] : ["app.js", "index.html"], [], request.ReferenceId)
        {
            StagedPaths = staged ? ["app.js", "index.html"] : null,
        };
        var repairing = new ScriptedInvoker(Valid);
        await new SoftwareRepairAgent(new AgentPipeline(repairing, NullLogger<AgentPipeline>.Instance)).RepairAsync(repair, Token);

        var schema = repairing.Calls[0].ResponseSchema!.Value;
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["summary", "files", "verificationNotes"], Texts(schema.GetProperty("required")));
        var list = schema.GetProperty("properties").GetProperty("files");
        Assert.Equal(files, list.GetProperty("maxItems").GetInt32());
        var file = list.GetProperty("items");
        Assert.False(file.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["path", "purpose", "content"], Texts(file.GetProperty("required")));
        Assert.Equal(repair.AuthorizedPaths, Texts(file.GetProperty("properties").GetProperty("path").GetProperty("enum")));
        Assert.False(file.GetProperty("properties").GetProperty("content").TryGetProperty("maxLength", out _));
        Assert.Equal("array", schema.GetProperty("properties").GetProperty("verificationNotes").GetProperty("type").GetString());

        var generating = new ScriptedInvoker(Valid);
        await Agent(generating).ImplementAsync(request, Token);
        Assert.Null(generating.Calls[0].ResponseSchema);

        static IEnumerable<string?> Texts(System.Text.Json.JsonElement values) => values.EnumerateArray().Select(v => v.GetString());
    }

    [Fact]
    public void Policies_are_v1_verbatim()
    {
        static string Hash(string text) =>
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"))));

        Assert.Equal("7caa515046b38ae2335c34d1e93dc1a4d2e2df93044061738d47e85c7e9da60b", Hash(SoftwareEngineerContracts.Policy));
        Assert.Equal("f8fe8b5c0fb45116df11d19957bff985921362adddf9abe22a911607818313c7",
            Hash(SoftwareEngineerContracts.AtlasInspectionPolicy));
    }

    [Fact]
    public async Task Rejected_output_is_recorded_by_category_and_corrected_with_the_hint_only()
    {
        var (request, receipts) = Request();
        var invoker = new ScriptedInvoker("{\"summary\":\"short\"}", Valid);

        var result = await Agent(invoker).ImplementAsync(request, Token);

        Assert.Equal("index.html", Assert.Single(result.Changes.Files).Path);
        Assert.Equal(Sha256Hex.Of(Valid).Value, result.ResponseSha256); // The exact accepted response, for provenance.
        Assert.Equal(["reject 1 SUMMARY"], receipts);
        Assert.StartsWith("The previous response FAILED validation. Reason: SUMMARY:", invoker.Calls[1].Messages[^1].Text,
            StringComparison.Ordinal);
        Assert.DoesNotContain("short", invoker.Calls[1].Messages[^1].Text, StringComparison.Ordinal);
        Assert.Equal(SoftwareEngineerContracts.Policy, invoker.Calls[0].Policy); // No prior files: no inspection policy.
    }

    [Fact]
    public async Task Static_web_output_must_use_static_paths_and_start_with_index_html()
    {
        var (request, receipts) = Request();
        var typescript = Valid.Replace("index.html", "app.ts", StringComparison.Ordinal);
        var script = Valid.Replace("index.html", "app.js", StringComparison.Ordinal);

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            Agent(new ScriptedInvoker(typescript, script, typescript)).ImplementAsync(request, Token));

        Assert.Equal(ErrorCode.ModelOutputRejected, error.Error);
        Assert.Equal(["reject 1 STATIC_WEB_PATH", "reject 2 STATIC_WEB_ENTRY", "reject 3 STATIC_WEB_PATH"], receipts);
    }

    [Fact]
    public async Task Atlas_inspections_do_not_use_attempts_and_a_third_is_refused()
    {
        var (request, receipts) = Request(withPrior: true);
        var invoker = new ScriptedInvoker(Inspect, Inspect, Valid);

        await Agent(invoker).ImplementAsync(request, Token);
        var (again, againReceipts) = Request(withPrior: true);
        var error = await Assert.ThrowsAsync<DomainException>(() =>
            Agent(new ScriptedInvoker(Inspect, Inspect, Inspect)).ImplementAsync(again, Token));

        Assert.Equal(["inspect atlas.find_symbols", "inspect atlas.find_symbols"], receipts);
        Assert.StartsWith("HOST CODE ATLAS READ-ONLY RESULT (2/2;", invoker.Calls[2].Messages[^1].Text, StringComparison.Ordinal);
        Assert.EndsWith(SoftwareEngineerContracts.AtlasInspectionPolicy, invoker.Calls[0].Policy, StringComparison.Ordinal);
        Assert.Equal(ErrorCode.AtlasToolLimit, error.Error);
        Assert.Equal(2, againReceipts.Count);
    }

    [Fact]
    public async Task Truncated_transport_output_is_recorded_and_retried()
    {
        var (request, receipts) = Request(staticWeb: false);

        await Agent(new ScriptedInvoker(ErrorCode.ModelOutputTruncated, Valid)).ImplementAsync(request, Token);

        Assert.Equal(["reject 1 OUTPUT_TRUNCATED"], receipts);
    }

    [Theory]
    [InlineData("", "EMPTY_RESPONSE")]
    [InlineData("{", "JSON_SYNTAX")]
    [InlineData("""{"summary":"Creates the notes page.","files":[],"verificationNotes":[]}""", "FILES_COUNT")]
    [InlineData("""{"summary":"Creates the notes page.","files":[{"path":"../x.js","purpose":"Escape","content":"let a;"}],"verificationNotes":[]}""", "FILE_PATH")]
    [InlineData("""{"summary":"Creates the notes page.","files":[{"path":"a.json","purpose":"Config","content":"{ bad"}],"verificationNotes":[]}""", "FILE_CONTENT")] // As in v1: the file check reports it first.
    public void Diagnosis_names_the_first_problem(string raw, string category)
    {
        Assert.False(SoftwareEngineerContracts.TryParse(raw, out _, out var reason));
        Assert.Equal(category, SoftwareEngineerContracts.Category(reason));
    }

    private sealed class FakeInspector : IAtlasInspector
    {
        public int MaximumPerTask => 2;

        public bool IsRequest(string text) => text.Contains("toolRequest", StringComparison.Ordinal);

        public AtlasInspectionReply? TryInspect(string text, string planSha256, IReadOnlyList<EngineeringSourceFile> files) =>
            IsRequest(text) ? new(new AtlasInspection("atlas.find_symbols", Sha256Hex.Of("rev").Value, 1), "{\"count\":1}") : null;
    }
}

/// <summary>An approved one-task plan, built through the planning rules.</summary>
internal static class TestPlan
{
    internal const string TaskMarkupDeclaration = TaskSourceContract.Prefix + "v1|notes-page|1|index.html|output|id|status";
    internal const string TaskMarkupReply = """
        {"summary":"Creates the notes page entry point.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><title>Notes</title><output id=\"status\">Ready</output>"}],"verificationNotes":[]}
        """;
    internal const string TaskMarkupRejectedReply = """
        {"summary":"Creates the notes page entry point.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><title>Notes</title><div id=\"status\">private-rejected-canary</div>"}],"verificationNotes":[]}
        """;

    public static ImplementationPlan Approved(bool linkedApp = false, string? taskContract = null)
    {
        var projectId = ProjectId.New();
        var interview = new Domain.Discovery.Interview(projectId, null, [], []);
        var now = DateTimeOffset.UtcNow;
        interview.CommitTurn(0, null, "qwen2.5-coder:14b", new("Who uses it?", false), now);
        interview.CommitTurn(1, "Me", "qwen2.5-coder:14b", new("What should it do?", false), now);
        var draft = interview.CommitDraft(3, "qwen2.5-coder:14b", "# Notes\n" + new string('s', 200), now);
        interview.Approve(draft.Version, draft.Sha256, now);
        var state = new PlanningState(projectId, interview.ApprovedSpecification, [], []);
        ArchitectureOption[] options = [new("static-site", "Static site", "Simple", "No server", "static-web"),
            new("small-api", "Small API", "Logic", "More parts", null)];
        foreach (var topic in ArchitectureDecision.Topics)
        {
            var d = state.ProposeDecision(new(topic, 0, draft.Version, draft.Sha256, "static-site", "Smallest.", options), ErrorCode.InvalidInput, now);
            state.ReviewDecision(topic, 1, d.ProposalSha256, "Approve", "static-site", "APPROVE " + d.ProposalSha256, now);
        }

        var plan = state.ProposePlan(0, draft.Version, draft.Sha256, state.Architecture.Sha256, "qwen2.5-coder:14b",
            new ImplementationOutline("Build the notes page as one small slice first.",
                [new ImplementationWorkItem("notes-page", "Notes page", "Write the page markup and script.", [], ["Notes are listed"])],
                linkedApp ? [StaticWebTaskAssetContract.PlanMarker] : taskContract is not null ? [taskContract] : ["Open the page"], []), now);
        return state.ApprovePlan(1, plan.PlanSha256, "APPROVE " + plan.PlanSha256, now);
    }
}
