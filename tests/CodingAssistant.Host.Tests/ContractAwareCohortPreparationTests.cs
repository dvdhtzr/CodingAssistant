using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string ContractAwareVersion = "v8-contract-aware-d6-v1";
    private const string FailedBoundedBinding = "950e8777f99f8ef45063ba141e72d7ae4a2f18e02f1b23f532fe39cf1f245945";
    private const string FailedBoundedSource = "927bff25b4bfd5766bf80621ab705087b3a22824aace1da0da01450718265081";
    private const string FailedBoundedPackage = "0f3e5d57e879c2a0abd219b30ed7986ac061e385657e98185ed042fb3528e0b1";
    private static readonly string ContractAwareDraftId = Sha256Hex.Of(ContractAwareVersion + ":" + BoundedDraftHash).Value;

    // Independent qualification fixture, not generic engineer policy. The native output is first
    // required by arithmetic:1; the native history container first by history:1. Both controls
    // have these requirements; the negative control differs only in persistence behavior.
    private const string ContractAwareNegativeTaskControl = "Negative control: normal arithmetic and in-session history; memory only, no persistence across reload or restart. Do not claim persistence passes.";
    private const string DisplayContract = "Task source contract: v1|arithmetic|1|index.html|output|id|display";
    private const string HistoryContract = "Task source contract: v1|history|1|index.html|section|aria-label|Calculation history";

    private static ImplementationOutline ContractAwareOutline(ImplementationOutline outline) => outline with
    {
        TestStrategy = [.. outline.TestStrategy, BoundedSourceDiagnostic.PreparationMarker, DisplayContract + "\n" + HistoryContract],
    };

    private sealed record ContractAwareScenario(string Scenario, string RequestId, string ExpectedOutcome,
        string[] DeliberateFailureCriteria, string Specification, ImplementationOutline Outline,
        string TemplateProjectId, string TemplateSpecificationSha256, string TemplateArchitectureSha256, string TemplatePlanSha256)
    {
        public string SpecificationContentSha256 => Sha256Hex.Of(Specification).Value;
        public string OutlineSha256 => CanonicalJson.Hash(Outline).Value;
    }

    private static ContractAwareScenario ReviewContractAwareScenario(string scenario, string model = "qwen2.5-coder:14b")
    {
        var prior = ActualCandidatePlanningInputs(scenario, null, bounded: true);
        var fresh = ActualCandidatePlanningInputs(scenario, null, bounded: true, contractAware: true);
        Assert.Equal(prior.Specification, BoundedSpecificationPrefix +
            fresh.Specification[BoundedSourceDiagnostic.PreparationSpecificationPrefix.Length..]);
        Assert.Equal(prior.Control, fresh.Control);
        var expectedTasks = scenario == "negative-history-persistence"
            ? prior.Outline.Tasks.Select(task => task with
            {
                Description = task.Description.Replace(prior.Control, ContractAwareNegativeTaskControl, StringComparison.Ordinal),
            }).ToArray()
            : prior.Outline.Tasks.ToArray();
        Assert.Equal(CanonicalJson.Hash(expectedTasks), CanonicalJson.Hash(fresh.Outline.Tasks));
        Assert.All(fresh.Outline.Tasks, task => Assert.InRange(task.Description.Length, 12, 600));
        Assert.Equal(prior.Outline.Summary, fresh.Outline.Summary);
        Assert.Equal(prior.Outline.Risks, fresh.Outline.Risks);
        Assert.Equal(prior.Outline.TestStrategy, fresh.Outline.TestStrategy.Take(prior.Outline.TestStrategy.Count));
        Assert.Contains(BoundedSourceDiagnostic.Marker, fresh.Outline.TestStrategy);
        Assert.Contains(StaticWebTaskAssetContract.PlanMarker, fresh.Outline.TestStrategy);
        Assert.Equal(new[] { DisplayContract, HistoryContract }, fresh.Outline.TestStrategy
            .SelectMany(entry => entry.Split('\n')).Where(line => line.StartsWith(TaskSourceContract.Prefix, StringComparison.Ordinal)));
        var arithmetic = Assert.Single(fresh.Outline.Tasks, task => task.Id == "arithmetic");
        var history = Assert.Single(fresh.Outline.Tasks, task => task.Id == "history");
        Assert.Equal("Starting at 0, mouse buttons 2, Add, 3 and Equals display 5.", arithmetic.AcceptanceCriteria[0]);
        Assert.Equal("After 8+2, Clear and Back recall display 10; after Clear and 7*3, History contains two entries and recalling 8 + 2 = 10 displays 10.",
            history.AcceptanceCriteria[0]);
        var first = TaskSourceContract.Describe(fresh.Outline, "arithmetic", true);
        var second = TaskSourceContract.Describe(fresh.Outline, "history", true);
        Assert.Contains("<output>", first);
        Assert.DoesNotContain("<section>", first);
        Assert.Contains("<output>", second);
        Assert.Contains("<section>", second);
        var negative = scenario == "negative-history-persistence";
        var templateId = ProjectId.Parse(Sha256Hex.Of(ContractAwareDraftId + ":template:" + scenario).Value[..32]);
        var template = BuildCandidatePlanning(templateId, model, fresh.Specification, fresh.Outline, DateTimeOffset.UnixEpoch).Plan;
        return new ContractAwareScenario(scenario, Sha256Hex.Of(ContractAwareDraftId + ":" + scenario).Value[..32],
            negative ? "TestsFailed" : "ChecksPassedNotVerified", negative ? ["history:2", "history:3"] : [],
            fresh.Specification, fresh.Outline, templateId.Value, template.SpecificationSha256, template.ArchitectureSha256,
            template.PlanSha256);
    }

    // This binding is preparation evidence, deliberately not a BoundedGenerationAdmission or
    // commissioning confirmation. The stable draft identity does not rotate with commits or paths.
    private sealed record ContractAwarePreparationBinding(string Version, string DraftId, string Commit,
        string PriorDraftSha256, string ConsumedBindingSha256, string HistoricalEvidenceSha256,
        string PriorLedgerSha256, string D5EvidenceSha256, string PriorSourceSha256, string PriorPackageSha256,
        string DiagnosticSha256, string PreflightSha256, string BinderPinsSha256, JsonElement ModelPins,
        ContractAwareScenario[] Scenarios, int MaximumInitialGenerationsPerScenario,
        int MaximumModelAttemptsPerTask, int MaximumActualGenerations, int MaximumRepairAdmissions)
    {
        public string Digest() => CanonicalJson.Hash(this).Value;
    }

    private static ContractAwarePreparationBinding CreateContractAwareBinding(string commit, BoundedCommissionBinding prior,
        string ledgerHash, string binderPinsHash, string d5EvidenceHash) =>
        new(ContractAwareVersion, ContractAwareDraftId, commit, BoundedDraftHash, prior.Digest(), prior.HistoricalEvidenceSha256,
            ledgerHash, d5EvidenceHash, FailedBoundedSource, FailedBoundedPackage, prior.DiagnosticSha256, prior.PreflightSha256,
            binderPinsHash, prior.ModelPins.Clone(), BoundedScenarios.Select(scenario => ReviewContractAwareScenario(scenario, Field(prior.ModelPins, "coder"))).ToArray(), 1, 3, 2, 0);

    private static void RequireExactContractAwareReview(ContractAwarePreparationBinding expected, JsonElement supplied, string digest)
    {
        if (digest != expected.Digest() || CanonicalJson.Hash(supplied).Value != expected.Digest())
        {
            throw new InvalidOperationException("D6 preparation review does not match the exact reconstructed binding.");
        }
    }

    [Fact]
    public void Contract_aware_preparation_preserves_oracle_and_uses_distinct_stable_identities()
    {
        var positive = ReviewContractAwareScenario("positive");
        var negative = ReviewContractAwareScenario("negative-history-persistence");
        Assert.NotEqual(BoundedDraftHash, ContractAwareDraftId);
        Assert.NotEqual(positive.RequestId, negative.RequestId);
        Assert.NotEqual(Sha256Hex.Of(BoundedDraftHash + ":positive").Value[..32], positive.RequestId);
        Assert.NotEqual(Sha256Hex.Of(BoundedDraftHash + ":negative-history-persistence").Value[..32], negative.RequestId);
        Assert.NotEqual(positive.SpecificationContentSha256, negative.SpecificationContentSha256);
        Assert.NotEqual(positive.OutlineSha256, negative.OutlineSha256);
        Assert.NotEqual(positive.TemplateProjectId, negative.TemplateProjectId);
        Assert.NotEqual(positive.RequestId, positive.TemplateProjectId);
        Assert.NotEqual(positive.TemplatePlanSha256, negative.TemplatePlanSha256);
        Assert.Equal(positive.TemplatePlanSha256, ReviewContractAwareScenario("positive").TemplatePlanSha256);
        Assert.Equal(positive.RequestId, ReviewContractAwareScenario("positive").RequestId);
        Assert.Equal(positive.Outline.TestStrategy, negative.Outline.TestStrategy);
        Assert.Equal(positive.Outline.Tasks.SelectMany(t => t.AcceptanceCriteria), negative.Outline.Tasks.SelectMany(t => t.AcceptanceCriteria));
        Assert.Equal("ChecksPassedNotVerified", positive.ExpectedOutcome);
        Assert.Empty(positive.DeliberateFailureCriteria);
        Assert.Equal("TestsFailed", negative.ExpectedOutcome);
        Assert.Equal(new[] { "history:2", "history:3" }, negative.DeliberateFailureCriteria);
        Assert.Contains("intentionally keep history in memory only, with no persistence across reload or restart", negative.Specification);
        Assert.All(negative.Outline.Tasks, task =>
        {
            Assert.Contains(ContractAwareNegativeTaskControl, task.Description);
            Assert.InRange(task.Description.Length, 12, 600);
        });
        Assert.Throws<InvalidOperationException>(() => ReviewContractAwareScenario("unknown"));
    }

    [Fact]
    public void Contract_aware_preparation_binding_refuses_tampered_review_and_old_identity()
    {
        var hash = new string('a', 64);
        var prior = new BoundedCommissionBinding("test", new string('b', 40), BoundedDraftHash, hash, hash, hash,
            hash, hash, hash, hash, JsonSerializer.SerializeToElement(new { coder = "qwen2.5-coder:14b" }), HexId.New(), HexId.New());
        var binding = CreateContractAwareBinding(new string('c', 40), prior, hash, hash, hash);
        JsonElement Element(ContractAwarePreparationBinding value) => JsonSerializer.SerializeToElement(value, CandidatePreparationJson);
        RequireExactContractAwareReview(binding, Element(binding), binding.Digest());
        foreach (var altered in new[]
        {
            binding with { DraftId = BoundedDraftHash },
            binding with { Commit = prior.Commit },
            binding with { ConsumedBindingSha256 = hash },
            binding with { D5EvidenceSha256 = new string('f', 64) },
            binding with { PriorLedgerSha256 = new string('f', 64) },
            binding with { BinderPinsSha256 = new string('f', 64) },
            binding with { ModelPins = JsonSerializer.SerializeToElement(new { Coder = "other" }) },
            binding with { MaximumModelAttemptsPerTask = 4 },
            binding with { MaximumActualGenerations = 3 },
            binding with { MaximumRepairAdmissions = 1 },
            binding with { Scenarios = [binding.Scenarios[1], binding.Scenarios[0]] },
            binding with { Scenarios = [binding.Scenarios[0] with { Outline = binding.Scenarios[0].Outline with { TestStrategy = ["Tampered"] } }, binding.Scenarios[1]] },
        })
        {
            Assert.Throws<InvalidOperationException>(() => RequireExactContractAwareReview(binding, Element(altered), altered.Digest()));
            Assert.Throws<InvalidOperationException>(() => RequireExactContractAwareReview(binding, Element(altered), binding.Digest()));
        }

        Assert.Throws<InvalidOperationException>(() => RequireExactContractAwareReview(binding, Element(binding), prior.Digest()));
    }

    [Theory]
    [InlineData("positive")]
    [InlineData("negative-history-persistence")]
    public async Task Contract_aware_preparation_admission_is_closed_even_with_fabricated_grant(string scenario)
    {
        const string model = "qwen2.5-coder:14b";
        using var isolated = TestHost.Open();
        var review = ReviewContractAwareScenario(scenario);
        var planned = await CreateActualCandidatePlanAsync(isolated.Services, scenario, model, Token,
            boundedRequestId: review.RequestId, contractAware: true);
        Assert.Equal(ImplementationPlanStatus.Approved, planned.Plan.Status);
        Assert.Equal(review.OutlineSha256, CanonicalJson.Hash(planned.Plan.Outline).Value);
        Assert.Equal(Specification.ComputeHash(planned.Project, planned.Plan.SpecificationVersion, review.Specification).Value,
            planned.Plan.SpecificationSha256);
        Assert.Equal(BuildCandidatePlanning(planned.Project, model, review.Specification, review.Outline,
            DateTimeOffset.UnixEpoch).Plan.PlanSha256, planned.Plan.PlanSha256);
        var store = isolated.Services.GetRequiredService<IEngineeringStore>();
        Task<EngineeringRunState> Admit(EngineeringAdmission admission) =>
            Task.FromResult(EngineeringRunState.Admit(admission.Planning, model, DateTimeOffset.UtcNow));
        var grant = new BoundedGenerationAdmission(new string('a', 64), ContractAwareDraftId, scenario,
            review.RequestId, planned.Project.Value, planned.Plan.PlanSha256, model);
        await Assert.ThrowsAsync<DomainException>(() => store.AdmitAsync(planned.Project, Admit, Token));
        await Assert.ThrowsAsync<DomainException>(() => store.AdmitAsync(planned.Project, Admit, Token, grant));
        await Assert.ThrowsAsync<DomainException>(() => store.AdmitAsync(planned.Project, Admit, Token,
            grant with { DraftSha256 = BoundedDraftHash, CommissionBindingSha256 = FailedBoundedBinding }));
        var contexts = isolated.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await contexts.CreateDbContextAsync(Token);
        Assert.False(await db.EngineeringRuns.AnyAsync(row => row.ProjectId == planned.Project, Token));
        Assert.False(await db.InferenceLeases.AnyAsync(row => row.ProjectId == planned.Project, Token));
        Assert.False(await db.ActivityEvents.AnyAsync(row => row.ProjectId == planned.Project &&
            row.Kind == "BoundedGenerationAdmitted", Token));
    }
}
