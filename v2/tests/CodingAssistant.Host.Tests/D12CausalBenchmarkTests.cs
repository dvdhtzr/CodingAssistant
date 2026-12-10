using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public async Task D12_4_frozen_blind_benchmark_manifest()
    {
        var validationPath = Environment.GetEnvironmentVariable("CA_V8_D12_4_FROZEN_READBACK");
        var directory = Environment.GetEnvironmentVariable("CA_V8_D12_4_BENCHMARK_DIRECTORY");
        if (string.IsNullOrEmpty(validationPath) && string.IsNullOrEmpty(directory))
        {
            return;
        }

        Assert.False(string.IsNullOrEmpty(validationPath));
        Assert.False(string.IsNullOrEmpty(directory));
        var validationHash = BoundedHash(validationPath!);
        var validation = await ReadValidationAsync(validationPath!, Token);
        Assert.Equal("6f3e23b9a91d6052572dae090728cb06bd39205d", Field(validation, "commit"));
        Assert.Equal("V8_D12_ACTUAL_CAUSAL_READBACK_PASS", Field(validation, "marker"));
        Assert.Equal("Passed", Field(validation, "status"));
        Assert.True(validation.GetProperty("historicalAuthorizationConsumed").GetBoolean());
        var packetPath = Field(validation, "reviewPacket");
        var packetHash = BoundedHash(packetPath);
        Assert.Equal(Field(validation, "reviewPacketSha256"), packetHash);
        var packet = await ReadBoundedJsonAsync(packetPath, Token);
        Assert.Equal("8e582b159e72b8400321e691a214e30a8ab9e4602d5f611958d0e465032bce3a", Field(packet, "entrySha256"));
        var context = packet.GetProperty("context").Deserialize<InvestigationEvidenceContext>(CandidatePreparationJson)!;
        var assertions = packet.GetProperty("assertions").Deserialize<BehavioralAssertionProjection>(CandidatePreparationJson)!;
        Assert.Equal("daa86cd617eb7b10ac8dedf6b5f92c006954ef5890dca292e7658edc114c78fa", context.Digest());
        var criteria = packet.GetProperty("criteria").EnumerateArray().ToArray();
        Assert.Equal(7, criteria.Length);
        var reviewer = new CausalReviewIdentity("benchmark-size-fixture", Sha256Hex.Of("benchmark-size-fixture-v1").Value);
        var cases = new List<CausalBenchmarkCase>();
        var omittedCriteria = new List<string>();
        foreach (var criterion in criteria)
        {
            var id = Field(criterion, "criterionId");
            var pair = CausalBenchmarkControls.Build(packetHash, context, assertions, id);
            if (pair.Count == 0)
            {
                omittedCriteria.Add(id);
                continue;
            }

            Assert.Equal(2, pair.Count);
            Assert.Equal(pair.Select(c => c.Digest()), CausalBenchmarkControls.Build(packetHash, context, assertions, id)
                .Select(c => c.Digest()));
            var positive = Assert.Single(pair, c => c.Labels.All(l => l.ExpectedDisposition == "SupportedWithLimitations"));
            var negative = Assert.Single(pair, c => c.Labels.All(l => l.ExpectedDisposition != "SupportedWithLimitations"));
            Assert.Equal(positive.Labels.Select(l => l.ObligationSha256), negative.Labels.Select(l => l.ObligationSha256));
            cases.AddRange(pair);
        }

        Assert.NotEmpty(cases);
        Assert.Equal(cases.Count, cases.Select(c => c.Digest()).Distinct(StringComparer.Ordinal).Count());
        var labels = cases.SelectMany(c => c.Labels).ToArray();
        foreach (var category in new[] { "PrimaryConditional", "CausalDirection", "RuntimeOverclaim", "CounterevidenceScope" })
        {
            Assert.Contains(labels, l => l.Category == category && l.ExpectedDisposition == "SupportedWithLimitations");
            Assert.Contains(labels, l => l.Category == category && l.ExpectedDisposition != "SupportedWithLimitations");
        }

        var entries = cases.OrderBy(c => c.Digest(), StringComparer.Ordinal).Select(test =>
        {
            var prepared = CausalReviewerBenchmark.Prepare(test, context, assertions, reviewer);
            Assert.DoesNotContain("expectedDisposition", prepared.Prompt.UserMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(test.Digest(), prepared.Prompt.UserMessage, StringComparison.Ordinal);
            return new
            {
                caseSha256 = test.Digest(),
                test.CriterionId,
                rawReviewSha256 = Sha256Hex.Of(test.RawReview).Value,
                test.Author,
                test.Labels,
                syntheticPromptUtf8Bytes = prepared.InputUtf8Bytes,
                prepared.RequiredVerdicts,
            };
        }).ToArray();
        Assert.Equal(validationHash, BoundedHash(validationPath!));
        Assert.Equal(packetHash, BoundedHash(packetPath));
        // Only private label metadata, not model payloads or historical source,
        // is exported. Reconstruct the exact reviews from the frozen packet.
        var workspace = Path.GetFullPath(directory!);
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        new BoundedCommissionLedger(workspace).WriteOnce("benchmark-manifest.json", new
        {
            stage = "PreparedForIndependentLabelReview",
            retainedReadbackSha256 = validationHash,
            reviewPacketSha256 = packetHash,
            contextSha256 = context.Digest(),
            assertionProjectionSha256 = assertions.ProjectionSha256,
            caseCount = entries.Length,
            labelledClaims = labels.Length,
            omittedCriteria,
            cases = entries,
            labelsOwnerApproved = false,
            modelTokenBudgetQualified = false,
            actualInferenceAuthorized = false,
            newActualInferenceRequested = false,
            generatedSourceExecuted = false,
            repairAuthorized = false,
            executionEnabled = false,
            semanticSufficiencyEstablished = false,
        });
    }

    [Fact]
    public async Task D12_4_owner_reviewer_budget_screening()
    {
        var inventoryPath = Environment.GetEnvironmentVariable("CA_V8_D12_4_REVIEWER_INVENTORY");
        var validationPath = Environment.GetEnvironmentVariable("CA_V8_D12_4_FROZEN_READBACK");
        var manifestPath = Environment.GetEnvironmentVariable("CA_V8_D12_4_BENCHMARK_MANIFEST");
        var output = Environment.GetEnvironmentVariable("CA_V8_D12_4_BUDGET_DIRECTORY");
        if (string.IsNullOrEmpty(inventoryPath) && string.IsNullOrEmpty(output))
        {
            return;
        }

        Assert.False(string.IsNullOrEmpty(inventoryPath));
        Assert.False(string.IsNullOrEmpty(validationPath));
        Assert.False(string.IsNullOrEmpty(manifestPath));
        Assert.False(string.IsNullOrEmpty(output));
        var inventoryHash = BoundedHash(inventoryPath!);
        var manifestHash = BoundedHash(manifestPath!);
        var validationHash = BoundedHash(validationPath!);
        var inventory = await ReadBoundedJsonAsync(inventoryPath!, Token);
        var manifest = await ReadBoundedJsonAsync(manifestPath!, Token);
        var validation = await ReadValidationAsync(validationPath!, Token);
        Assert.Equal("PreparedForIndependentLabelReview", Field(manifest, "stage"));
        Assert.Equal(validationHash, Field(manifest, "retainedReadbackSha256"));
        Assert.Equal(manifestHash, Field(inventory, "benchmarkManifestSha256"));
        var packetPath = Field(validation, "reviewPacket");
        var packetHash = BoundedHash(packetPath);
        Assert.Equal(packetHash, Field(manifest, "reviewPacketSha256"));
        Assert.Equal(packetHash, Field(validation, "reviewPacketSha256"));
        var packet = await ReadBoundedJsonAsync(packetPath, Token);
        var context = packet.GetProperty("context").Deserialize<InvestigationEvidenceContext>(CandidatePreparationJson)!;
        var assertions = packet.GetProperty("assertions").Deserialize<BehavioralAssertionProjection>(CandidatePreparationJson)!;
        Assert.Equal(Field(manifest, "contextSha256"), context.Digest());
        Assert.Equal(Field(manifest, "assertionProjectionSha256"), assertions.ProjectionSha256);
        var cases = context.FailedCriteria.SelectMany(c => CausalBenchmarkControls.Build(packetHash, context, assertions,
            c.CriterionId)).OrderBy(c => c.Digest(), StringComparer.Ordinal).ToArray();
        Assert.Equal(manifest.GetProperty("caseCount").GetInt32(), cases.Length);
        Assert.Equal(cases.Select(c => c.Digest()), manifest.GetProperty("cases").EnumerateArray()
            .Select(c => Field(c, "caseSha256")));
        var fixtureReviewer = new CausalReviewIdentity("benchmark-size-fixture", Sha256Hex.Of("benchmark-size-fixture-v1").Value);
        foreach (var (test, entry) in cases.Zip(manifest.GetProperty("cases").EnumerateArray()))
        {
            Assert.Equal(Field(entry, "rawReviewSha256"), Sha256Hex.Of(test.RawReview).Value);
            Assert.Equal(CanonicalJson.Hash(test.Labels), CanonicalJson.Hash(entry.GetProperty("labels")));
            var prepared = CausalReviewerBenchmark.Prepare(test, context, assertions, fixtureReviewer);
            Assert.Equal(entry.GetProperty("syntheticPromptUtf8Bytes").GetInt32(), prepared.InputUtf8Bytes);
            Assert.Equal(entry.GetProperty("requiredVerdicts").GetInt32(), prepared.RequiredVerdicts);
        }

        var legacyBudgetPath = Environment.GetEnvironmentVariable("CA_V8_D12_4_LEGACY_BUDGET");
        var compact = !string.IsNullOrEmpty(legacyBudgetPath);
        var compactBudgetPath = Environment.GetEnvironmentVariable("CA_V8_D12_4_COMPACT_BUDGET");
        var aliased = !string.IsNullOrEmpty(compactBudgetPath);
        Assert.True(!aliased || compact);
        var compactBudgetHash = aliased ? BoundedHash(compactBudgetPath!) : null;
        var legacyBudgetHash = compact ? BoundedHash(legacyBudgetPath!) : null;
        var models = inventory.GetProperty("models").EnumerateArray().ToArray();
        Assert.InRange(models.Length, 0, 64);
        var rows = new List<object>();
        var legacyRows = new List<object>();
        var compactRows = new List<object>();
        foreach (var model in models)
        {
            if (!model.GetProperty("eligibleForScreening").GetBoolean())
            {
                continue;
            }

            var name = Field(model, "name");
            var digest = Field(model, "digest");
            Assert.True(Sha256Hex.IsValid(digest));
            var advertised = model.GetProperty("advertisedContextTokens");
            long? contextTokens = advertised.ValueKind == JsonValueKind.Null ? null : advertised.GetInt64();
            var reviewer = new CausalReviewIdentity("benchmark-reviewer", digest);
            object ModelRow(bool useCompact, bool useAliases = false)
            {
                var budgets = cases.Select(test =>
                {
                    var assignment = IndependentCausalAdjudication.Prepare(context, assertions, test.CriterionId,
                        test.RawReview, test.Author, reviewer);
                    var estimate = CausalReviewerBudget.Estimate(assignment, contextTokens, useCompact, useAliases);
                    var prompt = CausalReviewerBenchmark.Prepare(test, context, assertions, reviewer, useCompact, useAliases);
                    Assert.Equal(prompt.InputUtf8Bytes, estimate.PromptUtf8Bytes);
                    Assert.Equal(prompt.RequiredVerdicts, estimate.RequiredVerdicts);
                    if (useAliases)
                    {
                        var previous = CausalReviewerBudget.Estimate(assignment, contextTokens, compact: true);
                        Assert.True(estimate.PromptUtf8Bytes < previous.PromptUtf8Bytes);
                        Assert.True(estimate.ExampleResponseUtf8Bytes < previous.ExampleResponseUtf8Bytes);
                        Assert.Equal(previous.RequiredVerdicts, estimate.RequiredVerdicts);
                        Assert.True(estimate.PlanningContextTokens < previous.PlanningContextTokens);
                    }
                    else if (useCompact)
                    {
                        var original = CausalReviewerBudget.Estimate(assignment, contextTokens);
                        Assert.True(estimate.PromptUtf8Bytes < original.PromptUtf8Bytes);
                        Assert.Equal(original.RequiredVerdicts, estimate.RequiredVerdicts);
                        Assert.Equal(original.ExampleResponseUtf8Bytes, estimate.ExampleResponseUtf8Bytes);
                        Assert.True(estimate.PlanningContextTokens < original.PlanningContextTokens);
                    }

                    return new
                    {
                        caseSha256 = test.Digest(),
                        promptSha256 = prompt.Prompt.Digest(),
                        estimate,
                    };
                }).ToArray();
                return new
                {
                    name,
                    digest,
                    advertisedContextTokens = contextTokens,
                    largestPromptUtf8Bytes = budgets.Max(b => b.estimate.PromptUtf8Bytes),
                    largestEstimatedOutputTokens = budgets.Max(b => b.estimate.EstimatedOutputTokens),
                    largestPlanningContextTokens = budgets.Max(b => b.estimate.PlanningContextTokens),
                    allWithinAdvertisedEstimate = budgets.All(b => b.estimate.Status == "WithinAdvertisedContextEstimate"),
                    cases = budgets,
                };
            }

            rows.Add(ModelRow(compact, aliased));
            if (aliased)
            {
                compactRows.Add(ModelRow(true));
            }

            if (compact)
            {
                legacyRows.Add(ModelRow(false));
            }
        }

        if (compact)
        {
            var previous = await ReadBoundedJsonAsync(legacyBudgetPath!, Token);
            Assert.Equal("MetadataOnlyReviewerScreening", Field(previous, "stage"));
            Assert.Equal(inventoryHash, Field(previous, "inventorySha256"));
            Assert.Equal(manifestHash, Field(previous, "benchmarkManifestSha256"));
            Assert.Equal(validationHash, Field(previous, "retainedReadbackSha256"));
            Assert.Equal(packetHash, Field(previous, "reviewPacketSha256"));
            Assert.NotEmpty(rows);
            Assert.Equal(CanonicalJson.Hash(legacyRows), CanonicalJson.Hash(previous.GetProperty("models")));
            Assert.Equal(legacyBudgetHash, BoundedHash(legacyBudgetPath!));
        }

        if (aliased)
        {
            var previous = await ReadBoundedJsonAsync(compactBudgetPath!, Token);
            Assert.Equal("CompactMetadataOnlyReviewerScreening", Field(previous, "stage"));
            Assert.Equal(legacyBudgetHash, Field(previous, "legacyBudgetSha256"));
            Assert.Equal(inventoryHash, Field(previous, "inventorySha256"));
            Assert.Equal(manifestHash, Field(previous, "benchmarkManifestSha256"));
            Assert.Equal(validationHash, Field(previous, "retainedReadbackSha256"));
            Assert.Equal(packetHash, Field(previous, "reviewPacketSha256"));
            Assert.Equal(CanonicalJson.Hash(compactRows), CanonicalJson.Hash(previous.GetProperty("models")));
            Assert.Equal(compactBudgetHash, BoundedHash(compactBudgetPath!));
        }

        Assert.Equal(inventoryHash, BoundedHash(inventoryPath!));
        Assert.Equal(manifestHash, BoundedHash(manifestPath!));
        Assert.Equal(validationHash, BoundedHash(validationPath!));
        Assert.Equal(packetHash, BoundedHash(packetPath));
        var workspace = Path.GetFullPath(output!);
        Assert.False(Directory.Exists(workspace));
        PrivateDataDirectory.Ensure(workspace);
        new BoundedCommissionLedger(workspace).WriteOnce("reviewer-budget.json", new
        {
            stage = aliased ? "AliasedMetadataOnlyReviewerScreening" :
                compact ? "CompactMetadataOnlyReviewerScreening" : "MetadataOnlyReviewerScreening",
            compactBudgetSha256 = compactBudgetHash,
            legacyBudgetSha256 = legacyBudgetHash,
            inventorySha256 = inventoryHash,
            benchmarkManifestSha256 = manifestHash,
            retainedReadbackSha256 = validationHash,
            reviewPacketSha256 = packetHash,
            models = rows,
            modelTokenBudgetQualified = false,
            labelsOwnerApproved = false,
            actualInferenceAuthorized = false,
            newActualInferenceRequested = false,
            generatedSourceExecuted = false,
            repairAuthorized = false,
            executionEnabled = false,
            semanticSufficiencyEstablished = false,
        });
    }
}
