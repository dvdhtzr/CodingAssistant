using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using CodingAssistant.Agents.Engineering;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class NativeEngineerLoopTests
{
    private const string Valid = """
        {"summary":"Creates the notes page entry point.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><title>Notes</title>"}],"verificationNotes":["Open the page"]}
        """;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string Digest => Sha256Hex.Of("digest:qwen2.5-coder:14b").Value;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_tool_and_correction_use_distinct_leases_then_return_exact_candidate(bool streaming)
    {
        using var fixture = new Fixture(streaming, Tool("notes"), Answer("{\"summary\":\"private-rejected\"}"), Answer(Valid));
        var result = await fixture.RunAsync();
        Assert.Equal(Sha256Hex.Of(Valid).Value, result.ResponseSha256);
        Assert.Equal(3, fixture.Handler.Bodies.Count);
        Assert.Single(fixture.Authority.Admitted);
        Assert.Equal(fixture.Authority.Admitted, fixture.Authority.Completed);
        Assert.Equal(1, fixture.Inspector.Calls);
        Assert.Single(fixture.Rejections);
        Assert.StartsWith("1:", fixture.Rejections[0], StringComparison.Ordinal);
        Assert.All(fixture.Leases.Finished, pair => Assert.Equal(InferenceLeaseState.ResponseAccepted, pair.Lease.State));
        var native = fixture.Leases.Finished[0];
        Assert.Equal("OllamaNativeToolResponseAccepted", native.Event.Kind);
        Assert.Equal(Digest, native.Lease.ModelDigest);
        Assert.Null(native.Lease.ResponseSha256);
        Assert.Null(fixture.Leases.Finished[1].Lease.ResponseSha256);
        Assert.Equal(result.ResponseSha256, fixture.Leases.Finished[2].Lease.ResponseSha256);
        var proof = Assert.IsType<QualifiedEngineerCandidate>(result.QualifiedCandidate);
        Assert.Equal(fixture.Leases.Finished[2].Lease.Id, proof.LeaseId);
        Assert.Equal(proof.CompletionPayload(), fixture.Leases.Finished[2].Event.PayloadJson);
        Assert.Equal(CanonicalJson.Hash(ChangeSetRules.Validate(result.Changes)).Value, proof.ChangesSha256);
        Assert.Equal(native.Lease.Id, fixture.Authority.Admitted[0].LeaseId);
        Assert.Equal(0, fixture.Scheduler.Snapshot().Active);
        using var body = JsonDocument.Parse(fixture.Handler.Bodies[1]);
        var messages = body.RootElement.GetProperty("messages");
        Assert.Equal("assistant", messages[messages.GetArrayLength() - 2].GetProperty("role").GetString());
        Assert.Equal("atlas_find_symbols", messages[messages.GetArrayLength() - 1].GetProperty("tool_name").GetString());
        Assert.Equal("tool", messages[messages.GetArrayLength() - 1].GetProperty("role").GetString());
        Assert.DoesNotContain("private-rejected", fixture.Handler.Bodies[2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Task_source_contract_native_candidate_correction_uses_existing_attempt_and_lease_budget(bool streaming)
    {
        using var fixture = new Fixture(streaming,
            [Answer(TestPlan.TaskMarkupRejectedReply), Answer(TestPlan.TaskMarkupReply)], TestPlan.TaskMarkupDeclaration);
        var result = await fixture.RunAsync();

        Assert.Equal(Sha256Hex.Of(TestPlan.TaskMarkupReply).Value, result.ResponseSha256);
        Assert.Equal(["1:TASK_SOURCE_CONTRACT"], fixture.Rejections);
        Assert.Equal(2, fixture.Handler.Bodies.Count);
        Assert.Contains("APPROVED TASK SOURCE CONTRACT v1", fixture.Handler.Bodies[0], StringComparison.Ordinal);
        Assert.Contains("TASK_SOURCE_CONTRACT", fixture.Handler.Bodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain("private-rejected-canary", fixture.Handler.Bodies[1], StringComparison.Ordinal);
        Assert.Empty(fixture.Authority.Admitted);
        Assert.Null(fixture.Leases.Finished[0].Lease.ResponseSha256);
        Assert.Equal(result.ResponseSha256, fixture.Leases.Finished[1].Lease.ResponseSha256);
        Assert.Equal(0, fixture.Scheduler.Snapshot().Active);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Task_source_contract_native_exhaustion_does_not_accept_or_replay_a_candidate(bool streaming)
    {
        using var fixture = new Fixture(streaming,
            [Answer(TestPlan.TaskMarkupRejectedReply), Answer(TestPlan.TaskMarkupRejectedReply),
                Answer(TestPlan.TaskMarkupRejectedReply)], TestPlan.TaskMarkupDeclaration);
        var error = await Assert.ThrowsAsync<DomainException>(() => fixture.RunAsync());
        Assert.Equal(ErrorCode.ModelOutputRejected, error.Error);
        Assert.Equal(["1:TASK_SOURCE_CONTRACT", "2:TASK_SOURCE_CONTRACT", "3:TASK_SOURCE_CONTRACT"], fixture.Rejections);
        Assert.Equal(3, fixture.Handler.Bodies.Count);
        Assert.All(fixture.Leases.Finished, pair => Assert.Null(pair.Lease.ResponseSha256));
        Assert.Equal(0, fixture.Scheduler.Snapshot().Active);
    }

    [Theory]
    [InlineData("deny-before")]
    [InlineData("stale-after")]
    [InlineData("duplicate")]
    [InlineData("third")]
    [InlineData("oversize")]
    public async Task Denial_stale_result_duplicate_or_exhaustion_never_continues_unsafely(string scenario)
    {
        var second = scenario == "duplicate" ? "notes" : "other";
        using var fixture = new Fixture(true, Tool("notes"), Tool(second), Tool("third"));
        fixture.Authority.DenyAdmission = scenario == "deny-before";
        fixture.Authority.DenyCompletion = scenario == "stale-after";
        fixture.Inspector.Oversize = scenario == "oversize";
        await Assert.ThrowsAsync<DomainException>(() => fixture.RunAsync());
        var expectedLookups = scenario == "deny-before" ? 0 : scenario == "third" ? 2 : 1;
        Assert.Equal(expectedLookups, fixture.Inspector.Calls);
        Assert.Equal(scenario == "third" ? 3 : scenario == "duplicate" ? 2 : 1, fixture.Handler.Bodies.Count);
        Assert.Equal(scenario is "duplicate" ? 1 : scenario is "third" ? 2 : 0, fixture.Authority.Completed.Count);
        Assert.Equal(0, fixture.Scheduler.Snapshot().Active);
    }

    [Fact]
    public async Task Aborted_answer_without_native_tools_uses_one_of_the_three_attempts()
    {
        using var fixture = new Fixture(true, [Aborted, Answer(Valid)], null, nativeAtlas: false);
        fixture.Request = fixture.Request with { ExistingFiles = [] };
        var result = await fixture.RunAsync();
        Assert.Equal(Sha256Hex.Of(Valid).Value, result.ResponseSha256);
        Assert.Equal(["1:EMPTY_OR_INVALID_RESPONSE"], fixture.Rejections);
        Assert.Equal(2, fixture.Handler.Bodies.Count);
    }

    [Fact]
    public async Task Noncooperative_atlas_timeout_produces_local_model_unavailable()
    {
        using var fixture = new Fixture(true, TimeSpan.FromMilliseconds(10), Tool("notes"), Answer(Valid));
        fixture.Inspector.SlowMs = 100;
        var ex = await Assert.ThrowsAsync<DomainException>(() => fixture.RunAsync());
        Assert.Equal(ErrorCode.LocalModelUnavailable, ex.Error);
        Assert.Equal(1, fixture.Inspector.Calls);
    }

    [Fact]
    public async Task Outer_cancellation_during_atlas_inspection_propagates_as_cancelled()
    {
        using var fixture = new Fixture(true, Tool("notes"), Answer(Valid));
        using var cts = new CancellationTokenSource();
        fixture.Inspector.OnInspect = _ => cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.RunAsync(cancellation: cts.Token));
    }

    [Fact]
    public async Task Outer_cancellation_mid_round_propagates_as_cancelled_no_source_write()
    {
        using var cts = new CancellationTokenSource();
        using var fixture = new Fixture(true, Answer(Valid));
        fixture.Handler.BeforeReply = () => cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.RunAsync(cancellation: cts.Token));
        Assert.DoesNotContain(fixture.Leases.Finished, pair => pair.Lease.State == InferenceLeaseState.ResponseAccepted);
    }

    [Fact]
    public async Task Missing_source_digest_mismatch_and_terminal_rejection_fail_closed()
    {
        using var noSource = new Fixture(true, Tool("notes"));
        noSource.Request = noSource.Request with { ExistingFiles = [] };
        await Assert.ThrowsAsync<DomainException>(() => noSource.RunAsync());
        Assert.Empty(noSource.Authority.Admitted);
        Assert.Equal(0, noSource.Inspector.Calls);
        using var wrongSpec = new Fixture(true, Answer(Valid));
        wrongSpec.Request = wrongSpec.Request with { ApprovedSpecification = "substituted" };
        await Assert.ThrowsAsync<DomainException>(() => wrongSpec.RunAsync());
        Assert.Empty(wrongSpec.Handler.Bodies);
        using var wrongDigest = new Fixture(true, Answer(Valid));
        await Assert.ThrowsAsync<DomainException>(() => wrongDigest.RunAsync(Sha256Hex.Of("wrong").Value));
        Assert.Empty(wrongDigest.Handler.Bodies);
        using var rejected = new Fixture(true, Answer("{}"), Answer("{}"), Answer("{}"));
        await Assert.ThrowsAsync<DomainException>(() => rejected.RunAsync());
        Assert.Equal(3, rejected.Rejections.Count);
        Assert.Equal(3, rejected.Handler.Bodies.Count);
    }

    private const string Aborted = """{"error":"prediction aborted, token repeat limit reached"}""";

    private static string Tool(string query) => JsonSerializer.Serialize(new
    {
        done = true,
        done_reason = "stop",
        message = new
        {
            role = "assistant",
            content = "",
            tool_calls = new[] { new { function = new { name = "atlas_find_symbols", index = 0, arguments = new { query } } } },
        },
    });

    private static string Answer(string text) => JsonSerializer.Serialize(new
    {
        done = true,
        done_reason = "stop",
        message = new { role = "assistant", content = text },
    });

    private sealed class Fixture : IDisposable
    {
        internal Fixture(bool streaming, params string[] replies) : this(streaming, default, replies) { }

        internal Fixture(bool streaming, TimeSpan atlasLookupTimeout, params string[] replies)
            : this(streaming, atlasLookupTimeout, replies, null) { }

        internal Fixture(bool streaming, string[] replies, string? taskContract, bool nativeAtlas = true)
            : this(streaming, default, replies, taskContract, nativeAtlas) { }

        private Fixture(bool streaming, TimeSpan atlasLookupTimeout, string[] replies, string? taskContract, bool nativeAtlas = true)
        {
            Handler = new Handler(streaming, replies);
            Streaming = streaming;
            Scheduler = new InferenceScheduler(new InferenceSchedulerOptions());
            var plan = TestPlan.Approved(taskContract: taskContract);
            var architecture = new ArchitectureBinding(ArchitectureReadinessStatus.Ready, plan.ArchitectureSha256, [],
            [
                new("technology-stack", 1, Sha256Hex.Of("a").Value, "s", "Static", "b", "t", "static-web"),
                new("architecture-style", 1, Sha256Hex.Of("b").Value, "m", "Modules", "b", "t", null),
            ]);
            var file = new EngineeringSourceFile("index.html", "Entry", "<!doctype html>", Sha256Hex.Of("<!doctype html>").Value, "t", "2026");
            var runId = HexId.New();
            var binding = new AgentWorkBinding(runId, plan.Outline.Tasks[0].Id, HexId.New());
            Request = new SoftwareEngineerRequest(plan.ProjectId, "qwen2.5-coder:14b", "Notes",
                "# Notes\n" + new string('s', 200), plan, architecture,
                plan.Outline.Tasks[0], [file], EngineeringRunState.ReferenceFor(runId, binding.WorkItemId),
                _ => throw new InvalidOperationException("Native path must not duplicate the legacy inspection receipt."),
                (attempt, category) =>
                {
                    Rejections.Add($"{attempt}:{category}");
                    return Task.CompletedTask;
                })
            {
                WorkBinding = binding,
            };
            Authority = new Authority([file], Leases, Scheduler);
            var activity = new Activity();
            var gate = new InferenceGate(Scheduler, Leases, activity, activity, TimeProvider.System,
                NullLogger<InferenceGate>.Instance);
            Qualification = new EngineerProtocolQualification(Request.Model, Digest, "0.99.0", streaming, nativeAtlas,
                EngineerProtocolQualification.CurrentContractRevision, Sha256Hex.Of("fixture only").Value);
            var admission = new EngineerProtocolAdmission(streaming, nativeAtlas, true, [Qualification],
                new AgentInvokerTests.DigestCatalog(), new FixtureVersion());
            Loop = new NativeEngineerLoop(new NativeEngineerRoundInvoker(gate, admission,
                Authority, new OllamaEngineerRoundTransport(Handler)), Authority, Inspector, Inspector,
                atlasLookupTimeout: atlasLookupTimeout);
        }

        internal bool Streaming { get; }
        internal Handler Handler { get; }
        internal InferenceScheduler Scheduler { get; }
        internal LeaseStore Leases { get; } = new();
        internal Authority Authority { get; }
        internal Inspector Inspector { get; } = new();
        internal SoftwareEngineerRequest Request { get; set; }
        internal List<string> Rejections { get; } = [];
        private NativeEngineerLoop Loop { get; }
        private EngineerProtocolQualification Qualification { get; }

        internal Task<EngineeringResult> RunAsync(string? digest = null, CancellationToken? cancellation = null) =>
            Loop.ImplementAsync(Request, Qualification with { ModelDigest = digest ?? Digest }, cancellation ?? Token);

        public void Dispose() => Handler.Dispose();
    }

    private sealed class Handler(bool streaming, IEnumerable<string> replies) : HttpMessageHandler
    {
        private readonly Queue<string> _replies = new(replies);
        internal List<string> Bodies { get; } = [];
        internal Action? BeforeReply { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            BeforeReply?.Invoke();
            await Task.Delay(1, cancellationToken);
            var reply = _replies.Dequeue();
            return new HttpResponseMessage(reply == Aborted ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
            {
                Content = new StringContent(reply, Encoding.UTF8, streaming ? "application/x-ndjson" : "application/json"),
            };
        }
    }

    private sealed class Authority(IReadOnlyList<EngineeringSourceFile> files, LeaseStore leases, InferenceScheduler scheduler)
        : INativeEngineerAuthority
    {
        internal bool DenyAdmission { get; set; }
        internal bool DenyCompletion { get; set; }
        internal List<NativeAtlasTurn> Admitted { get; } = [];
        internal List<NativeAtlasTurn> Completed { get; } = [];

        public Task RequireCurrentAsync(NativeEngineerScope scope, CancellationToken cancellation)
        {
            scope.Validate();
            cancellation.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<EngineeringSourceFile>> AdmitAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn,
            CancellationToken cancellation)
        {
            if (DenyAdmission)
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            Assert.Equal(0, scheduler.Snapshot().Active);
            var lease = Assert.Single(leases.Finished, pair => pair.Lease.Id == turn.LeaseId);
            Assert.Equal("OllamaNativeToolResponseAccepted", lease.Event.Kind);
            Assert.Equal(scope.ModelDigest, lease.Lease.ModelDigest);
            Assert.Null(lease.Lease.ResponseSha256);
            Assert.Equal(turn.CompletionPayload(scope), lease.Event.PayloadJson);
            Admitted.Add(turn);
            return Task.FromResult(files);
        }

        public Task CompleteAtlasAsync(NativeEngineerScope scope, NativeAtlasTurn turn, AtlasInspection inspection,
            CancellationToken cancellation)
        {
            if (DenyCompletion)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            Assert.Contains(turn, Admitted);
            Assert.Equal(turn.Operation, inspection.Name);
            Completed.Add(turn);
            return Task.CompletedTask;
        }
    }

    private sealed class FixtureVersion : ILocalOllamaVersion
    {
        public Task<string?> ReadAsync(CancellationToken cancellation) => Task.FromResult<string?>("0.99.0");
    }

    private sealed class Inspector : INativeAtlasInspector, IAtlasInspector
    {
        internal int Calls { get; private set; }
        internal bool Oversize { get; set; }
        internal int SlowMs { get; set; }
        internal Action<CancellationToken>? OnInspect { get; set; }
        public int MaximumPerTask => 2;
        public bool IsRequest(string text) => throw new InvalidOperationException("Native-only fixture.");
        public AtlasInspectionReply? TryInspect(string text, string planSha256, IReadOnlyList<EngineeringSourceFile> files) =>
            throw new InvalidOperationException("Native-only fixture.");

        public AtlasInspectionReply Inspect(string operation, string argument, string planSha256,
            IReadOnlyList<EngineeringSourceFile> files, CancellationToken cancellation)
        {
            OnInspect?.Invoke(cancellation);
            if (SlowMs > 0)
                Thread.Sleep(SlowMs);
            Calls++;
            Assert.Single(files);
            return new AtlasInspectionReply(new AtlasInspection(operation, Sha256Hex.Of("source").Value, 0),
                Oversize ? new string('x', 16 * 1024 + 1) : "{\"resultCount\":0}");
        }
    }

    private sealed class LeaseStore : IInferenceLeaseStore
    {
        internal List<(InferenceLease Lease, ActivityEvent Event)> Finished { get; } = [];

        public Task StartAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation) => Task.CompletedTask;

        public Task<bool> FinishAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation)
        {
            Finished.Add((lease, activity));
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<InferenceLease>> ListAsync(ProjectId projectId, int limit, CancellationToken cancellation) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<InferenceLease>> InterruptActiveAsync(DateTimeOffset now, CancellationToken cancellation) =>
            throw new NotSupportedException();
    }

    private sealed class Activity : IActivityWriter, IActivityNotifier
    {
        public Task AppendAsync(ActivityEvent activity, CancellationToken cancellation) => Task.CompletedTask;
        public Task NotifyAsync(ProjectId projectId, CancellationToken cancellation) => Task.CompletedTask;
    }
}
