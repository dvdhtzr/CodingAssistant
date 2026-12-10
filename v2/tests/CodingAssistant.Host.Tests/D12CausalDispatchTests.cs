using System.Net;
using System.Text;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed class CausalFixtureTransport(Func<int, string> answer) : HttpMessageHandler
    {
        internal List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(new Uri("http://127.0.0.1:11434/api/chat"), request.RequestUri);
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    done = true,
                    done_reason = "stop",
                    message = new { content = answer(Bodies.Count) },
                }), Encoding.UTF8, "application/json"),
            };
        }
    }

    private sealed class CausalFixtureFactory(CausalFixtureTransport transport) : IChatClientFactory
    {
        public Microsoft.Extensions.AI.IChatClient Create(string model, AgentPurpose purpose)
        {
            Assert.Equal(AgentPurpose.CausalEvidenceSelection, purpose);
            return new OllamaChatClient(model, purpose, NullLogger<OllamaChatClient>.Instance, transport);
        }
    }

    [Fact]
    public async Task D12_3_causal_receipt_bound_dispatch_controls()
    {
        const string source = """
            let stage = '';
            function route(value) {
                if (value === 'Finish') {
                    finish();
                    return;
                }
            }
            function finish() {
                if (stage === '') {
                    return;
                }
            }
            """;
        var hash = Sha256Hex.Of(source).Value;
        var context = new InvestigationEvidenceContext(hash,
            [new("workflow:1", "workflow", "Failed", "Finish.")], [new("main.js", hash, source)]);
        var assertions = new BehavioralAssertionProjection("fixture", Sha256Hex.Of("fixture evaluator").Value,
            [new("workflow", 1, 5, [new(new("ClickExactButton", "p", "Finish"), 2)], [])]);
        var initial = CausalInvestigationReadbackService.Review(context, assertions, "workflow:1", []);
        var prompt = CausalInvestigationPrompt.Build(context, assertions, "workflow:1", []);
        var directory = Path.Combine(Path.GetTempPath(), "ca-d12-dispatch-" + HexId.New());
        const string model = "fixture:latest";
        const string incomplete = """{"decision":"Unresolved","selectedIds":[],"consideredCounterevidenceIds":[]}""";
        var assignment = Assert.IsType<CausalInvestigationAssignment>(initial.NextAssignment);
        var complete = JsonSerializer.Serialize(new
        {
            decision = "ReviewCandidates",
            selectedIds = assignment.CandidateIds,
            consideredCounterevidenceIds = assignment.CounterevidenceIds,
        });
        using var transport = new CausalFixtureTransport(round => round == 1 ? incomplete : complete);
        var clients = new CausalFixtureFactory(transport);
        var catalog = new FixedCatalog([model]);
        var digest = Assert.IsType<string>(await catalog.DigestAsync(model, Token));
        try
        {
            using var fixture = TestHost.Open(Path.Combine(directory, "host"), retainDataDirectory: true,
                qualificationServices: services => services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory()));
            var project = (await fixture.SeedProjectAsync()).Id;
            var contexts = fixture.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var inference = fixture.Services.GetRequiredService<InferenceGate>();
            var baseline = D12CausalLeaseReader.Capture(contexts, project);
            var binding = new D12CausalCommissionBinding(hash, initial.ContextSha256, initial.CatalogSha256,
                initial.AssertionProjectionSha256, "workflow:1", project.Value, hash, model, digest,
                prompt.SchemaSha256, baseline.LeaseSha256);
            var reader = new D12CausalLeaseReader(contexts, baseline);
            var ledger = new BoundedCommissionLedger(Path.Combine(directory, "commission"));
            var gate = new D12CausalCommission(binding, context, assertions, ledger);
            var current = true;
            Task Current(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (!current)
                {
                    throw new DomainException(ErrorCode.SourceChanged);
                }

                return Task.CompletedTask;
            }

            Task<CausalInvestigationReadback> Dispatch(D12CausalCommission commission, string expected) =>
                commission.DispatchPersistentAsync(reader, inference, clients, catalog, expected, Current, Token);

            await Assert.ThrowsAsync<DomainException>(() => Dispatch(gate, prompt.Digest()));
            Assert.Empty(transport.Bodies);
            gate.Claim(binding.Confirmation());
            await Assert.ThrowsAsync<DomainException>(() => Dispatch(gate, hash));
            current = false;
            await Assert.ThrowsAsync<DomainException>(() => Dispatch(gate, prompt.Digest()));
            current = true;
            Assert.Empty(transport.Bodies);
            var first = await Dispatch(gate, prompt.Digest());
            Assert.Equal("CorrectionRequired", first.Status);
            var firstRound = Assert.Single(first.Rounds);
            var correction = CausalInvestigationPrompt.Build(context, assertions, "workflow:1",
                [new(firstRound.AssignmentSha256, firstRound.ReceiptSha256, firstRound.ResponseSha256, incomplete)]);
            var second = await Dispatch(gate, prompt.Digest());
            Assert.Equal("AwaitingIndependentSemanticReview", second.Status);
            Assert.Equal(2, transport.Bodies.Count);
            foreach (var (body, expected) in transport.Bodies.Zip(new[] { prompt, correction }))
            {
                using var wire = JsonDocument.Parse(body);
                var root = wire.RootElement;
                Assert.Equal(expected.SchemaSha256, CanonicalJson.Hash(root.GetProperty("format")).Value);
                var messages = root.GetProperty("messages").EnumerateArray().ToArray();
                Assert.Equal(expected.Messages.Count + 1, messages.Length);
                Assert.Equal("system", messages[0].GetProperty("role").GetString());
                Assert.Equal(expected.SystemInstructions, messages[0].GetProperty("content").GetString());
                Assert.Equal(expected.Messages.Select(m => m.Text), messages.Skip(1).Select(m => m.GetProperty("content").GetString()!));
            }

            Assert.False(second.SemanticSufficiencyEstablished);
            Assert.False(second.ExecutionEnabled);
            Assert.False(second.RepairAuthorized);
            await Assert.ThrowsAsync<DomainException>(() => Dispatch(gate, prompt.Digest()));
            var reopened = new D12CausalCommission(binding, context, assertions, ledger);
            Assert.Equal(second.Digest(), reopened.ReadPersistent(reader).Digest());
            await Assert.ThrowsAsync<DomainException>(() => Dispatch(reopened, prompt.Digest()));
            Assert.Equal(2, transport.Bodies.Count);
            await using var db = await contexts.CreateDbContextAsync(Token);
            Assert.Equal(baseline.LeaseIds.Length + 2, await db.InferenceLeases.CountAsync(l => l.ProjectId == project, Token));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
