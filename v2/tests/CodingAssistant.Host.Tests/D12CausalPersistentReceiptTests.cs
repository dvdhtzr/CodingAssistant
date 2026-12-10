using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed record D12CausalLeaseBaseline(string Project, string LeaseSha256, string[] LeaseIds);

    // Read-only owner-host adapter. It never creates a lease, changes a row,
    // calls a provider or grants source/repair/execution authority.
    private sealed class D12CausalLeaseReader(IDbContextFactory<AppDbContext> contexts, D12CausalLeaseBaseline baseline)
    {
        private static InferenceLease[] ProjectLeases(AppDbContext db, ProjectId project) =>
            db.InferenceLeases.AsNoTracking().Where(l => l.ProjectId == project).ToArray()
                .OrderBy(l => l.Id, StringComparer.Ordinal).ToArray();

        internal static D12CausalLeaseBaseline Capture(IDbContextFactory<AppDbContext> contexts, ProjectId project)
        {
            using var db = contexts.CreateDbContext();
            var leases = ProjectLeases(db, project);
            if (leases.Any(l => l.State == InferenceLeaseState.Active))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            return new(project.Value, CanonicalJson.Hash(leases).Value, leases.Select(l => l.Id).ToArray());
        }

        private void RequireBaseline(AppDbContext db)
        {
            var historical = ProjectLeases(db, ProjectId.Parse(baseline.Project))
                .Where(l => baseline.LeaseIds.Contains(l.Id, StringComparer.Ordinal)).ToArray();
            if (!historical.Select(l => l.Id).SequenceEqual(baseline.LeaseIds) ||
                CanonicalJson.Hash(historical).Value != baseline.LeaseSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        internal void RequireBaseline(D12CausalCommissionBinding binding)
        {
            RequireBaseline(binding.Project, binding.BaselineLeaseSha256);
        }

        internal void RequireBaseline(string project, string leaseSha256)
        {
            if (project != baseline.Project || leaseSha256 != baseline.LeaseSha256)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            using var db = contexts.CreateDbContext();
            RequireBaseline(db);
        }

        internal void RequireUnusedReference(D12CausalCommissionBinding binding, string reference)
        {
            RequireBaseline(binding);
            using var db = contexts.CreateDbContext();
            var project = ProjectId.Parse(binding.Project);
            if (db.InferenceLeases.Any(l => l.ProjectId == project && l.ReferenceId == reference))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }
        }

        internal void RequireCohortReferences(IReadOnlyCollection<string> expectedReferences)
        {
            using var db = contexts.CreateDbContext();
            RequireBaseline(db);
            var added = ProjectLeases(db, ProjectId.Parse(baseline.Project))
                .Where(l => !baseline.LeaseIds.Contains(l.Id, StringComparer.Ordinal)).ToArray();
            if (added.Length != expectedReferences.Count ||
                added.Any(l => l.State != InferenceLeaseState.ResponseAccepted) ||
                !added.Select(l => l.ReferenceId).ToHashSet(StringComparer.Ordinal).SetEquals(expectedReferences))
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }
        }

        internal InferenceLease Read(string id) => ReadForPrefix(id, "d12.3-causal:");

        internal InferenceLease ReadAdaptive(string id) => ReadForPrefix(id, "d12.4-adaptive:");

        private InferenceLease ReadForPrefix(string id, string prefix)
        {
            using var db = contexts.CreateDbContext();
            using var transaction = db.Database.BeginTransaction();
            RequireBaseline(db);
            var lease = db.InferenceLeases.AsNoTracking().SingleOrDefault(l => l.Id == id);
            if (lease is null || lease.ProjectId.Value != baseline.Project ||
                baseline.LeaseIds.Contains(id, StringComparer.Ordinal) ||
                !lease.ReferenceId.StartsWith(prefix, StringComparison.Ordinal) ||
                lease.State != InferenceLeaseState.ResponseAccepted ||
                db.InferenceLeases.Count(l => l.ProjectId == lease.ProjectId && l.ReferenceId == lease.ReferenceId) != 1)
            {
                throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
            }

            var events = db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == lease.ProjectId &&
                e.ReferenceType == "OllamaRequest" && e.ReferenceId == id).ToArray();
            var actor = ActivityActors.From(lease.Role);
            if (events.Length != 2 || events.Any(e => e.Origin != ActivityOrigin.HostObservation ||
                    e.Actor != actor || e.SourceSha256 != lease.SourceSha256 || e.Model != lease.Model) ||
                events.Count(e => e.Kind == "OllamaRequestStarted") != 1 ||
                events.Count(e => e.Kind == "OllamaResponseAccepted") != 1 ||
                events.Single(e => e.Kind == "OllamaRequestStarted").Sequence >=
                    events.Single(e => e.Kind == "OllamaResponseAccepted").Sequence)
            {
                throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
            }

            transaction.Commit();
            return lease;
        }
    }

    [Fact]
    public async Task D12_3_causal_persistent_receipt_controls()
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
        var directory = Path.Combine(Path.GetTempPath(), "ca-d12-db-" + HexId.New());
        var ledger = new BoundedCommissionLedger(Path.Combine(directory, "commission"));
        var database = Path.Combine(directory, "host");
        const string model = "fixture:latest";
        const string incomplete = """{"decision":"Unresolved","selectedIds":[],"consideredCounterevidenceIds":[]}""";

        try
        {
            D12CausalLeaseBaseline baseline;
            D12CausalCommissionBinding binding;
            string historicalId;
            string acceptedId;
            using (var fixture = TestHost.Open(database, retainDataDirectory: true, qualificationServices: services =>
            {
                services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
            }))
            {
                var project = (await fixture.SeedProjectAsync()).Id;
                var contexts = fixture.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                var store = fixture.Services.GetRequiredService<IInferenceLeaseStore>();
                async Task<AcceptedAgentReply> Persist(string reference, string raw, bool withEvents = true)
                {
                    var now = DateTimeOffset.UtcNow;
                    var lease = InferenceLease.Start(project, AgentRole.LeadSoftwareEngineer, reference, hash, model, now);
                    var response = Sha256Hex.Of(raw).Value;
                    ActivityEvent Event(string kind) => ActivityEvent.Create(project, kind, DateTimeOffset.UtcNow,
                        new ActivityDetails(ActivityActor.LeadSoftwareEngineer, ReferenceType: "OllamaRequest",
                            ReferenceId: lease.Id, SourceSha256: hash, Model: model));
                    if (withEvents)
                    {
                        await store.StartAsync(lease, Event("OllamaRequestStarted"), Token);
                    }

                    lease.Observe(new ResponseObservation(hash, hash, response));
                    lease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
                    if (withEvents)
                    {
                        Assert.True(await store.FinishAsync(lease, Event("OllamaResponseAccepted"), Token));
                    }
                    else
                    {
                        await using var db = await contexts.CreateDbContextAsync(Token);
                        db.InferenceLeases.Add(lease);
                        await db.SaveChangesAsync(Token);
                    }

                    return new(raw, lease.Id, hash, response);
                }

                var historical = await Persist("historical-fixture", "historical");
                historicalId = historical.LeaseId;
                baseline = D12CausalLeaseReader.Capture(contexts, project);
                binding = new(hash, initial.ContextSha256, initial.CatalogSha256, initial.AssertionProjectionSha256,
                    "workflow:1", project.Value, hash, model, hash,
                    CanonicalJson.Hash(CausalInvestigationProtocol.ResponseSchema).Value, baseline.LeaseSha256);
                var reader = new D12CausalLeaseReader(contexts, baseline);
                var gate = new D12CausalCommission(binding, context, assertions, ledger);
                gate.Claim(binding.Confirmation());
                Assert.Throws<DomainException>(() => reader.Read(historicalId));
                Assert.Throws<DomainException>(() => reader.Read(HexId.New()));
                var noEvents = await Persist("d12.3-causal:missing-events", incomplete, withEvents: false);
                Assert.Throws<DomainException>(() => reader.Read(noEvents.LeaseId));
                var first = gate.AdmitPersistent(reader);
                var reply = await Persist(first.ReferenceId, incomplete);
                acceptedId = reply.LeaseId;
                gate.RecordPersistent(1, first, reply, reader);
                Assert.Equal("CorrectionRequired", gate.ReadPersistent(reader).Status);
                var next = Assert.IsType<CausalInvestigationAssignment>(gate.ReadPersistent(reader).NextAssignment);
                var second = gate.AdmitPersistent(reader);
                var complete = JsonSerializer.Serialize(new
                {
                    decision = "ReviewCandidates",
                    selectedIds = next.CandidateIds,
                    consideredCounterevidenceIds = next.CounterevidenceIds,
                });
                gate.RecordPersistent(2, second, await Persist(second.ReferenceId, complete), reader);
                Assert.Equal("AwaitingIndependentSemanticReview", gate.ReadPersistent(reader).Status);

                var duplicate = await Persist("d12.3-causal:duplicate", incomplete);
                _ = await Persist("d12.3-causal:duplicate", incomplete);
                Assert.Throws<DomainException>(() => reader.Read(duplicate.LeaseId));
            }

            using (var reopened = TestHost.Open(database, retainDataDirectory: true, qualificationServices: services =>
            {
                services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
            }))
            {
                var contexts = reopened.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                var reader = new D12CausalLeaseReader(contexts, baseline);
                var gate = new D12CausalCommission(binding, context, assertions, ledger);
                var read = gate.ReadPersistent(reader);
                Assert.Equal("AwaitingIndependentSemanticReview", read.Status);
                Assert.Equal(2, read.Rounds.Count);
                Assert.False(read.SemanticSufficiencyEstablished);
                Assert.False(read.RepairAuthorized);
                Assert.False(read.ExecutionEnabled);
                Assert.Throws<DomainException>(() => gate.AdmitPersistent(reader));
                await using var db = await contexts.CreateDbContextAsync(Token);
                var acceptedEvent = await db.ActivityEvents.SingleAsync(e => e.ReferenceId == acceptedId &&
                    e.Kind == "OllamaResponseAccepted", Token);
                db.ActivityEvents.Remove(acceptedEvent);
                await db.SaveChangesAsync(Token);
                Assert.Throws<DomainException>(() => gate.ReadPersistent(reader));
                await db.InferenceLeases.Where(l => l.Id == historicalId).ExecuteUpdateAsync(setters =>
                    setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("changed").Value), Token);
                Assert.Throws<DomainException>(() => reader.RequireBaseline(binding));
            }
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
