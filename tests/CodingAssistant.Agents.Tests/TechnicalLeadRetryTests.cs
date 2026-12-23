using System.Text.Json;
using CodingAssistant.Agents.Planning;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class TechnicalLeadRetryTests
{
    private const string Valid =
        """{"toAgent":"ProductOwner","kind":"ReviewRequested","summary":"Inspect current source.","requestedRole":"LeadSoftwareEngineer"}""";

    private static readonly string Digest = Sha256Hex.Of("model").Value;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("private nonsense", "not exactly one JSON object")]
    [InlineData("""{"toAgent":"QaEngineer","kind":"Recommendation","summary":"private text"}""", "\"toAgent\" must be")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"Escalate","summary":"private text"}""", "To escalate, use \"BlockerRaised\"")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"ReviewRequested","summary":"private text"}""", "\"ReviewRequested\" needs")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"ReviewRequested","summary":"private text","requestedRole":"SoftwareEngineer"}""", "\"ReviewRequested\" needs", false)]
    [InlineData("""{"toAgent":"ProductOwner","kind":"RepairRequested","summary":"private text"}""", "\"RepairRequested\" needs")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"BlockerRaised","summary":"private text","requestedRole":"QaEngineer"}""", "Leave out \"requestedRole\"")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"Recommendation","summary":"private\ntext"}""", "\"summary\" must be one line")]
    [InlineData("""{"toAgent":"ProductOwner","kind":"Recommendation","summary":"private text","replyTo":4}""", "Use only the fields")]
    public async Task Each_retry_says_what_was_wrong_without_repeating_the_reply(string rejected, string reason, bool retried = true)
    {
        var invoker = new Script(rejected, Valid);

        var submission = await Agent(invoker).ProposeAsync(Request(), Token);

        if (!retried)
        {
            // Any known role is a valid request today; only independent reviewers are dispatched.
            Assert.Equal(rejected, submission.RawReply);
            Assert.Single(invoker.Calls);
            return;
        }

        Assert.Equal(Valid, submission.RawReply);
        Assert.Equal(invoker.Leases[1], submission.LeaseId);
        Assert.Equal(2, invoker.Calls.Count);
        Assert.Equal(invoker.Calls[0].ReferenceId, invoker.Calls[1].ReferenceId);
        var correction = invoker.Calls[1].Messages[^1];
        Assert.Equal(AgentSpeaker.User, correction.Speaker);
        Assert.Contains(reason, correction.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("private", correction.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_finished_review_is_not_requested_again_and_the_reply_format_offers_only_open_ones()
    {
        const string blocker = """{"toAgent":"ProductOwner","kind":"BlockerRaised","summary":"The owner decides."}""";
        var invoker = new Script(Valid.Replace("Inspect", "private", StringComparison.Ordinal), blocker);
        var request = Request() with { FinishedReviews = [AgentRole.LeadSoftwareEngineer] };

        Assert.Equal(blocker, (await Agent(invoker).ProposeAsync(request, Token)).RawReply);

        var correction = invoker.Calls[1].Messages[^1].Text;
        Assert.Contains("already finished", correction, StringComparison.Ordinal);
        Assert.Contains("\"ReviewRequested\" for \"QaEngineer\", \"BlockerRaised\", \"RepairRequested\"", correction, StringComparison.Ordinal);
        Assert.DoesNotContain("private", correction, StringComparison.Ordinal);
        Assert.Contains("Never request that review again", invoker.Calls[0].Policy, StringComparison.Ordinal);
        Assert.Equal(["QaEngineer"], ReviewRoles(invoker.Calls[0]));

        // Always refused: the host then takes its own step.
        var stubborn = new Script(Valid, Valid, Valid, blocker);
        Assert.Equal(ErrorCode.ModelOutputRejected, (await Assert.ThrowsAsync<DomainException>(() =>
            Agent(stubborn).ProposeAsync(request, Token))).Error);

        var both = new Script(blocker);
        await Agent(both).ProposeAsync(request with { FinishedReviews = [AgentRole.LeadSoftwareEngineer, AgentRole.QaEngineer] }, Token);
        Assert.Empty(ReviewRoles(both.Calls[0]));

        var open = new Script(Valid);
        Assert.Equal(Valid, (await Agent(open).ProposeAsync(Request(), Token)).RawReply);
        Assert.Equal(["LeadSoftwareEngineer", "QaEngineer"], ReviewRoles(open.Calls[0]));
    }

    [Fact]
    public async Task Reply_format_allows_a_requested_role_only_where_it_belongs()
    {
        var invoker = new Script(Valid);
        await Agent(invoker).ProposeAsync(Request(), Token);

        var shapes = invoker.Calls[0].ResponseSchema!.Value.GetProperty("anyOf").EnumerateArray().ToArray();
        Assert.Equal(AgentCommunication.Kinds.Except(["FindingRaised", "FindingChallenged"]).Order(), shapes.SelectMany(Kinds).Order());
        Assert.All(shapes, shape =>
        {
            Assert.False(shape.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(Kinds(shape).Any(k => k is "ReviewRequested" or "RepairRequested"),
                shape.GetProperty("required").EnumerateArray().Any(p => p.GetString() == "requestedRole"));
        });
    }

    private static string[] Kinds(JsonElement shape) => Texts(shape, "kind");

    private static string[] ReviewRoles(AgentCall call) =>
        [.. call.ResponseSchema!.Value.GetProperty("anyOf").EnumerateArray().Where(s => Kinds(s).Contains("ReviewRequested"))
            .SelectMany(s => Texts(s, "requestedRole"))];

    private static string[] Texts(JsonElement shape, string property) =>
        [.. shape.GetProperty("properties").GetProperty(property).GetProperty("enum").EnumerateArray().Select(v => v.GetString()!)];

    [Fact]
    public async Task Transport_rejections_are_retried_and_three_failures_stop()
    {
        var recovered = new Script(ErrorCode.ModelOutputTruncated, ErrorCode.ModelThinkingOnly, Valid);
        Assert.Equal(Valid, (await Agent(recovered).ProposeAsync(Request(), Token)).RawReply);
        Assert.Contains("too long", recovered.Calls[1].Messages[^1].Text, StringComparison.Ordinal);
        Assert.Contains("only reasoning", recovered.Calls[2].Messages[^1].Text, StringComparison.Ordinal);

        var failing = new Script("a", "b", "c", Valid);
        var error = await Assert.ThrowsAsync<DomainException>(() => Agent(failing).ProposeAsync(Request(), Token));
        Assert.Equal(ErrorCode.ModelOutputRejected, error.Error);
        Assert.Equal(TechnicalLeadCommunicationAgent.MaxAttempts, failing.Calls.Count);
    }

    [Fact]
    public async Task Lost_authority_or_an_unavailable_model_is_never_retried()
    {
        var unavailable = new Script(ErrorCode.LocalModelUnavailable, Valid);
        Assert.Equal(ErrorCode.LocalModelUnavailable, (await Assert.ThrowsAsync<DomainException>(() =>
            Agent(unavailable).ProposeAsync(Request(), Token))).Error);
        Assert.Single(unavailable.Calls);

        // Authority is rechecked before every attempt, not only the first.
        var checks = 0;
        var revoked = new Script("bad", Valid);
        Assert.Equal(ErrorCode.DelegationNotAuthorized, (await Assert.ThrowsAsync<DomainException>(() =>
            Agent(revoked).ProposeAsync(Request() with
            {
                RequireCurrentAsync = _ => ++checks == 1 ? Task.CompletedTask
                    : throw new DomainException(ErrorCode.DelegationNotAuthorized),
            }, Token))).Error);
        Assert.Equal(2, checks);
    }

    private static TechnicalLeadCommunicationAgent Agent(Script invoker) =>
        new(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance));

    private static TechnicalLeadCommunicationRequest Request()
    {
        var hash = Sha256Hex.Of("fixture").Value;
        return new(HexId.New(), 1, new CommunicationContext(ProjectId.New(), HexId.New(), "notes-page", 1,
            AgentRole.TechnicalLead, hash, hash, 1, hash, HexId.New()), "qwen2.5-coder:14b", Digest, "{}");
    }

    /// <summary>Plays back replies (text) and transport failures (error codes) in order.</summary>
    private sealed class Script(params object[] steps) : IAgentInvoker, IReceiptBoundAgentInvoker
    {
        public List<AgentCall> Calls { get; } = [];

        public List<string> Leases { get; } = [];

        public Task<string> InvokeAsync(AgentCall call, CancellationToken cancellation) =>
            throw new InvalidOperationException("A decision must be bound to an exact lease.");

        public async Task<AcceptedAgentReply> InvokeBoundAsync(AgentCall call, string expectedModelDigest,
            CancellationToken cancellation, Func<CancellationToken, Task>? requireCurrent = null)
        {
            Assert.Equal(Digest, expectedModelDigest);
            Calls.Add(call);
            Leases.Add(HexId.New());
            if (requireCurrent is not null)
            {
                await requireCurrent(cancellation);
            }

            return steps[Calls.Count - 1] is string text
                ? new AcceptedAgentReply(text, Leases[^1], expectedModelDigest, Sha256Hex.Of(text).Value)
                : throw new DomainException((ErrorCode)steps[Calls.Count - 1]);
        }
    }
}
