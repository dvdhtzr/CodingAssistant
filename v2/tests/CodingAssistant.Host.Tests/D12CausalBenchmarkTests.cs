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
}
