using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Inference;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class BehavioralCoverageAuthorityTests(TestHost testHost) : VerificationScopeFixture(testHost)
{
    // Fixture-only binder descriptor, never registered as a production evidence provider.
    // The real owner-local binder is separately required by the actual integrated qualification.
    private sealed class CoverageLedgerEvidence(IBehavioralContractInspector inspector, IBehavioralAssertionProjector projector,
        ModelDefaults defaults, BehavioralDriverBinding driver, JsonElement preview) : INativeEvaluationEvidenceReader
    {
        public async Task<NativeEvaluationEvidence?> ReadAsync(AppDbContext context, ProjectId projectId, string runId,
            string behavioralReviewId, CancellationToken cancellation)
        {
            var contract = await EfBehavioralReviewStore.RequireCoverageContractAsync(context, inspector, projector, defaults,
                projectId, runId, JobId.Parse(behavioralReviewId), driver, cancellation);
            return new(contract.ReviewId, contract.ProjectId, "Reviewed", contract.EvaluatorSha256,
                contract.ContractSha256, contract.Contract, preview, contract.CoverageAuthoritySha256);
        }
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("missing-seal")]
    [InlineData("missing-decision")]
    [InlineData("missing-lease")]
    public async Task Versioned_coverage_seal_is_recaptured_at_every_native_transition(string damage)
    {
        using var local = new TestHost
        {
            QualificationServices = services => services.AddSingleton<IBehavioralDriverEvidenceSource>(new MappingDriverFixture()),
        };
        var fixture = new BehavioralCoverageAuthorityTests(local);
        var (project, run, mapping) = await ApprovedAdvisoryFixtureAsync(local);
        var services = local.Services;
        var advisory = services.GetRequiredService<BehavioralAdvisoryService>();
        local.Chat.BehavioralReviewReply = AdvisoryReply("Addressed");
        local.Chat.BehavioralReviewReplies.Enqueue(AdvisoryReply("NotAddressed"));
        var admitted = await advisory.StartAsync(project, mapping.Id, Token);
        Assert.Equal(JobState.Succeeded, (await WaitAdvisoryAsync(local, admitted.Id)).State);
        var pending = await advisory.GetAsync(project, admitted.Id, Token);
        await Assert.ThrowsAsync<DomainException>(() => advisory.SealAsync(project, admitted.Id, Token));
        var discrepancy = Assert.Single(pending.Criteria, c => c.Discrepancy is not null).Discrepancy!;
        var resolved = await advisory.ResolveAsync(project, admitted.Id, discrepancy.DiscrepancySha256, discrepancy.Confirmation, Token);
        Assert.True(resolved.ReadyForCoverageIntegration);
        var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var inspector = services.GetRequiredService<IBehavioralContractInspector>();
        var projector = services.GetRequiredService<IBehavioralAssertionProjector>();
        var defaults = services.GetRequiredService<ModelDefaults>();
        async Task<ReviewedBehavioralContract> CaptureAsync()
        {
            await using var db = await contexts.CreateDbContextAsync(Token);
            await using var transaction = await db.Database.BeginTransactionAsync(Token);
            var current = await EfBehavioralReviewStore.RequireCoverageContractAsync(db, inspector, projector, defaults,
                project, run, JobId.Parse(admitted.Id), mapping.Binding.Driver, Token);
            await transaction.CommitAsync(Token);
            return current;
        }

        await Assert.ThrowsAsync<DomainException>(() => CaptureAsync());
        var sealedAuthority = await advisory.SealAsync(project, admitted.Id, Token);
        Assert.Equal(sealedAuthority, await advisory.SealAsync(project, admitted.Id, Token));
        Assert.Equal("behavioral-coverage-authority-v1", sealedAuthority.Version);
        Assert.True(Sha256Hex.IsValid(sealedAuthority.AuthoritySha256));
        Assert.False(sealedAuthority.ExecutionEnabled);
        Assert.False(sealedAuthority.RuntimeQualified);
        Assert.False(sealedAuthority.ProductAccepted);
        var contract = await CaptureAsync();
        Assert.Equal(sealedAuthority.AuthoritySha256, contract.CoverageAuthoritySha256);
        var source = await fixture.ReadSourceAsync(project, run);
        var input = EvaluationPlanningInput.Capture(source, StaticWebVerificationScope.Preview(source).ReviewBindingSha256!);
        var preview = JsonSerializer.SerializeToElement(Preview(input, JsonNode.Parse(contract.Contract.GetRawText())!.AsObject(),
            contract.EvaluatorSha256));
        var nativeInspector = services.GetRequiredService<INativeEvaluationInspector>();
        var evidence = new CoverageLedgerEvidence(inspector, projector, defaults, mapping.Binding.Driver, preview);
        var identity = nativeInspector.Inspect(source, new NativeEvaluationEvidence(contract.ReviewId, project.Value, "Reviewed",
            contract.EvaluatorSha256, contract.ContractSha256, contract.Contract, preview, contract.CoverageAuthoritySha256));
        var legacy = nativeInspector.Inspect(source, new NativeEvaluationEvidence(contract.ReviewId, project.Value, "Reviewed",
            contract.EvaluatorSha256, contract.ContractSha256, contract.Contract, preview));
        Assert.Equal(identity.AdmissionSha256, legacy.AdmissionSha256);
        Assert.NotEqual(identity.ReviewSha256, legacy.ReviewSha256);
        Assert.Equal(sealedAuthority.AuthoritySha256, identity.CoverageAuthoritySha256);
        var ledger = new EfNativeEvaluationLedger(contexts, evidence, nativeInspector, TimeProvider.System);
        await Assert.ThrowsAsync<DomainException>(() => ledger.StageReviewAsync(project, run, admitted.Id,
            legacy.ReviewSha256, HexId.New(), Token));
        var staged = await ledger.StageReviewAsync(project, run, admitted.Id, identity.ReviewSha256, HexId.New(), Token);
        await ledger.AcknowledgeAsync(project, staged.Id, "REVIEW EVALUATION " + identity.ReviewSha256, Token);
        var proposal = await ledger.ProposeAsync(project, staged.Id, HexId.New(), Token);
        Assert.Equal(identity, (await ledger.CaptureTransportAsync(project, proposal.Id, Token)).Identity);
        Assert.Equal(ErrorCode.EvaluationRuntimeUnqualified, (await Assert.ThrowsAsync<DomainException>(() =>
            ledger.AuthorizeClosedAsync(project, proposal.Id, "AUTHORIZE EVALUATION " + proposal.AuthorizationSha256, Token))).Error);
        var delivery = services.GetRequiredService<IDeliveryEvidenceReader>();
        var before = await delivery.ReadAsync(project, Token);
        Assert.True(before.BehavioralCoverage!.MatchesCurrentSavedEvidence);
        Assert.False(before.BehavioralCoverage!.DriverRevalidated);
        Assert.True(before.AcceptancePreparation!.NativePlan!.MatchesCurrentSavedSource);
        Assert.False(before.AcceptancePreparation!.NativePlanRevalidated);
        Assert.False(before.DeliveryAllowed);
        await using var context = await contexts.CreateDbContextAsync(Token);
        if (damage == "revoked")
        {
            await services.GetRequiredService<IBehavioralMappingStore>().RevokeAsync(project, mapping.Id,
                "REVOKE COVERAGE MAPPING " + mapping.Id, Token);
        }
        else if (damage == "missing-lease")
        {
            await context.InferenceLeases.Where(l => l.Id == resolved.Criteria[0].OriginalReceipt.LeaseId).ExecuteDeleteAsync(Token);
        }
        else
        {
            var kind = damage == "missing-seal" ? "BehavioralCoverageSealed" : "BehavioralDiscrepancyResolved";
            await context.ActivityEvents.Where(e => e.ReferenceId == admitted.Id && e.Kind == kind).ExecuteDeleteAsync(Token);
        }

        await Assert.ThrowsAsync<DomainException>(() => CaptureAsync());
        await Assert.ThrowsAsync<DomainException>(() => ledger.CaptureTransportAsync(project, proposal.Id, Token));
        await Assert.ThrowsAsync<DomainException>(() => ledger.ProposeAsync(project, staged.Id, HexId.New(), Token));
        var after = await delivery.ReadAsync(project, Token);
        Assert.False(after.AcceptancePreparation!.NativePlan!.MatchesCurrentSavedSource);
        Assert.Contains("BEHAVIORAL_CONTRACT_REVIEW_REQUIRED", after.Blockers);
        Assert.False(after.Verified);
        Assert.False(after.ProductAccepted);
        Assert.Empty(await context.NativePilotAdmissions.ToListAsync(Token));
        Assert.Empty(await context.NativeDispatchObligations.ToListAsync(Token));
    }

    [Fact]
    public async Task Legacy_favorable_review_cannot_be_sealed_or_supply_versioned_authority()
    {
        using var local = new TestHost();
        var fixture = new BehavioralCoverageAuthorityTests(local);
        var (project, run, _, request) = await fixture.CoverageFixtureAsync();
        local.Chat.BehavioralReviewReply = AdvisoryReply("Addressed");
        var oldService = local.Services.GetRequiredService<BehavioralReviewService>();
        var old = await oldService.StartAsync(project, request.Review!, Token);
        Assert.Equal(JobState.Succeeded, (await WaitAdvisoryAsync(local, old.Id)).State);
        Assert.Equal("Reviewed", (await oldService.GetAsync(project, old.Id, Token)).State);
        await Assert.ThrowsAsync<DomainException>(() =>
            local.Services.GetRequiredService<BehavioralAdvisoryService>().SealAsync(project, old.Id, Token));
        var contexts = local.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await contexts.CreateDbContextAsync(Token);
        await using var transaction = await context.Database.BeginTransactionAsync(Token);
        await Assert.ThrowsAsync<DomainException>(() =>
            EfBehavioralReviewStore.RequireAdvisoryMappingAsync(context, project, run, JobId.Parse(old.Id), Token));
        Assert.Empty(await context.ActivityEvents.Where(e => e.Kind == "BehavioralCoverageSealed").ToListAsync(Token));
    }
}
