using CodingAssistant.Agents;
using CodingAssistant.Agents.Planning;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class TechnicalLeadReorganizationAgentTests
{
    private static ImplementationWorkItem Task(string id, params string[] dependsOn) =>
        new(id, "Title " + id, "Description " + id, dependsOn, ["Criterion " + id]);

    private static readonly WorkPlanGraph Graph =
        WorkPlanGraph.Initial(new("Approved summary.", [Task("t1"), Task("t2", "t1"), Task("t3")], ["Test strategy."], []));

    private const string ValidReply =
        """{"baseRevision":0,"rationale":"Run the independent task first.","operations":[{"kind":"SetPriority","packageId":"t3","priority":1}]}""";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static AgentPipeline Pipeline(ScriptedInvoker invoker) => new(invoker, NullLogger<AgentPipeline>.Instance);

    private static TechnicalLeadReorganizationRequest Request() =>
        new(ProjectId.New(), "qwen3-coder:30b", Graph, "work-plan:1");

    [Fact]
    public async Task Malformed_reply_is_retried_with_a_correction_and_the_valid_reply_is_returned()
    {
        var invoker = new ScriptedInvoker("not json", ValidReply);

        var reply = await new TechnicalLeadReorganizationAgent(Pipeline(invoker)).ProposeAsync(Request(), Token);

        Assert.Equal(ValidReply, reply);
        Assert.Equal(2, invoker.Calls.Count);
        var retry = invoker.Calls[1].Messages;
        Assert.Equal(AgentSpeaker.User, retry[^1].Speaker);
        Assert.DoesNotContain("not json", string.Join("\n", retry.Select(m => m.Text)));
    }

    [Fact]
    public async Task Reply_that_stays_malformed_is_rejected_after_the_attempt_limit_and_nothing_is_returned()
    {
        var invoker = new ScriptedInvoker("not json", "{}", "[]");

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new TechnicalLeadReorganizationAgent(Pipeline(invoker)).ProposeAsync(Request(), Token));

        Assert.Equal((ErrorCode.ModelOutputRejected, TechnicalLeadReorganizationAgent.MaxAttempts),
            (error.Error, invoker.Calls.Count));
    }
}
