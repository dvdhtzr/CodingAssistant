using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public async Task D12_4_frozen_actual_causal_readback_and_structured_projection()
    {
        var validationPath = Environment.GetEnvironmentVariable("CA_V8_D12_4_FROZEN_READBACK");
        if (string.IsNullOrEmpty(validationPath))
        {
            return;
        }

        var validationHash = BoundedHash(validationPath);
        var validation = await ReadValidationAsync(validationPath, Token);
        Assert.Equal("6f3e23b9a91d6052572dae090728cb06bd39205d", Field(validation, "commit"));
        Assert.Equal("Passed", Field(validation, "status"));
        Assert.Equal("V8_D12_ACTUAL_CAUSAL_READBACK_PASS", Field(validation, "marker"));
        const string entryHash = "8e582b159e72b8400321e691a214e30a8ab9e4602d5f611958d0e465032bce3a";
        Assert.Equal(entryHash, Field(validation, "entryBindingSha256"));
        Assert.True(validation.GetProperty("historicalAuthorizationConsumed").GetBoolean());
        var packetPath = Field(validation, "reviewPacket");
        var packetHash = BoundedHash(packetPath);
        Assert.Equal(Field(validation, "reviewPacketSha256"), packetHash);
        var packet = await ReadBoundedJsonAsync(packetPath, Token);
        Assert.Equal(entryHash, Field(packet, "entrySha256"));
        Assert.Equal("AwaitingIndependentSemanticAdjudication", Field(packet, "stage"));
        foreach (var flag in new[] { "newActualInferenceRequested", "generatedSourceExecuted", "repairAuthorized",
            "executionEnabled", "runtimeQualified", "productAccepted" })
        {
            Assert.False(validation.GetProperty(flag).GetBoolean());
            Assert.False(packet.GetProperty(flag).GetBoolean());
        }

        Assert.False(packet.GetProperty("semanticSufficiencyEstablished").GetBoolean());
        var context = packet.GetProperty("context").Deserialize<InvestigationEvidenceContext>(CandidatePreparationJson)!;
        var assertions = packet.GetProperty("assertions").Deserialize<BehavioralAssertionProjection>(CandidatePreparationJson)!;
        Assert.Equal("daa86cd617eb7b10ac8dedf6b5f92c006954ef5890dca292e7658edc114c78fa", context.Digest());
        var criteria = packet.GetProperty("criteria").EnumerateArray().ToArray();
        Assert.Equal(7, criteria.Length);
        Assert.Equal(context.FailedCriteria.Select(c => c.CriterionId).Order(StringComparer.Ordinal),
            criteria.Select(c => Field(c, "criterionId")).Order(StringComparer.Ordinal));
        var graphs = new List<CausalReasoningSnapshot>();
        var receipts = new HashSet<string>(StringComparer.Ordinal);
        var ready = 0;
        foreach (var criterion in criteria)
        {
            var id = Field(criterion, "criterionId");
            var retained = criterion.GetProperty("rounds").EnumerateArray().Select(round =>
            {
                var receipt = Field(round, "receiptSha256");
                Assert.True(receipts.Add(receipt));
                var reply = round.GetProperty("reply");
                return new CausalRetainedRound(
                    Field(round.GetProperty("selection"), "assignmentSha256"), receipt,
                    Field(reply, "responseSha256"), Field(reply, "text"));
            }).ToArray();
            var read = CausalInvestigationReadbackService.Review(context, assertions, id, retained);
            Assert.Equal(Field(criterion, "readbackSha256"), read.Digest());
            Assert.Equal(Field(criterion, "status"), read.Status);
            Assert.Null(read.NextAssignment);
            Assert.False(read.SemanticSufficiencyEstablished);
            if (read.Status == "AwaitingIndependentSemanticReview")
            {
                ready++;
            }

            var graph = StructuredCausalReasoning.Capture(context, assertions, id);
            Assert.Equal(graph.Digest(), StructuredCausalReasoning.Capture(context, assertions, id).Digest());
            Assert.All(graph.Nodes.Concat(graph.Counterevidence), node =>
                Assert.Contains(read.Observations, o => o.ObservationSha256 == node.ObservationSha256));
            // Historical selection-only replies are frozen regression negatives for
            // the new semantic contract, not new inference admissions.
            foreach (var round in retained)
            {
                Assert.Throws<CodingAssistant.Domain.DomainException>(() =>
                    StructuredCausalReviewProtocol.Review(context, assertions, id, round.RawResponse));
            }

            Assert.False(graph.SemanticSufficiencyEstablished);
            Assert.False(graph.ExecutionEnabled);
            graphs.Add(graph);
        }

        Assert.Equal(packet.GetProperty("acceptedRounds").GetInt32(), receipts.Count);
        Assert.Equal(validation.GetProperty("acceptedRounds").GetInt32(), receipts.Count);
        Assert.Equal(packet.GetProperty("selectionCompleteCriteria").GetInt32(), ready);
        Assert.Equal(packet.GetProperty("exhaustedCriteria").GetInt32(), criteria.Length - ready);
        Assert.Contains(graphs.SelectMany(g => g.Edges), e => e.Relationship == "MayLeaveGuardStateEmpty");
        Assert.Contains(graphs.SelectMany(g => g.Edges), e => e.Relationship == "MayBlockDownstreamRead");
        Assert.Contains(graphs.SelectMany(g => g.Nodes), n => n.Kind == "EmptyWriteBeforeCallAndTemplateRead");
        Assert.Contains(graphs.SelectMany(g => g.Nodes), n => n.Kind == "NegativeSentinelBeforeNonnegativeGuard");
        Assert.Equal(3, graphs.SelectMany(g => g.Counterevidence).Select(n => n.Subject)
            .Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(validationHash, BoundedHash(validationPath));
        Assert.Equal(packetHash, BoundedHash(packetPath));
    }
}
