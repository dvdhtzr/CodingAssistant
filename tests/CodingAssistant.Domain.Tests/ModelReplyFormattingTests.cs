using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class ModelReplyFormattingTests
{
    private const string Review =
        """{"toAgent":"ProductOwner","kind":"ReviewRequested","summary":"Inspect the source.","requestedRole":"QaEngineer"}""";

    private static CommunicationProposal Parse(string reply)
    {
        var hash = Sha256Hex.Of("fixture").Value;
        var context = new CommunicationContext(ProjectId.New(), HexId.New(), "notes-page", 1, AgentRole.TechnicalLead,
            hash, hash, 1, hash, HexId.New());
        return new CommunicationSubmission(HexId.New(), 1, context, HexId.New(), reply).Parse();
    }

    [Theory]
    [InlineData(Review)]
    [InlineData("\n```json\n" + Review + "\n```\n")]
    [InlineData("""{"ToAgent":"productowner","KIND":"reviewrequested","Summary":"Inspect the source.","RequestedRole":"qaengineer"}""")]
    [InlineData("""{"toAgent":"Product Owner","kind":"review_requested","summary":"Inspect the source.","requestedRole":"QA-Engineer"}""")]
    public void Harmless_formatting_reads_as_the_same_message(string reply)
    {
        var proposal = Parse(reply);

        Assert.Equal(AgentRole.ProductOwner, proposal.To);
        Assert.Equal(new CommunicationDraft("ProductOwner", "ReviewRequested", "Inspect the source.", RequestedRole: "QaEngineer"),
            proposal.Draft);
    }

    [Theory]
    [InlineData("No JSON here.")]
    [InlineData("I decline. A request would have been " + Review + " but I am not making it.")]
    [InlineData("I decline this example:\n```json\n" + Review + "\n```")]
    [InlineData("```json\n" + Review + "\n```\nI am not making this request.")]
    [InlineData("```json\nNot this: " + Review + "\n```")]
    [InlineData("```json\n" + Review)]
    [InlineData("} reversed {")]
    [InlineData("[" + Review + "," + Review + "]")]
    [InlineData(Review + " or " + Review)]
    [InlineData("""{"toAgent":"ProductOwner","kind":"Recommendation","Kind":"BlockerRaised","summary":"Two kinds."}""")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"Recommendation","summary":"Extra authority.","approved":true}""")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"Escalate","summary":"Not a kind."}""")]
    [InlineData("""{"toAgent":"QaEngineer","kind":"Recommendation","summary":"Not the hub."}""")]
    [InlineData("""{"toAgent":"ProductOwner","kind":null,"summary":"No kind."}""")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"RepairRequested","summary":"Wrong role.","requestedRole":"QaEngineer"}""")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"Recommendation","summary":7}""")]
    public void Content_checks_stay_strict(string reply) => Assert.Throws<DomainException>(() => Parse(reply));

    [Fact]
    public void Classification_names_ignore_letter_case_but_nothing_else()
    {
        const string reply = """
            {"Classification":"needs verification","Rationale":"Inspect the static evidence.","RootCauseHypothesis":"The listing may be stale."}
            """;

        Assert.Equal("NeedsVerification", DelegatedTriageReply.ReadDraft(reply).Classification);
        Assert.Equal("Verified", DelegatedTriageReply.ReadDraft(reply.Replace("needs verification", "Verified", StringComparison.Ordinal)).Classification);
        Assert.Throws<DomainException>(() => DelegatedTriageReply.ReadDraft("I would not classify it as " + reply));
    }
}
