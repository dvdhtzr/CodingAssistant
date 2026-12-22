using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class HostStepTests
{
    private static CommunicationContext Scope()
    {
        var hash = Sha256Hex.Of("fixture").Value;
        return new(ProjectId.New(), HexId.New(), "notes-page", 1, AgentRole.TechnicalLead, hash, hash, 1, hash, HexId.New());
    }

    [Theory]
    [InlineData(ReviewStanding.Needed, ReviewStanding.Needed, "ReviewRequested,ReviewRequested", false)]
    [InlineData(ReviewStanding.Clean, ReviewStanding.Needed, "ReviewRequested", true)]
    [InlineData(ReviewStanding.Needed, ReviewStanding.HasFindings, "ReviewRequested,BlockerRaised", false)]
    [InlineData(ReviewStanding.HasFindings, ReviewStanding.Clean, "BlockerRaised", false)]
    [InlineData(ReviewStanding.Clean, ReviewStanding.Clean, "CompletionRequested", true)]
    [InlineData(ReviewStanding.Running, ReviewStanding.Clean, "BlockerRaised", false)]
    [InlineData(ReviewStanding.Running, ReviewStanding.Needed, "ReviewRequested", false)]
    public void Evidence_decides_the_steps_and_whether_the_model_is_needed(ReviewStanding lead, ReviewStanding qa, string kinds, bool only)
    {
        var steps = HostStep.Allowed(lead, qa, continuation: false);

        Assert.Equal(kinds.Split(','), steps.Select(s => s.Kind));
        Assert.Equal(only ? steps[0] : null, HostStep.Only(lead, qa, continuation: false));
    }

    [Theory]
    [InlineData(ReviewStanding.HasFindings, ReviewStanding.Needed, true, false)]
    [InlineData(ReviewStanding.Clean, ReviewStanding.HasFindings, true, true)]
    [InlineData(ReviewStanding.Needed, ReviewStanding.Running, false, false)]
    public void Only_a_finished_review_cannot_be_requested_again(ReviewStanding lead, ReviewStanding qa, bool leadRefused, bool qaRefused)
    {
        var finished = FinishedReviews.Of(lead, qa);

        Assert.Equal(leadRefused, FinishedReviews.RequestedAgain(Request("LeadSoftwareEngineer"), finished));
        Assert.Equal(qaRefused, FinishedReviews.RequestedAgain(Request("QaEngineer"), finished));
        Assert.False(FinishedReviews.RequestedAgain(new("ProductOwner", "BlockerRaised", "Decide."), finished));

        static CommunicationDraft Request(string role) => new("ProductOwner", "ReviewRequested", "Review it.", RequestedRole: role);
    }

    [Fact]
    public void Host_can_never_request_a_repair_and_a_continuation_returns_to_the_owner()
    {
        foreach (var lead in Enum.GetValues<ReviewStanding>())
        {
            foreach (var qa in Enum.GetValues<ReviewStanding>())
            {
                Assert.All(HostStep.Allowed(lead, qa, false), s => Assert.NotEqual("RepairRequested", s.Kind));
                Assert.Equal("BlockerRaised", Assert.Single(HostStep.Allowed(lead, qa, true)).Kind);
                Assert.Null(HostStep.Only(lead, qa, true));
            }
        }
    }

    [Fact]
    public void Host_reason_is_part_of_the_saved_hash_and_absent_from_model_messages()
    {
        var step = HostStep.Allowed(ReviewStanding.Needed, ReviewStanding.Clean, false)[0];
        var chosen = step.Propose(Scope(), HostStepReasons.OnlyStep);
        var model = chosen with { HostReason = null };

        Assert.True(chosen.IsValid());
        Assert.True(model.IsValid());
        Assert.False((chosen with { HostReason = "Invented" }).IsValid());
        Assert.NotEqual(CanonicalJson.Hash(chosen).Value, CanonicalJson.Hash(model).Value);
        // Older saved messages have no such field, so their hashes stay the same.
        Assert.Equal(CanonicalJson.Hash(new { model.Context, model.To, model.Draft }).Value, CanonicalJson.Hash(model).Value);
        Assert.DoesNotContain("HostReason", JsonSerializer.Serialize(model), StringComparison.Ordinal);
        Assert.Throws<DomainException>(() => step.Propose(Scope(), "Invented"));
    }

    [Fact]
    public void Model_reply_cannot_claim_to_be_a_host_choice()
    {
        const string reply = """{"toAgent":"ProductOwner","kind":"BlockerRaised","summary":"Need help.","hostReason":"OnlyAllowedStep"}""";

        Assert.Throws<DomainException>(() => new CommunicationSubmission(HexId.New(), 1, Scope(), HexId.New(), reply).Parse());
    }
}
