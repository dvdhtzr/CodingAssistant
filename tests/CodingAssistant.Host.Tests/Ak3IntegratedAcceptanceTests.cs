using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.KnowledgeWorkflows;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Capabilities;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed class Ak3IntegratedAcceptanceTests
{
    [Fact]
    public Task Actual_local_six_role_knowledge_and_mcp_acceptance() => RunActualAsync(false);

    [Fact]
    public Task Actual_local_ao4_six_role_observation() => RunActualAsync(true);

    // The original AK3 fixture and its assertions remain binding. AO4 adds observations
    // to the same workflow under a distinct opt-in and evidence report.
    private static async Task RunActualAsync(bool ao4)
    {
        var environmentPrefix = ao4 ? "CA_AO4_" : "CA_AK3_";
        if (Environment.GetEnvironmentVariable(environmentPrefix + "LIVE") != "1")
        {
            Assert.Skip("Explicit owner-local qualification only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(environmentPrefix + key["CA_AK3_".Length..]) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing qualification input: " + key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(90));
        var token = timeout.Token;
        var defaults = new ModelDefaults
        {
            Interview = Required("CA_AK3_PLANNER"),
            Coder = Required("CA_AK3_CODER"),
            Reviewer = Required("CA_AK3_REVIEWER"),
            Qa = Required("CA_AK3_QA"),
        };
        var embedding = Required("CA_AK3_EMBED_MODEL");
        var pins = new Dictionary<string, string>(StringComparer.Ordinal);
        var catalog = new OllamaModelCatalog();
        foreach (var (model, key) in new[]
        {
            (defaults.Interview, "CA_AK3_PLANNER_DIGEST"), (defaults.Coder, "CA_AK3_CODER_DIGEST"),
            (defaults.Reviewer, "CA_AK3_REVIEWER_DIGEST"), (defaults.Qa, "CA_AK3_QA_DIGEST"),
            (embedding, "CA_AK3_EMBED_DIGEST"),
        })
        {
            var digest = Required(key);
            Assert.True(Sha256Hex.IsValid(digest));
            Assert.Equal(digest, await catalog.DigestAsync(model, token));
            pins[model] = digest;
        }

        var serverVersion = Required("CA_AK3_OLLAMA_VERSION");
        Assert.Equal(serverVersion, await catalog.ReadAsync(token));
        void Register(IServiceCollection services)
        {
            services.AddSingleton(defaults);
            services.AddSingleton<IModelCatalog>(catalog);
            services.AddSingleton<IChatClientFactory>(provider =>
                new OllamaChatClientFactory(provider.GetRequiredService<ILoggerFactory>()));
        }

        var fact = "journal-" + HexId.New()[..12];
        await using var fixture = McpFixtureServer.Create(0, fact);
        await fixture.StartAsync(token);
        var port = new Uri(fixture.Urls.Single()).Port;
        var directory = Path.Combine(Path.GetTempPath(), "ca-ak3-" + HexId.New());
        try
        {
            ProjectId id;
            string runId;
            string sourceHash;
            string[] historical;
            object mcp;
            string[] roles;
            JsonElement receiptEvidence;
            JsonElement? observationEvidence = null;
            string[] observationHistory = [];
            var canary = "ORCHID-" + HexId.New()[..8];
            var reference = "For this offline static web fixture use HTML only with no dependencies. The exact visible page heading must be " +
                canary + ". Include that literal heading in the requirements, implementation and independent checks.";
            using (var host = TestHost.Open(directory, true, Register, knowledgeEnabled: true, mcpFixturePort: port,
                roleObservationEnabled: ao4))
            {
                var project = await host.SeedProjectAsync("AK3 offline heading fixture",
                    "Build one offline static HTML page with an accessible heading. Use the approved reference for the exact heading. No scripts or external resources. No execution.");
                id = project.Id;
                // Existing AK2 protocol and negative controls run on this same disposable project before any work leases.
                mcp = await McpFixtureEndpointTests.ExerciseAsync(host, fact, defaults.Coder, token, project);
                using var client = host.CreateAuthenticatedClient();
                client.Timeout = TimeSpan.FromMinutes(30);
                var root = "/api/projects/" + id;
                var knowledge = root + "/knowledge/";
                async Task<JsonElement> Post(string path, object body)
                {
                    using var response = await client.PostAsJsonAsync(path, body, token);
                    Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
                    return await response.Content.ReadFromJsonAsync<JsonElement>(token);
                }

                var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                // Deterministic owner interview setup; the canonical specification itself is generated by actual PO inference.
                var now = DateTimeOffset.UtcNow;
                var interview = new Interview(id, null, [], []);
                interview.CommitTurn(0, null, defaults.Interview, new InterviewReply("What is the required page?", false), now);
                interview.CommitTurn(1, "An offline HTML page with an accessible heading from the approved reference.", defaults.Interview,
                    new InterviewReply("Ready to draft.", true), now);
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    db.AddRange(interview.Added);
                    await db.SaveChangesAsync(token);
                }

                var today = DateOnly.FromDateTime(now.UtcDateTime);
                var provenance = new KnowledgeProvenance(KnowledgeOrigin.ProjectReference, KnowledgeClaim.Reference,
                    "owner-curated acceptance fixture", Sha256Hex.Of(reference).Value, "fixture", today, today.AddDays(1),
                    "Reference context only; no execution authority.", Enum.GetValues<KnowledgePurpose>(), []);
                var draft = new KnowledgeSourceDraft(id, HexId.New(), 0, null, "Heading reference", reference,
                    embedding, pins[embedding], provenance);
                var sources = host.Services.GetRequiredService<IKnowledgeSourceStore>();
                var summary = await sources.ApproveAsync(draft, KnowledgeSourceApproval.Preview(draft).Confirmation, token);
                var source = await sources.RequireCurrentAsync(id, summary.SourceId, summary.Version, summary.ApprovalSha256, token);
                var indexId = HexId.New();
                await host.Services.GetRequiredService<KnowledgeIndexService>().IndexAsync(new KnowledgeIndexRequest(id,
                    source.SourceId, source.Version, source.ApprovalSha256, indexId, KnowledgeIndexProtocol.Confirmation(source, indexId)), token);
                KnowledgeSourceSelection[] selections = [new(source.SourceId, source.Version, source.ApprovalSha256)];
                const string query = "Offline HTML page exact accessible visible heading reference";
                var requirements = new KnowledgeRequirementsRequest(3, defaults.Interview, query, selections, null);
                var reqPreview = await Post(knowledge + "requirements/preview", requirements);
                var reqPhrase = reqPreview.GetProperty("search").GetProperty("confirmation").GetString();
                var denied = await client.PostAsJsonAsync(knowledge + "requirements/draft", requirements, token);
                Assert.False(denied.IsSuccessStatusCode);
                var spec = (await Post(knowledge + "requirements/draft", requirements with { Confirmation = reqPhrase }))
                    .GetProperty("specification");
                Assert.Equal("Draft", spec.GetProperty("status").GetString());
                Assert.Contains(canary, spec.GetProperty("content").GetString()!, StringComparison.Ordinal);
                var specVersion = spec.GetProperty("version").GetInt32();
                var specHash = spec.GetProperty("sha256").GetString()!;
                await Post(root + "/interview/approval", new { version = specVersion, sha256 = specHash });
                foreach (var topic in new[] { "technology-stack", "architecture-style" })
                {
                    var architecture = new KnowledgeArchitectureRequest(specVersion, specHash, topic, 0, query, selections, null);
                    var preview = await Post(knowledge + "architecture/preview", architecture);
                    var proposal = await Post(knowledge + "architecture/recommend",
                        architecture with { Confirmation = preview.GetProperty("confirmation").GetString() });
                    Assert.Equal("Proposed", proposal.GetProperty("status").GetString());
                    var hash = proposal.GetProperty("proposalSha256").GetString()!;
                    var optionId = SelectArchitectureOption(proposal, topic);
                    Assert.True(optionId is not null, $"No eligible owner choice for {topic}: {proposal.GetProperty("options")}");
                    await Post(root + "/architecture-decisions/" + topic + "/review", new
                    {
                        schemaVersion = 1,
                        expectedRevision = proposal.GetProperty("revision").GetInt32(),
                        proposalSha256 = hash,
                        action = "Approve",
                        selectedOptionId = optionId,
                        confirmation = "APPROVE " + hash,
                    });
                }

                var readiness = await client.GetFromJsonAsync<JsonElement>(root + "/architecture-readiness", token);
                Assert.True(readiness.GetProperty("readyForSourceGeneration").GetBoolean());
                var stack = Assert.Single(readiness.GetProperty("approvedChoices").EnumerateArray(),
                    choice => choice.GetProperty("topic").GetString() == "technology-stack");
                Assert.Equal("static-web", stack.GetProperty("runtimeProfileId").GetString());
                var planRequest = new KnowledgePlanRequest(specVersion, specHash,
                    readiness.GetProperty("architectureSha256").GetString()!, 0, query, selections, null);
                var planPreview = await Post(knowledge + "plan/preview", planRequest);
                var plan = await Post(knowledge + "plan/generate",
                    planRequest with { Confirmation = planPreview.GetProperty("search").GetProperty("confirmation").GetString() });
                Assert.Equal("Proposed", plan.GetProperty("status").GetString());
                var planHash = plan.GetProperty("planSha256").GetString()!;
                var revision = plan.GetProperty("revision").GetInt32();
                await Post(root + "/implementation-plan/approve", new
                {
                    schemaVersion = 1,
                    expectedRevision = revision,
                    planSha256 = planHash,
                    confirmation = "APPROVE " + planHash,
                });
                KnowledgeJobSelection Select() => new(HexId.New(), query, selections, null);
                var engineering = new KnowledgeEngineeringRequest(revision, planHash, Select());
                var engineeringPreview = await Post(knowledge + "engineering/preview", engineering);
                engineering = engineering with
                {
                    Knowledge = engineering.Knowledge with
                    {
                        Confirmation = engineeringPreview.GetProperty("confirmation").GetString(),
                    }
                };
                var started = await Post(knowledge + "engineering/start", engineering);
                runId = started.GetProperty("run").GetProperty("id").GetString()!;
                var store = host.Services.GetRequiredService<IEngineeringStore>();
                var jobs = host.Services.GetRequiredService<JobRunner>();
                var run = await store.LoadAsync(id, runId, token);
                Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(run.Run.JobId!.Value, token)).State);
                run = await store.LoadAsync(id, runId, token);
                Assert.Equal("Generated", run.Run.Status.ToString());
                Assert.Contains(run.Sources, f => f.Path == "index.html" && f.Content.Contains(canary, StringComparison.Ordinal));
                sourceHash = run.SourceFingerprint();
                Assert.False((await client.PostAsJsonAsync(knowledge + "engineering/start", engineering, token)).IsSuccessStatusCode);
                foreach (var (prefix, kind) in new[] { ("lead-review", "review.lead"), ("qa-review", "review.qa") })
                {
                    var review = new KnowledgeReviewRequest(runId, sourceHash, Select());
                    var preview = await Post(knowledge + prefix + "/preview", review);
                    review = review with { Knowledge = review.Knowledge with { Confirmation = preview.GetProperty("confirmation").GetString() } };
                    await Post(knowledge + prefix + "/start", review);
                    await using var db = await contexts.CreateDbContextAsync(token);
                    var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.ProjectId == id && j.Kind == kind, token);
                    Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(job.Id, token)).State);
                    var saved = await db.LeadReviews.AsNoTracking().SingleAsync(r => r.Id == job.Id, token);
                    Assert.Equal("Reviewed", saved.State.ToString());
                    Assert.Equal(sourceHash, saved.SourceSha256);
                }

                await sources.RevokeAsync(id, source.SourceId, source.Version, source.ApprovalSha256,
                    KnowledgeSourceApproval.RevocationConfirmation(id, source.SourceId, source.Version, source.ApprovalSha256), token);
                var stale = new KnowledgeReviewRequest(runId, sourceHash, Select());
                Assert.False((await client.PostAsJsonAsync(knowledge + "lead-review/preview", stale, token)).IsSuccessStatusCode);
                var status = await client.GetFromJsonAsync<JsonElement>("/api/status", token);
                Assert.False(status.GetProperty("executionEnabled").GetBoolean());
                await using (var db = await contexts.CreateDbContextAsync(token))
                {
                    var events = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == id &&
                        (e.Kind == "RoleKnowledgeContextUsed" || e.Kind == "KnowledgeArchitectureContextUsed")).OrderBy(e => e.Sequence).ToListAsync(token);
                    roles = events.Select(e => e.Actor.ToString()).Distinct().Order(StringComparer.Ordinal).ToArray();
                    Assert.Equal(Enum.GetNames<AgentRole>().Order(StringComparer.Ordinal), roles);
                    var leases = await db.InferenceLeases.AsNoTracking().Where(l => l.ProjectId == id &&
                        l.State == InferenceLeaseState.ResponseAccepted).ToListAsync(token);
                    foreach (var role in Enum.GetValues<AgentRole>())
                    {
                        var model = role switch
                        {
                            AgentRole.SoftwareEngineer => defaults.Coder,
                            AgentRole.LeadSoftwareEngineer => defaults.Reviewer,
                            AgentRole.QaEngineer => defaults.Qa,
                            _ => defaults.Interview,
                        };
                        Assert.Contains(leases, l => l.Role == role && l.Model == model && l.ModelDigest == pins[model] &&
                            Sha256Hex.IsValid(l.ResponseSha256) && !l.ReferenceId.StartsWith("mcp:", StringComparison.Ordinal));
                    }

                    Assert.Contains(leases, l => l.Model == embedding && l.ModelDigest == pins[embedding]);
                    foreach (var entry in events)
                    {
                        using var payload = JsonDocument.Parse(entry.PayloadJson);
                        var data = payload.RootElement;
                        var receipt = Assert.Single(leases, l => l.Id == data.GetProperty("LeaseId").GetString());
                        Assert.Equal(entry.Actor.ToString(), receipt.Role.ToString());
                        Assert.Equal(entry.Model, receipt.Model);
                        Assert.Equal(data.GetProperty("ModelDigest").GetString(), receipt.ModelDigest);
                        Assert.Equal(data.GetProperty("ResponseSha256").GetString(), receipt.ResponseSha256);
                        var queryReceipt = Assert.Single(leases, l => l.Id == data.GetProperty("QueryLeaseId").GetString());
                        Assert.Equal(embedding, queryReceipt.Model);
                        Assert.Equal(pins[embedding], queryReceipt.ModelDigest);
                    }

                    if (ao4)
                    {
                        var observations = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == id &&
                            e.Kind == "ObservatoryInvocationObserved").OrderBy(e => e.Sequence).ToListAsync(token);
                        Assert.NotEmpty(observations);
                        Assert.All(observations, row =>
                        {
                            Assert.Equal(ActivityOrigin.HostObservation, row.Origin);
                            Assert.DoesNotContain(canary, row.PayloadJson, StringComparison.Ordinal);
                            Assert.DoesNotContain(reference, row.PayloadJson, StringComparison.Ordinal);
                        });
                        foreach (var entry in events)
                        {
                            using var payload = JsonDocument.Parse(entry.PayloadJson);
                            var leaseId = payload.RootElement.GetProperty("LeaseId").GetString();
                            var receipt = Assert.Single(leases, l => l.Id == leaseId);
                            var linked = Assert.Single(observations, row =>
                            {
                                using var doc = JsonDocument.Parse(row.PayloadJson);
                                return doc.RootElement.GetProperty("stage").GetString() == "LeaseLinked" &&
                                    doc.RootElement.GetProperty("leaseId").GetString() == leaseId;
                            });
                            Assert.Equal(entry.Actor, linked.Actor);
                            Assert.Equal(receipt.Model, linked.Model);
                            Assert.Equal(pins[receipt.Model], receipt.ModelDigest);
                            Assert.Equal(receipt.SourceSha256, linked.SourceSha256);
                            using var link = JsonDocument.Parse(linked.PayloadJson);
                            var identity = link.RootElement.GetProperty("operation");
                            Assert.NotEqual("Unclassified", identity.GetProperty("id").GetString());
                            Assert.Equal(Sha256Hex.Of(receipt.ReferenceId).Value, identity.GetProperty("referenceSha256").GetString());
                            var provider = Assert.Single(observations, row =>
                            {
                                using var doc = JsonDocument.Parse(row.PayloadJson);
                                return row.ReferenceId == linked.ReferenceId &&
                                    doc.RootElement.GetProperty("stage").GetString() == "ProviderObserved" &&
                                    doc.RootElement.GetProperty("leaseId").GetString() == leaseId;
                            });
                            Assert.Equal(entry.Actor, provider.Actor);
                            Assert.Equal(entry.Model, provider.Model);
                            using var wire = JsonDocument.Parse(provider.PayloadJson);
                            Assert.Equal("AnswerReturned", wire.RootElement.GetProperty("provider").GetProperty("outcome").GetString());
                            var stage = identity.GetProperty("path").GetString() == "DirectRound" ? "TransportReturned" : "CandidateAccepted";
                            var round = link.RootElement.GetProperty("round").GetInt32();
                            Assert.Single(observations, row =>
                            {
                                using var doc = JsonDocument.Parse(row.PayloadJson);
                                return row.ReferenceId == linked.ReferenceId &&
                                    doc.RootElement.GetProperty("stage").GetString() == stage &&
                                    doc.RootElement.GetProperty("round").GetInt32() == round;
                            });
                        }

                        // The two bounded MCP calls have direct transport observations; their
                        // existing authoritative fixture receipts separately establish acceptance.
                        var mcpEvidence = JsonSerializer.SerializeToElement(mcp);
                        foreach (var (property, operation) in new[]
                        {
                            ("SelectionLeaseId", "McpFixtureSelection"),
                            ("ContinuationLeaseId", "McpFixtureContinuation"),
                        })
                        {
                            var leaseId = mcpEvidence.GetProperty(property).GetString();
                            var receipt = Assert.Single(leases, l => l.Id == leaseId);
                            Assert.Equal(AgentRole.SoftwareEngineer, receipt.Role);
                            var link = Assert.Single(observations, row =>
                            {
                                using var doc = JsonDocument.Parse(row.PayloadJson);
                                return doc.RootElement.GetProperty("stage").GetString() == "LeaseLinked" &&
                                    doc.RootElement.GetProperty("leaseId").GetString() == leaseId;
                            });
                            Assert.Equal(receipt.Model, link.Model);
                            Assert.Equal(receipt.SourceSha256, link.SourceSha256);
                            using var identity = JsonDocument.Parse(link.PayloadJson);
                            var label = identity.RootElement.GetProperty("operation");
                            Assert.Equal(operation, label.GetProperty("id").GetString());
                            Assert.Equal("DirectRound", label.GetProperty("path").GetString());
                            Assert.Equal(Sha256Hex.Of(receipt.ReferenceId).Value, label.GetProperty("referenceSha256").GetString());
                            Assert.Single(observations, row =>
                            {
                                using var doc = JsonDocument.Parse(row.PayloadJson);
                                return row.ReferenceId == link.ReferenceId &&
                                    doc.RootElement.GetProperty("stage").GetString() == "ProviderObserved" &&
                                    doc.RootElement.GetProperty("leaseId").GetString() == leaseId &&
                                    doc.RootElement.GetProperty("provider").GetProperty("outcome").GetString() == "AnswerReturned";
                            });
                            Assert.Single(observations, row =>
                            {
                                using var doc = JsonDocument.Parse(row.PayloadJson);
                                return row.ReferenceId == link.ReferenceId &&
                                    doc.RootElement.GetProperty("stage").GetString() == "TransportReturned";
                            });
                        }

                        foreach (var round in observations.Where(row => JsonSerializer.Deserialize<JsonElement>(row.PayloadJson)
                            .GetProperty("stage").GetString() == "RoundStarted"))
                        {
                            using var doc = JsonDocument.Parse(round.PayloadJson);
                            var payload = doc.RootElement;
                            var operation = payload.GetProperty("operation");
                            Assert.True(Sha256Hex.IsValid(operation.GetProperty("policySha256").GetString()));
                            if (operation.GetProperty("id").GetString() != "SoftwareEngineerImplementation")
                            {
                                Assert.Equal(payload.GetProperty("hostMessageCount").GetInt32(),
                                    payload.GetProperty("roleContext").GetArrayLength());
                            }
                        }

                        Assert.All(observations, row => Assert.DoesNotContain(fact, row.PayloadJson, StringComparison.Ordinal));
                        Assert.Empty(await db.ObservatoryCaptures.ToListAsync(token));
                        observationHistory = observations.Select(e => e.PayloadJson).ToArray();
                        observationEvidence = JsonSerializer.SerializeToElement(observations.Select(e => new
                        {
                            e.Sequence,
                            actor = e.Actor.ToString(),
                            e.ReferenceId,
                            e.Model,
                            e.SourceSha256,
                            payload = JsonSerializer.Deserialize<JsonElement>(e.PayloadJson),
                        }));
                    }

                    receiptEvidence = JsonSerializer.SerializeToElement(events.Select(e => new
                    {
                        e.Sequence,
                        role = e.Actor.ToString(),
                        e.ReferenceType,
                        e.ReferenceId,
                        e.SourceSha256,
                        e.Model,
                        payloadSha256 = Sha256Hex.Of(e.PayloadJson).Value,
                        receipt = JsonSerializer.Deserialize<JsonElement>(e.PayloadJson),
                    }));
                    Assert.False(await db.NativePilotAttempts.AnyAsync(token));
                    Assert.False(await db.M1RunIntents.AnyAsync(token));
                    Assert.False(await db.M1RunEvents.AnyAsync(token));
                    Assert.False(await db.SourceSmokeReceipts.AnyAsync(token));
                    historical = events.Select(e => e.PayloadJson).ToArray();
                }
            }

            using (var restarted = TestHost.Open(directory, true, Register, knowledgeEnabled: true, mcpFixturePort: port,
                roleObservationEnabled: ao4))
            {
                var run = await restarted.Services.GetRequiredService<IEngineeringStore>().LoadAsync(id, runId, token);
                Assert.Equal(sourceHash, run.SourceFingerprint());
                var contexts = restarted.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
                await using var db = await contexts.CreateDbContextAsync(token);
                var history = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == id &&
                    (e.Kind == "RoleKnowledgeContextUsed" || e.Kind == "KnowledgeArchitectureContextUsed")).OrderBy(e => e.Sequence)
                    .Select(e => e.PayloadJson).ToArrayAsync(token);
                Assert.Equal(historical, history);
                if (ao4)
                {
                    var retained = await db.ActivityEvents.AsNoTracking().Where(e => e.ProjectId == id &&
                        e.Kind == "ObservatoryInvocationObserved").OrderBy(e => e.Sequence)
                        .Select(e => e.PayloadJson).ToArrayAsync(token);
                    Assert.Equal(observationHistory, retained);
                }
                Assert.Equal(2, await db.LeadReviews.CountAsync(r => r.SourceSha256 == sourceHash, token));
                using var client = restarted.CreateAuthenticatedClient();
                Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/status", token)).GetProperty("executionEnabled").GetBoolean());
            }

            foreach (var pin in pins)
            {
                Assert.Equal(pin.Value, await catalog.DigestAsync(pin.Key, token));
            }

            Assert.Equal(serverVersion, await catalog.ReadAsync(token));
            await File.WriteAllTextAsync(Required("CA_AK3_REPORT"), JsonSerializer.Serialize(new
            {
                passed = true,
                commit = Required("CA_AK3_COMMIT"),
                classification = ao4 ? "ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS" : "ACTUAL_LOCAL_AK3_SIX_ROLE_SOURCE_ONLY",
                projectId = id.Value,
                runId,
                sourceHash,
                roles,
                pins,
                serverVersion,
                mcp,
                receiptEvidence,
                observationEvidence,
                restartReadback = true,
                sourceRevocationDenied = true,
                replayDenied = true,
                executionEnabled = false,
                generatedSourceExecuted = false,
            }, new JsonSerializerOptions { WriteIndented = true }), token);
        }
        finally
        {
            await fixture.StopAsync(CancellationToken.None);
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    // The owner fixture selects from the actual proposal without rewriting model output.
    // Only the technology stack determines ArchitectureBinding.StaticWeb.
    private static string? SelectArchitectureOption(JsonElement proposal, string topic)
    {
        var recommended = proposal.GetProperty("recommendedOptionId").GetString();
        var eligible = proposal.GetProperty("options").EnumerateArray()
            .Where(option => topic == "architecture-style" ||
                (topic == "technology-stack" && option.TryGetProperty("runtimeProfileId", out var profile) &&
                    profile.GetString() == "static-web"))
            .Select(option => option.GetProperty("id").GetString())
            .ToArray();
        if (eligible.Contains(recommended, StringComparer.Ordinal))
        {
            return recommended;
        }

        return topic == "technology-stack" ? eligible.FirstOrDefault() : null;
    }

    [Theory]
    [InlineData("technology-stack", null, null, "first", null)]
    [InlineData("technology-stack", "static-web", "static-web", "second", "second")]
    [InlineData("technology-stack", "static-web", null, "second", "first")]
    [InlineData("architecture-style", null, null, "second", "second")]
    public void Owner_fixture_selects_only_eligible_actual_architecture_options(
        string topic, string? firstProfile, string? secondProfile, string recommended, string? expected)
    {
        var proposal = JsonSerializer.SerializeToElement(new
        {
            recommendedOptionId = recommended,
            options = new[]
            {
                new { id = "first", runtimeProfileId = firstProfile },
                new { id = "second", runtimeProfileId = secondProfile },
            },
        });
        Assert.Equal(expected, SelectArchitectureOption(proposal, topic));
    }

}
