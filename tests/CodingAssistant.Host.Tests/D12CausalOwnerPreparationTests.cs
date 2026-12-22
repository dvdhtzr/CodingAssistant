using System.Text;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Execution;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static string D12CausalFixedDirectory(string localData, string historicalLiveSha256)
    {
        _ = Sha256Hex.Parse(historicalLiveSha256);
        return Path.Combine(localData, "CodingAssistant-V8-D12CausalCommission", historicalLiveSha256);
    }

    [Fact]
    public void D12_3_fixed_commission_identity_controls()
    {
        var root = Path.GetTempPath();
        var hash = Sha256Hex.Of("historical continuation").Value;
        var path = D12CausalFixedDirectory(root, hash);
        Assert.Equal(Path.Combine(root, "CodingAssistant-V8-D12CausalCommission", hash), path);
        Assert.Equal(path, D12CausalFixedDirectory(root, hash));
        Assert.NotEqual(path, D12CausalFixedDirectory(root, Sha256Hex.Of("other continuation").Value));
        Assert.Throws<CodingAssistant.Domain.DomainException>(() => D12CausalFixedDirectory(root, "../other"));
    }

    [Fact]
    public async Task D12_3_owner_causal_preparation()
    {
        // Ordinary test runs do not have owner-private inputs. The owner
        // harness requires the output file and explicit preparation marker.
        var packetPath = Environment.GetEnvironmentVariable("CA_V8_D12_3_PREP_PACKET");
        if (string.IsNullOrEmpty(packetPath))
        {
            Assert.Skip("Explicit owner-local evidence only.");
            return;
        }

        var validationPath = D11Required("CA_V8_D12_3_PREP_VALIDATION");
        var reportPath = D11Required("CA_V8_D12_3_PREP_REPORT");
        var actualReportPath = D11Required("CA_V8_D12_3_PREP_ACTUAL_REPORT");
        var databasePath = D11Required("CA_V8_D12_3_PREP_DATABASE");
        var output = D11Required("CA_V8_D12_3_PREP_OUTPUT");
        var historical = new[] { validationPath, reportPath, packetPath, actualReportPath, databasePath };
        var hashes = historical.ToDictionary(path => path, BoundedHash, StringComparer.Ordinal);
        var validation = await ReadValidationAsync(validationPath, Token);
        var report = await ReadBoundedJsonAsync(reportPath, Token);
        var packet = await ReadBoundedJsonAsync(packetPath, Token);
        var actual = await ReadBoundedJsonAsync(actualReportPath, Token);
        Assert.Equal("V8_D12_CONTINUATION_EVIDENCE_READBACK_PASS", Field(validation, "marker"));
        Assert.Equal("Passed", Field(validation, "status"));
        Assert.Equal(hashes[reportPath], Field(validation, "reportSha256"));
        Assert.Equal(hashes[packetPath], Field(validation, "reviewPacketSha256"));
        Assert.Equal(hashes[packetPath], Field(report, "reviewPacketSha256"));
        Assert.Equal(hashes[actualReportPath], Field(report, "actualReportSha256"));
        Assert.Equal(hashes[databasePath], Field(report, "actualDatabaseSha256"));
        Assert.Equal(hashes[actualReportPath], Field(packet, "actualReportSha256"));
        Assert.Equal(hashes[databasePath], Field(packet, "actualDatabaseSha256"));
        Assert.Equal("AwaitingIndependentSemanticAdjudication", Field(report, "stage"));
        Assert.Equal("AwaitingIndependentSemanticReview", Field(actual, "stage"));
        Assert.Equal(0, report.GetProperty("resolvedRounds").GetInt32());
        Assert.Equal(16, packet.GetProperty("acceptedRounds").GetInt32());
        Assert.Equal(2, packet.GetProperty("protocolAcceptedRounds").GetInt32());
        var live = actual.GetProperty("live").Deserialize<D12CLiveBinding>(CandidatePreparationJson)!;
        Assert.Equal("1cbfdb1f7a4be22bb1e7b8a6cde69e7baae6b92db7162231e4c9d22c0888459b", live.Digest());
        Assert.Equal(live.Digest(), Field(validation, "liveSha256"));
        Assert.Equal(live.Digest(), Field(packet, "liveSha256"));
        Assert.Equal(live.Digest(), Field(report, "liveSha256"));
        Assert.Equal(live.Digest(), Field(actual, "liveSha256"));
        var recovery = live.Adapter.Recovery;
        var context = packet.GetProperty("context").Deserialize<InvestigationEvidenceContext>(CandidatePreparationJson)!;
        Assert.Equal(recovery.ContextSha256, context.Digest());
        Assert.Equal("daa86cd617eb7b10ac8dedf6b5f92c006954ef5890dca292e7658edc114c78fa", context.Digest());
        Assert.Equal(context.Digest(), Field(packet, "contextSha256"));
        var pin = Assert.Single(recovery.Roles, role => role.Role == AgentRole.LeadSoftwareEngineer);
        Assert.True(Sha256Hex.IsValid(pin.Digest));
        var fixedDirectory = D12CausalFixedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            live.Digest());
        Assert.False(Path.Exists(fixedDirectory), "Existing causal commission path; no replay.");
        Assert.False(File.Exists(databasePath + "-wal") || File.Exists(databasePath + "-shm"));

        using var stream = typeof(BehavioralAssertionProjector).Assembly.GetManifestResourceStream("Behavioral.CalculationJournal")!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var assertions = new BehavioralAssertionProjector().Project((await reader.ReadToEndAsync(Token)).Replace("\r\n", "\n", StringComparison.Ordinal));
        var catalog = CausalEvidenceCatalog.Capture(context);
        var project = ProjectId.Parse(recovery.ProjectId);
        var copy = Path.Combine(Path.GetDirectoryName(output)!, "causal-preflight-copy");
        PrivateDataDirectory.Ensure(copy);
        var copyDatabase = Path.Combine(copy, "codingassistant-v2.db");
        File.Copy(databasePath, copyDatabase);
        Assert.Equal(hashes[databasePath], BoundedHash(copyDatabase));
        D12CausalLeaseBaseline baseline;
        using (var inspection = TestHost.Open(copy, retainDataDirectory: true, qualificationServices: services =>
        {
            services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
        }))
        {
            var contexts = inspection.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            baseline = D12CausalLeaseReader.Capture(contexts, project);
            await using var db = await contexts.CreateDbContextAsync(Token);
            var leases = await db.InferenceLeases.AsNoTracking().Where(l => l.ProjectId == project).ToArrayAsync(Token);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var slots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var round in packet.GetProperty("rounds").EnumerateArray())
            {
                var slot = round.GetProperty("slot").Deserialize<HostBoundInvestigationSlot>(CandidatePreparationJson)!;
                Assert.Contains(slot, recovery.Unresolved);
                Assert.True(slots.Add(slot.ReferenceId));
                var role = slot.IsCriterion ? AgentRole.LeadSoftwareEngineer : AgentRole.TechnicalLead;
                var rolePin = Assert.Single(recovery.Roles, item => item.Role == role);
                var reply = new AcceptedAgentReply(Field(round, "rawResponse"), Field(round, "leaseId"),
                    rolePin.Digest, Field(round, "responseSha256"));
                Assert.True(seen.Add(reply.LeaseId));
                var call = new AgentCall(project, role, rolePin.Purpose, rolePin.Model, slot.ReferenceId,
                    recovery.SourceSha256, "Historical readback only.", [])
                {
                    ExpectedModelDigest = rolePin.Digest,
                };
                RequireD12PersistentReceipt(Assert.Single(leases, lease => lease.Id == reply.LeaseId), call, reply);
            }

            Assert.Equal(16, seen.Count);
            Assert.Equal(recovery.Unresolved.Length, slots.Count);
        }

        var schemaHash = CanonicalJson.Hash(CausalInvestigationProtocol.ResponseSchema).Value;
        var plans = context.FailedCriteria.OrderBy(item => item.CriterionId, StringComparer.Ordinal).Select(item =>
        {
            var read = CausalInvestigationReadbackService.Review(context, assertions, item.CriterionId, []);
            var assignment = Assert.IsType<CausalInvestigationAssignment>(read.NextAssignment);
            Assert.NotEmpty(assignment.CandidateIds);
            Assert.NotEmpty(assignment.CounterevidenceIds);
            var binding = new D12CausalCommissionBinding(hashes[validationPath], read.ContextSha256,
                read.CatalogSha256, read.AssertionProjectionSha256, item.CriterionId, project.Value,
                recovery.SourceSha256, pin.Model, pin.Digest, schemaHash, baseline.LeaseSha256);
            return new
            {
                binding,
                bindingSha256 = binding.Digest(),
                initialAssignment = assignment,
                initialAssignmentSha256 = assignment.Digest(),
                relativeLedgerDirectory = Sha256Hex.Of(item.CriterionId).Value,
                maximumRounds = CausalInvestigationProtocol.MaximumRounds,
            };
        }).ToArray();
        Assert.Equal(7, plans.Length);
        Assert.Equal(plans.Length, plans.Select(item => item.relativeLedgerDirectory).Distinct().Count());
        Assert.Equal(plans.Length, plans.Select(item => item.bindingSha256).Distinct().Count());
        Assert.All(historical, path => Assert.Equal(hashes[path], BoundedHash(path)));
        Assert.False(Path.Exists(fixedDirectory));
        new BoundedCommissionLedger(Path.GetDirectoryName(output)!).WriteOnce(Path.GetFileName(output), new
        {
            stage = "ModelFreeCausalPreparation",
            historicalLiveSha256 = live.Digest(),
            historicalReadbackSha256 = hashes[validationPath],
            historicalReportSha256 = hashes[reportPath],
            historicalPacketSha256 = hashes[packetPath],
            actualReportSha256 = hashes[actualReportPath],
            actualDatabaseSha256 = hashes[databasePath],
            contextSha256 = context.Digest(),
            catalogSha256 = catalog.Digest(),
            assertionProjectionSha256 = assertions.ProjectionSha256,
            serverVersion = recovery.ServerVersion,
            model = pin.Model,
            modelDigest = pin.Digest,
            schemaSha256 = schemaHash,
            fixedDirectory,
            baseline,
            plans,
            maximumRounds = plans.Length * CausalInvestigationProtocol.MaximumRounds,
            authorizationReady = false,
            authorizationConsumed = false,
            actualInferenceRequested = false,
            generatedSourceExecuted = false,
            repairAuthorized = false,
            executionEnabled = false,
            runtimeQualified = false,
            productAccepted = false,
        });
        var promptOutput = Environment.GetEnvironmentVariable("CA_V8_D12_3_PROMPT_OUTPUT");
        if (!string.IsNullOrEmpty(promptOutput))
        {
            // Preserve the accepted preparation byte for byte. Write a new
            // advisory prompt manifest separately, never into the claim root.
            var promptPlans = plans.Select(plan =>
            {
                var retained = new List<CausalRetainedRound>();
                var rounds = new List<object>();
                for (var round = 1; round <= CausalInvestigationProtocol.MaximumRounds; round++)
                {
                    var prompt = CausalInvestigationPrompt.Build(context, assertions, plan.binding.CriterionId, retained);
                    Assert.Equal(plan.binding.SchemaSha256, prompt.SchemaSha256);
                    Assert.Equal(CausalInvestigationProtocol.ReconstructAssignment(context, assertions,
                        plan.binding.CriterionId, round).Digest(), prompt.AssignmentSha256);
                    Assert.InRange(prompt.TotalUtf8Bytes, 1, CausalInvestigationPrompt.MaximumTotalBytes);
                    Assert.InRange(prompt.Messages.Count, 1, CausalInvestigationPrompt.MaximumMessages);
                    rounds.Add(new
                    {
                        round,
                        prompt.AssignmentSha256,
                        promptSha256 = prompt.Digest(),
                        prompt.TotalChars,
                        prompt.TotalUtf8Bytes,
                        messageCount = prompt.Messages.Count,
                        scenario = round == 1 ? "ExactInitialPrompt" : "SyntheticFullOmissionCorrection",
                    });
                    // Simulated complete omission exercises the largest
                    // correction list. Never represents an actual response.
                    const string raw = """{"decision":"Unresolved","selectedIds":[],"consideredCounterevidenceIds":[]}""";
                    retained.Add(new(prompt.AssignmentSha256,
                        Sha256Hex.Of("synthetic-prompt-budget:" + plan.binding.CriterionId + ":" + round).Value,
                        Sha256Hex.Of(raw).Value, raw));
                }

                Assert.Equal("ExhaustedUnresolved", CausalInvestigationReadbackService.Review(context, assertions,
                    plan.binding.CriterionId, retained).Status);
                return new
                {
                    criterionId = plan.binding.CriterionId,
                    plan.bindingSha256,
                    rounds,
                };
            }).ToArray();
            Assert.All(historical, path => Assert.Equal(hashes[path], BoundedHash(path)));
            Assert.False(Path.Exists(fixedDirectory));
            new BoundedCommissionLedger(Path.GetDirectoryName(promptOutput)!).WriteOnce(Path.GetFileName(promptOutput), new
            {
                stage = "ModelFreeCausalPromptManifest",
                preparationSha256 = BoundedHash(output),
                schemaSha256 = schemaHash,
                maximumRounds = plans.Length * CausalInvestigationProtocol.MaximumRounds,
                plans = promptPlans,
                authorizationReady = false,
                authorizationConsumed = false,
                actualInferenceRequested = false,
                generatedSourceExecuted = false,
                repairAuthorized = false,
                executionEnabled = false,
            });
        }

        Console.WriteLine("D12_3_OWNER_CAUSAL_PREPARATION_RECONSTRUCTED");
    }
}
