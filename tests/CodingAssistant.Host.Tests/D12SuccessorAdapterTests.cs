using System.Text.Json;
using CodingAssistant.Agents;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D12AcceptedSuccessorPreparationCommit = "bab6d13f0ad5959deffebd08c93dae2f509038e8";

    private static readonly string[] D12SuccessorPreparationStages =
        ["format", "build", "escalation-controls", "successor-controls", "backend", "ef", "owner-successor-preparation"];

    private static readonly string[] D12AdapterPreparationStages =
        ["format", "build", "escalation-controls", "successor-controls", "persistent-receipt-controls", "backend", "ef", "owner-adapter-preparation"];

    private static void RequireD12PersistentReceipt(InferenceLease lease, AgentCall call, AcceptedAgentReply reply)
    {
        if (lease.Id != reply.LeaseId || lease.ProjectId != call.ProjectId || lease.Role != call.Role ||
            lease.ReferenceId != call.ReferenceId || lease.SourceSha256 != call.SourceSha256 || lease.Model != call.Model ||
            lease.State != InferenceLeaseState.ResponseAccepted || lease.FinishedUtc is null ||
            lease.ModelDigest != call.ExpectedModelDigest || lease.ModelDigest != reply.ModelDigest ||
            lease.ResponseSha256 != reply.ResponseSha256 || Sha256Hex.Of(reply.Text).Value != reply.ResponseSha256)
        {
            throw new DomainException(ErrorCode.InferenceLeaseInterrupted);
        }
    }

    [Fact]
    public void D12_2B_persistent_receipt_controls()
    {
        var hash = new string('a', 64);
        var project = ProjectId.Parse(HexId.New());
        var call = new AgentCall(project, Domain.Agents.AgentRole.TechnicalLead, AgentPurpose.TechnicalLead,
            "fixture:latest", "fixture", hash, "Fixture only.", [])
        {
            ExpectedModelDigest = hash,
        };
        var now = DateTimeOffset.UtcNow;
        var lease = InferenceLease.Start(project, call.Role, call.ReferenceId, hash, call.Model, now);
        var reply = new AcceptedAgentReply("fixture", lease.Id, hash, Sha256Hex.Of("fixture").Value);
        Assert.Throws<DomainException>(() => RequireD12PersistentReceipt(lease, call, reply));
        lease.Observe(new ResponseObservation(hash, hash, reply.ResponseSha256));
        lease.Finish(InferenceLeaseState.ResponseAccepted, now);
        RequireD12PersistentReceipt(lease, call, reply);
        Assert.Throws<DomainException>(() => RequireD12PersistentReceipt(lease, call with { ReferenceId = "other" }, reply));
        Assert.Throws<DomainException>(() => RequireD12PersistentReceipt(lease, call with { SourceSha256 = new string('b', 64) }, reply));
        Assert.Throws<DomainException>(() => RequireD12PersistentReceipt(lease, call, reply with { LeaseId = HexId.New() }));
        Assert.Throws<DomainException>(() => RequireD12PersistentReceipt(lease, call, reply with { Text = "other" }));
        Assert.Throws<DomainException>(() => RequireD12PersistentReceipt(lease, call, reply with { ModelDigest = new string('b', 64) }));
    }

    private static async Task D12AdapterAsync(D12SuccessorBinding binding, InvestigationEvidenceContext context,
        D12SuccessorWorkItem[] work, string workspace, string reportPath, string readbackPath, string readbackReportPath,
        CancellationToken token)
    {
        var phase = D11Required("CA_V8_D12_2B_ADAPTER_PHASE");
        Assert.Contains(phase, new[] { "Prepare", "Investigate" });
        var priorPath = Path.GetFullPath(D11Required("CA_V8_D12_2B_ACCEPTED_SUCCESSOR"));
        var priorHash = BoundedHash(priorPath);
        var prior = await ReadValidationAsync(priorPath, token);
        RequireD12InvestigationModelFreeValidation(prior, D12AcceptedSuccessorPreparationCommit,
            "V8_D12_SUCCESSOR_PREPARATION_PASS", D12SuccessorPreparationStages);
        var priorReportPath = Field(prior, "privateReview");
        var priorReportHash = BoundedHash(priorReportPath);
        Assert.Equal(Field(prior, "reportSha256"), priorReportHash);
        var priorReport = await ReadBoundedJsonAsync(priorReportPath, token);
        var priorBinding = binding with { Commit = D12AcceptedSuccessorPreparationCommit };
        Assert.Equal(priorBinding.Digest(), Field(prior, "bindingSha256"));
        Assert.Equal(priorBinding.Digest(), CanonicalJson.Hash(priorReport.GetProperty("binding")).Value);
        Assert.Equal("AwaitingSeparateSuccessorInvestigationAuthorization", Field(priorReport, "stage"));
        Assert.True(priorReport.GetProperty("passed").GetBoolean());
        Assert.False(priorReport.GetProperty("repairAuthorized").GetBoolean());
        Assert.False(priorReport.GetProperty("actualInferenceRequested").GetBoolean());
        Assert.False(priorReport.GetProperty("executionEnabled").GetBoolean());

        var input = await ReadD11NativePreparationAsync(token);
        var inputHash = CanonicalJson.Hash(input);
        var ownerHash = D12OwnerLedgerSnapshot();
        var originalDb = new SqliteDatabase(D11LiveLedgerPath() + "-host").FilePath;
        var catalog = new OllamaModelCatalog();
        var historicalDirectory = D12InvestigationDirectory();
        var historicalLeases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(historicalDirectory, "round-*.accepted.json"))
        {
            Assert.True(historicalLeases.Add(Field(await ReadBoundedJsonAsync(path, token), "leaseId")));
        }

        Assert.Equal(13, historicalLeases.Count);

        async Task RequireHistorical(CancellationToken cancellation)
        {
            Assert.Equal(priorHash, BoundedHash(priorPath));
            Assert.Equal(priorReportHash, BoundedHash(priorReportPath));
            Assert.Equal(binding.AcceptedValidationSha256, BoundedHash(readbackPath));
            Assert.Equal(binding.AcceptedReportSha256, BoundedHash(readbackReportPath));
            Assert.Equal(binding.ConsumedLedgerSha256, D12EscalatedLedgerSnapshot());
            Assert.Equal(binding.RetainedDatabaseSha256, BoundedHash(originalDb));
            Assert.Equal(ownerHash, D12OwnerLedgerSnapshot());
            Assert.Equal(inputHash, CanonicalJson.Hash(await ReadD11NativePreparationAsync(cancellation)));
            Assert.Equal(binding.ServerVersion, await catalog.ReadAsync(cancellation));
            foreach (var pin in binding.Roles)
            {
                Assert.Equal(pin.Digest, await catalog.DigestAsync(pin.Model, cancellation));
            }
        }

        async Task RequireSource(IServiceProvider services, CancellationToken cancellation)
        {
            await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellation);
            foreach (var candidate in input.Retained.Packages)
            {
                var current = await EfEngineeringVerificationReader.ReadAsync(db, ProjectId.Parse(candidate.ProjectId),
                    candidate.FinalRunId, cancellation);
                Assert.True(current.LatestSource && current.SourceDiagnosticCurrent);
                Assert.Equal(candidate.Scope.SourceFingerprint, current.State.SourceFingerprint());
                Assert.Equal(candidate.Scope.LineageSha256, current.LineageSha256);
                Assert.Equal(CanonicalJson.Hash(candidate.SourceFiles),
                    CanonicalJson.Hash(current.State.Sources.OrderBy(item => item.Path, StringComparer.Ordinal).ToArray()));
            }

            Assert.Equal(2, await db.EngineeringRuns.CountAsync(cancellation));
            Assert.False(await db.LineageRepairAuthorizations.AnyAsync(cancellation));
            Assert.False(await db.DelegatedRepairAuthorizations.AnyAsync(cancellation));
            Assert.Equal(1, await db.NativeEvaluationReviews.CountAsync(cancellation));
            Assert.Equal(1, await db.NativeDispatchObligations.CountAsync(cancellation));
            Assert.Equal(1, await db.NativeCleanupReceipts.CountAsync(cancellation));
            Assert.False(await db.NativePilotAttempts.AnyAsync(row => row.CleanupPending, cancellation));
        }

        async Task<InferenceLease[]> Leases(IServiceProvider services, CancellationToken cancellation)
        {
            await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellation);
            return (await db.InferenceLeases.AsNoTracking().ToArrayAsync(cancellation)).OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
        }

        await RequireHistorical(token);
        Assert.False(Directory.Exists(D12SuccessorDirectory()));
        var copy = Path.Combine(workspace, "successor-private-host");
        Assert.Equal(binding.RetainedDatabaseSha256, await CopyD11CoverageSnapshotAsync(copy, token));
        InferenceLease[] baseline;
        using (var inspection = TestHost.Open(copy, retainDataDirectory: true, qualificationServices: services =>
        {
            services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
        }))
        {
            await RequireSource(inspection.Services, token);
            baseline = await Leases(inspection.Services, token);
            Assert.All(historicalLeases, id => Assert.Contains(baseline, item => item.Id == id));
            Assert.DoesNotContain(baseline, item => item.State == InferenceLeaseState.Active);
        }

        var baselineHash = CanonicalJson.Hash(baseline);
        await RequireHistorical(token);
        if (phase == "Prepare")
        {
            Assert.Null(Environment.GetEnvironmentVariable("CA_V8_D12_2B_SUCCESSOR_AUTHORIZATION"));
            Assert.Null(Environment.GetEnvironmentVariable("CA_V8_D12_2B_ADAPTER_VALIDATION"));
            Assert.False(Directory.Exists(D12SuccessorDirectory()));
            new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(reportPath), new
            {
                commit = binding.Commit,
                stage = "AwaitingSeparateActualSuccessorAuthorization",
                passed = true,
                binding,
                bindingSha256 = binding.Digest(),
                successorConfirmation = binding.Confirmation(),
                priorValidationSha256 = priorHash,
                priorReportSha256 = priorReportHash,
                baselineLeaseSha256 = baselineHash.Value,
                maximumFindingRounds = 9,
                maximumCriterionRounds = 7,
                actualInferenceRequested = false,
                generatedSourceExecuted = false,
                repairAuthorized = false,
                executionEnabled = false,
                runtimeQualified = false,
                productAccepted = false,
            });
            return;
        }

        var preparedPath = Path.GetFullPath(D11Required("CA_V8_D12_2B_ADAPTER_VALIDATION"));
        var preparedHash = BoundedHash(preparedPath);
        var prepared = await ReadValidationAsync(preparedPath, token);
        RequireD12InvestigationModelFreeValidation(prepared, binding.Commit, "V8_D12_SUCCESSOR_ADAPTER_PREPARATION_PASS",
            D12AdapterPreparationStages);
        var preparedReportPath = Field(prepared, "privateReview");
        var preparedReportHash = BoundedHash(preparedReportPath);
        Assert.Equal(Field(prepared, "reportSha256"), preparedReportHash);
        var preparedReport = await ReadBoundedJsonAsync(preparedReportPath, token);
        Assert.Equal(binding.Digest(), Field(prepared, "bindingSha256"));
        Assert.Equal(binding.Digest(), CanonicalJson.Hash(preparedReport.GetProperty("binding")).Value);
        Assert.Equal("AwaitingSeparateActualSuccessorAuthorization", Field(preparedReport, "stage"));
        Assert.True(preparedReport.GetProperty("passed").GetBoolean());
        Assert.Equal(priorHash, Field(preparedReport, "priorValidationSha256"));
        Assert.Equal(priorReportHash, Field(preparedReport, "priorReportSha256"));
        Assert.Equal(baselineHash.Value, Field(preparedReport, "baselineLeaseSha256"));
        foreach (var flag in new[] { "actualInferenceRequested", "generatedSourceExecuted", "repairAuthorized",
            "executionEnabled", "runtimeQualified", "productAccepted" })
        {
            Assert.False(preparedReport.GetProperty(flag).GetBoolean());
        }

        var confirmation = D11Required("CA_V8_D12_2B_SUCCESSOR_AUTHORIZATION");
        Assert.Equal(binding.Confirmation(), confirmation);
        await RequireHistorical(token);
        var ledger = new BoundedCommissionLedger(D12SuccessorDirectory());
        var passed = false;
        var inferenceRequested = false;
        var stage = "BeforeClaim";
        InvestigationAdjudication? result = null;
        var accepted = new List<(AgentCall Call, AcceptedAgentReply Reply)>();
        try
        {
            using (var host = TestHost.Open(copy, retainDataDirectory: true, qualificationServices: services =>
            {
                services.AddSingleton<IModelCatalog>(catalog);
                services.AddSingleton<IChatClientFactory>(provider =>
                    new D11ActualClientFactory(provider.GetRequiredService<ILoggerFactory>(), binding.Roles));
            }))
            {
                var services = host.Services;
                Assert.Equal(baselineHash, CanonicalJson.Hash(await Leases(services, token)));

                async Task Current(CancellationToken cancellation)
                {
                    await RequireHistorical(cancellation);
                    await RequireSource(services, cancellation);
                    Assert.Equal(preparedHash, BoundedHash(preparedPath));
                    Assert.Equal(preparedReportHash, BoundedHash(preparedReportPath));
                }

                async Task Persistent(AgentCall call, AcceptedAgentReply reply, CancellationToken cancellation)
                {
                    await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(cancellation);
                    var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(item => item.Id == reply.LeaseId, cancellation);
                    RequireD12PersistentReceipt(lease, call, reply);
                    Assert.DoesNotContain(baseline, item => item.Id == lease.Id);
                    Assert.DoesNotContain(accepted, item => item.Reply.LeaseId == lease.Id);
                    accepted.Add((call, reply));
                }

                var gate = new D12SuccessorGate(binding, context, ledger, services.GetRequiredService<AgentInvoker>(),
                    Current, Persistent, preparedHash, preparedReportHash);
                await gate.ClaimAsync(confirmation, token);
                stage = "ClaimConsumed";
                inferenceRequested = true;
                result = await RunD12SuccessorAsync(binding, context, gate, work,
                    baseline.Select(item => item.Id).ToHashSet(StringComparer.Ordinal), token);
                await Current(token);
                Assert.Equal(16, accepted.Count);
            }

            using (var inspection = TestHost.Open(copy, retainDataDirectory: true, qualificationServices: services =>
            {
                services.AddSingleton<IChatClientFactory>(_ => new QualificationNoInferenceFactory());
            }))
            {
                await RequireSource(inspection.Services, token);
                var final = await Leases(inspection.Services, token);
                var oldIds = baseline.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
                Assert.Equal(baselineHash, CanonicalJson.Hash(final.Where(item => oldIds.Contains(item.Id)).ToArray()));
                Assert.Equal(16, final.Count(item => !oldIds.Contains(item.Id)));
                foreach (var item in accepted)
                {
                    RequireD12PersistentReceipt(Assert.Single(final, lease => lease.Id == item.Reply.LeaseId), item.Call, item.Reply);
                }
            }

            await RequireHistorical(token);
            Assert.Equal(preparedHash, BoundedHash(preparedPath));
            Assert.Equal(preparedReportHash, BoundedHash(preparedReportPath));
            stage = result.EvidenceCompleteForPlanning ? "EvidenceCompleteForCorrectivePlanning" : "SuccessorInvestigationEscalated";
            passed = true;
        }
        finally
        {
            var terminal = new
            {
                commit = binding.Commit,
                stage,
                passed,
                binding,
                bindingSha256 = binding.Digest(),
                actualInferenceRequested = inferenceRequested,
                acceptedRounds = accepted.Count,
                adjudication = result,
                generatedSourceExecuted = false,
                repairAuthorized = false,
                executionEnabled = false,
                runtimeQualified = false,
                productAccepted = false,
            };
            new BoundedCommissionLedger(workspace).WriteOnce(Path.GetFileName(reportPath), terminal);
            if (File.Exists(Path.Combine(D12SuccessorDirectory(), "successor-investigation.claim")))
            {
                ledger.WriteOnce("terminal.json", terminal);
            }
        }
    }
}
