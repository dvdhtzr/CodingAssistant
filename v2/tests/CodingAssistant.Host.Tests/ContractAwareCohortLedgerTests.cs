using System.Text.Json;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    // Model-free prototype for the next adapter's durable slots. The owner-local preparation
    // never constructs this writer and never prints a commissioning confirmation. The host
    // deliberately refuses ALL D6 generation until the actual adapter is separately validated.
    private sealed class ContractAwareCommissionLedger(string directory)
    {
        private readonly BoundedCommissionLedger writer = new(directory);

        public bool Consumed => writer.Consumed;

        public static string Confirmation(ContractAwarePreparationBinding binding) =>
            "AUTHORIZE V8 CONTRACT-AWARE COHORT " + binding.Digest();

        public void Claim(ContractAwarePreparationBinding expected, JsonElement review, string reviewDigest, string confirmation)
        {
            RequireExactContractAwareReview(expected, review, reviewDigest);
            if (expected.Version != ContractAwareVersion || expected.DraftId != ContractAwareDraftId ||
                confirmation != Confirmation(expected))
            {
                throw new InvalidOperationException("Exact D6 confirmation required.");
            }

            PrivateDataDirectory.Ensure(writer.DirectoryPath);
            if (Consumed)
            {
                throw new IOException("D6 authority already consumed.");
            }

            writer.WriteOnce("commission.claim", new { Binding = expected, Confirmation = confirmation });
        }

        public void Reserve(ContractAwarePreparationBinding binding, string scenario, string requestId, ImplementationPlan plan)
        {
            var claim = Path.Combine(writer.DirectoryPath, "commission.claim");
            PrivateDataDirectory.ValidateFile(claim);
            using var document = JsonDocument.Parse(File.ReadAllBytes(claim));
            RequireExactContractAwareReview(binding, document.RootElement.GetProperty("binding"), binding.Digest());
            if (Field(document.RootElement, "confirmation") != Confirmation(binding))
            {
                throw new InvalidOperationException("D6 claim mismatch.");
            }

            var review = binding.Scenarios.SingleOrDefault(item => item.Scenario == scenario)
                ?? throw new InvalidOperationException("Unknown D6 scenario.");
            if (requestId != review.RequestId || plan.Status != ImplementationPlanStatus.Approved ||
                plan.Model != Field(binding.ModelPins, "coder") || plan.Revision != 1 || plan.SpecificationVersion != 1 ||
                plan.SpecificationSha256 != Specification.ComputeHash(plan.ProjectId, plan.SpecificationVersion, review.Specification).Value ||
                CanonicalJson.Hash(plan.Outline).Value != review.OutlineSha256 ||
                plan.PlanSha256 != CanonicalJson.Hash(new
                {
                    schemaVersion = ImplementationPlan.SchemaVersion,
                    projectId = plan.ProjectId.Value,
                    revision = plan.Revision,
                    specificationVersion = plan.SpecificationVersion,
                    specificationSha256 = plan.SpecificationSha256,
                    architectureSha256 = plan.ArchitectureSha256,
                    model = plan.Model,
                    outline = plan.Outline,
                }).Value)
            {
                throw new InvalidOperationException("Plan or scenario does not match the D6 review.");
            }

            // The negative slot cannot be reserved unless the positive slot has been bound.
            // Actual commissioning must additionally require a fresh successful diagnostic,
            // provenance and mapping proposal before it can reach this method for the negative.
            if (scenario == "negative-history-persistence")
            {
                var positive = Path.Combine(writer.DirectoryPath, "positive.admission");
                if (!File.Exists(positive))
                {
                    throw new InvalidOperationException("Positive admission required first.");
                }

                PrivateDataDirectory.ValidateFile(positive);
                using var preceding = JsonDocument.Parse(File.ReadAllBytes(positive));
                if (Field(preceding.RootElement, "bindingSha256") != binding.Digest() ||
                    Field(preceding.RootElement, "projectId") == plan.ProjectId.Value)
                {
                    throw new InvalidOperationException("Distinct sequential D6 project identities required.");
                }
            }

            writer.WriteOnce(scenario + ".admission", new
            {
                BindingSha256 = binding.Digest(),
                Scenario = scenario,
                RequestId = requestId,
                ProjectId = plan.ProjectId.Value,
                plan.PlanSha256,
                Generation = 1,
            });
        }
    }

    [Fact]
    public async Task Contract_aware_preparation_slots_refuse_wrong_identity_order_and_replay()
    {
        const string model = "qwen2.5-coder:14b";
        var hash = new string('a', 64);
        var prior = new BoundedCommissionBinding("test", new string('b', 40), BoundedDraftHash, hash, hash, hash,
            hash, hash, hash, hash, JsonSerializer.SerializeToElement(new { coder = model }), HexId.New(), HexId.New());
        var binding = CreateContractAwareBinding(new string('c', 40), prior, hash, hash, hash);
        var review = JsonSerializer.SerializeToElement(binding, CandidatePreparationJson);
        var confirmation = ContractAwareCommissionLedger.Confirmation(binding);
        var positive = binding.Scenarios[0];
        var negative = binding.Scenarios[1];
        var first = await CreateActualCandidatePlanAsync(host.Services, positive.Scenario, model, Token,
            boundedRequestId: positive.RequestId, contractAware: true);
        var second = await CreateActualCandidatePlanAsync(host.Services, negative.Scenario, model, Token,
            boundedRequestId: negative.RequestId, contractAware: true);
        var directory = Path.Combine(Path.GetTempPath(), "ca-d6-" + HexId.New());
        PrivateDataDirectory.Ensure(directory);
        try
        {
            var ledger = new ContractAwareCommissionLedger(directory);
            Assert.Throws<InvalidOperationException>(() => ledger.Claim(binding, review, binding.Digest(), prior.Confirmation()));
            Assert.False(ledger.Consumed);
            ledger.Claim(binding, review, binding.Digest(), confirmation);
            var reopened = new ContractAwareCommissionLedger(directory);
            Assert.True(reopened.Consumed);
            Assert.Throws<IOException>(() => reopened.Claim(binding, review, binding.Digest(), confirmation));
            Assert.Throws<InvalidOperationException>(() => reopened.Reserve(binding, negative.Scenario, negative.RequestId, second.Plan));
            Assert.Throws<InvalidOperationException>(() => reopened.Reserve(binding, positive.Scenario, prior.PositiveRequestId, first.Plan));
            Assert.Throws<InvalidOperationException>(() => reopened.Reserve(binding, positive.Scenario, positive.RequestId, second.Plan));
            Assert.Throws<InvalidOperationException>(() => reopened.Reserve(binding with { Commit = prior.Commit }, positive.Scenario,
                positive.RequestId, first.Plan));
            reopened.Reserve(binding, positive.Scenario, positive.RequestId, first.Plan);
            Assert.Throws<IOException>(() => reopened.Reserve(binding, positive.Scenario, positive.RequestId, first.Plan));
            Assert.Throws<InvalidOperationException>(() => reopened.Reserve(binding, negative.Scenario, negative.RequestId, first.Plan));
            reopened.Reserve(binding, negative.Scenario, negative.RequestId, second.Plan);
            Assert.Throws<IOException>(() => new ContractAwareCommissionLedger(directory).Reserve(binding,
                negative.Scenario, negative.RequestId, second.Plan));

            var tornDirectory = Path.Combine(directory, "torn");
            PrivateDataDirectory.Ensure(tornDirectory);
            File.WriteAllBytes(Path.Combine(tornDirectory, "commission.claim"), []);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Path.Combine(tornDirectory, "commission.claim"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var torn = new ContractAwareCommissionLedger(tornDirectory);
            Assert.True(torn.Consumed);
            Assert.Throws<IOException>(() => torn.Claim(binding, review, binding.Digest(), confirmation));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
