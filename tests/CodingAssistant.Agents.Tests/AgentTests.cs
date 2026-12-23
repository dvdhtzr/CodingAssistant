using System.Collections.Concurrent;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Agents.Planning;
using CodingAssistant.Agents.ProductOwner;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Collaboration;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

/// <summary>Returns queued answers (or throws queued errors) and records each call.</summary>
internal sealed class ScriptedInvoker(params object[] script) : IAgentInvoker
{
    private readonly Queue<object> _script = new(script);

    public List<AgentCall> Calls { get; } = [];

    public Task<string> InvokeAsync(AgentCall call, CancellationToken cancellation)
    {
        Calls.Add(call);
        return _script.Dequeue() switch
        {
            string text => Task.FromResult(text),
            ErrorCode code => Task.FromException<string>(new DomainException(code)),
            _ => throw new InvalidOperationException(),
        };
    }
}

public sealed class ProductOwnerContractTests
{
    private static readonly ProductOwnerRequest Request =
        new(ProjectId.New(), "qwen2.5-coder:14b", "Build notes", [], "interview:1");

    private static readonly string Spec = "# Spec\n" + new string('x', 300);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (ProductOwnerAgent Agent, ScriptedInvoker Invoker) Agent(params object[] script)
    {
        var invoker = new ScriptedInvoker(script);
        return (new ProductOwnerAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance)), invoker);
    }

    [Fact]
    public async Task Malformed_reply_gets_one_correction()
    {
        var (agent, invoker) = Agent("not json at all", """{"message":"Who are the users?","readyForSpecification":false}""");

        var reply = await agent.AskAsync(Request, Token);

        Assert.Equal("Who are the users?", reply.Message);
        Assert.Equal(InterviewQuestionQuality.Correction, invoker.Calls[1].Messages[^1].Text);
    }

    [Fact]
    public async Task Second_malformed_reply_is_rejected()
    {
        var (agent, _) = Agent("{}", "{}");

        Assert.Equal(ErrorCode.ModelOutputRejected, (await Assert.ThrowsAsync<DomainException>(() => agent.AskAsync(Request, Token))).Error);
    }

    [Fact]
    public async Task Repeating_an_answered_question_twice_falls_back_to_readiness()
    {
        var interview = new Interview(Request.ProjectId, null, [], []);
        interview.CommitTurn(0, null, Request.Model, new InterviewReply("Which devices should the notes app support offline?", false),
            DateTimeOffset.UtcNow);
        interview.CommitTurn(1, "Phones", Request.Model, new InterviewReply("Anything else important about this?", false), DateTimeOffset.UtcNow);
        const string repeat = """{"message":"Which devices should the notes app support offline?","readyForSpecification":false}""";
        var (agent, _) = Agent(repeat, repeat);

        var reply = await agent.AskAsync(Request with { Transcript = interview.Messages }, Token);

        Assert.Equal(InterviewQuestionQuality.RepetitionFallback, reply);
    }

    [Fact]
    public void Plain_question_is_accepted_but_never_claims_readiness() =>
        Assert.False(ProductOwnerAgent.ParseInterviewReply("Who will use the notes app day to day?").ReadyForSpecification);

    [Fact]
    public void Fenced_json_with_options_is_parsed()
    {
        var reply = ProductOwnerAgent.ParseInterviewReply(
            "```json\n{\"message\":\"Who is the audience?\",\"readyForSpecification\":false," +
            "\"choice\":{\"kind\":\"multiple\",\"options\":[\"Personal use\",\"Small team\"]}}\n```");

        Assert.Equal((ChoiceKind.Multiple, 2), (reply.Choice!.Kind, reply.Choice.Options.Count));
    }

    [Theory]
    [InlineData("<thinking>Who?</thinking>")]
    [InlineData("[\"Who?\"]")]
    [InlineData("thinking about it... who?")]
    public void Reasoning_or_code_like_text_is_rejected(string text) =>
        Assert.Throws<DomainException>(() => ProductOwnerAgent.ParseInterviewReply(text));

    [Fact]
    public async Task Truncated_draft_gets_one_correction_and_the_request_ends_with_the_draft_instruction()
    {
        var (agent, invoker) = Agent(ErrorCode.ModelOutputTruncated, Spec);

        var draft = await agent.DraftSpecificationAsync(Request, Token);

        Assert.Equal(Spec.Trim(), draft);
        Assert.Equal(ProductOwnerContracts.DraftRequest, invoker.Calls[0].Messages[^1].Text);
        Assert.Equal(ProductOwnerContracts.DraftCorrection, invoker.Calls[1].Messages[^1].Text);
        Assert.Equal(AgentPurpose.Specification, invoker.Calls[0].Purpose);
    }

    [Fact]
    public async Task Thinking_only_draft_is_not_retried()
    {
        var (agent, invoker) = Agent(ErrorCode.ModelThinkingOnly, Spec);

        await Assert.ThrowsAsync<DomainException>(() => agent.DraftSpecificationAsync(Request, Token));
        Assert.Single(invoker.Calls);
    }

    [Fact]
    public async Task Skill_instructions_follow_the_policy_as_advisory_context()
    {
        var (agent, invoker) = Agent("""{"message":"Who are the users?","readyForSpecification":false}""");

        await agent.AskAsync(Request with { SkillInstructions = "SKILL TEXT" }, Token);

        var policy = invoker.Calls[0].Policy;
        Assert.StartsWith(ProductOwnerContracts.InterviewPolicy, policy);
        Assert.EndsWith(ProductOwnerContracts.SkillContextHeader + "\nSKILL TEXT", policy);
    }
}

public sealed class AgentInvokerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Call_runs_through_the_gate_with_identity_and_policy_and_no_tools()
    {
        var leases = new MemoryLeases();
        var chat = new CapturingChatClient("an answer");
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(chat), new DigestCatalog());
        var call = new AgentCall(ProjectId.New(), AgentRole.ProductOwner, AgentPurpose.Interview, "qwen2.5-coder:14b",
            "interview:1", null, "THE POLICY", [new AgentMessage(AgentSpeaker.User, "objective")]);

        var text = await invoker.InvokeAsync(call, Token);

        Assert.Equal("an answer", text);
        Assert.Contains("Role: Product Owner", chat.Instructions);
        Assert.EndsWith("THE POLICY", chat.Instructions);
        Assert.True(chat.Tools is null or { Count: 0 });
        Assert.Equal(InferenceLeaseState.ResponseAccepted, Assert.Single(leases.States.Values));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Only_a_call_with_its_own_schema_asks_the_provider_for_one(bool own)
    {
        var chat = new CapturingChatClient("an answer");
        var invoker = new AgentInvoker(Gate(new MemoryLeases()), new FixedFactory(chat), new DigestCatalog());
        var schema = System.Text.Json.JsonSerializer.SerializeToElement(new { type = "object" });
        await invoker.InvokeAsync(new AgentCall(ProjectId.New(), AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer,
            "qwen3.5:9b", "fixture", null, "THE POLICY", [new AgentMessage(AgentSpeaker.User, "source")])
        {
            ResponseSchema = own ? schema : null,
        }, Token);

        Assert.EndsWith("THE POLICY", chat.Instructions);
        Assert.Equal(own ? """{"type":"object"}""" : null, (chat.Format as ChatResponseFormatJson)?.Schema?.GetRawText());
    }

    [Fact]
    public async Task Operational_round_links_to_the_exact_admitted_lease()
    {
        var leases = new MemoryLeases();
        var observations = new NullActivity();
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(new CapturingChatClient("an answer")),
            new DigestCatalog(), observer);
        var trace = new AgentTraceContext(Guid.NewGuid().ToString("N"), 1, 1);
        var call = new AgentCall(ProjectId.New(), AgentRole.SoftwareEngineer, AgentPurpose.SoftwareEngineer,
            "qwen2.5-coder:14b", "fixture", null, "private policy", [new AgentMessage(AgentSpeaker.User, "private input")])
        {
            Trace = trace,
        };

        var answer = await invoker.InvokeAsync(call, Token);

        Assert.Equal("an answer", answer);
        var lease = Assert.Single(leases.States);
        Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.Value);
        var observed = Assert.Single(observations.Events);
        Assert.Equal(trace.InvocationId, observed.ReferenceId);
        using var payload = System.Text.Json.JsonDocument.Parse(observed.PayloadJson);
        Assert.Equal("LeaseLinked", payload.RootElement.GetProperty("stage").GetString());
        Assert.Equal(lease.Key, payload.RootElement.GetProperty("leaseId").GetString());
        Assert.DoesNotContain("private", observed.PayloadJson, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actual_transport_observation_matches_serialized_messages_and_provider_counters(bool rejected)
    {
        var leases = new MemoryLeases();
        var observations = new NullActivity();
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var response = System.Text.Json.JsonSerializer.Serialize(new
        {
            done = true,
            done_reason = rejected ? "length" : "private-reason",
            prompt_eval_count = 23,
            eval_count = 5,
            total_duration = 9000L,
            load_duration = "private-malformed",
            prompt_eval_duration = 0L,
            eval_duration = -1L,
            message = new { content = "private-answer", thinking = "private-thinking" },
        });
        using var handler = new OllamaChatClientTests.RecordingHandler(System.Net.HttpStatusCode.OK, response);
        using var chat = new OllamaChatClient("qwen2.5-coder:14b", AgentPurpose.SoftwareEngineer,
            NullLogger<OllamaChatClient>.Instance, handler);
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(chat), new DigestCatalog(), observer);
        var trace = new AgentTraceContext(Guid.NewGuid().ToString("N"), 1, 1);
        var call = new AgentCall(ProjectId.New(), AgentRole.SoftwareEngineer, AgentPurpose.SoftwareEngineer,
            "qwen2.5-coder:14b", "fixture", null, "private-policy", [new AgentMessage(AgentSpeaker.User, "private-input")])
        {
            Trace = trace,
        };

        if (rejected)
        {
            var error = await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(call, Token));
            Assert.Equal(ErrorCode.ModelOutputTruncated, error.Error);
        }
        else
        {
            Assert.Equal("private-answer", await invoker.InvokeAsync(call, Token));
        }

        var lease = Assert.Single(leases.States);
        Assert.Equal(rejected ? InferenceLeaseState.Stopped : InferenceLeaseState.ResponseAccepted, lease.Value);
        Assert.Equal(2, observations.Events.Count);
        var observation = observations.Events[1];
        Assert.Equal(trace.InvocationId, observation.ReferenceId);
        Assert.DoesNotContain("private-", observation.PayloadJson, StringComparison.Ordinal);
        Assert.True(observation.PayloadJson.Length <= ActivityEvent.MaxPayloadLength);
        using var observed = System.Text.Json.JsonDocument.Parse(observation.PayloadJson);
        using var wire = System.Text.Json.JsonDocument.Parse(handler.Body!);
        var root = observed.RootElement;
        Assert.Equal("ProviderObserved", root.GetProperty("stage").GetString());
        Assert.Equal(lease.Key, root.GetProperty("leaseId").GetString());
        var metadata = root.GetProperty("provider");
        var sent = wire.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        var manifest = metadata.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(sent.Length, manifest.Length);
        Assert.Equal("system", manifest[0].GetProperty("role").GetString());
        for (var i = 0; i < sent.Length; i++)
        {
            Assert.Equal(sent[i].GetProperty("role").GetString(), manifest[i].GetProperty("role").GetString());
            Assert.Equal(sent[i].GetProperty("content").GetString()!.Length, manifest[i].GetProperty("characters").GetInt32());
        }

        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(handler.Body!), metadata.GetProperty("requestBytes").GetInt32());
        Assert.Equal(rejected ? "AnswerRejected" : "AnswerReturned", metadata.GetProperty("outcome").GetString());
        Assert.Equal(200, metadata.GetProperty("httpStatus").GetInt32());
        var completion = metadata.GetProperty("completion");
        Assert.True(completion.GetProperty("done").GetBoolean());
        Assert.Equal(rejected ? "length" : "other", completion.GetProperty("doneReason").GetString());
        Assert.Equal(23, completion.GetProperty("promptEvalCount").GetInt32());
        Assert.Equal(5, completion.GetProperty("evalCount").GetInt32());
        Assert.Equal(9000L, completion.GetProperty("totalDuration").GetInt64());
        Assert.Equal(0L, completion.GetProperty("promptEvalDuration").GetInt64());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, completion.GetProperty("loadDuration").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, completion.GetProperty("evalDuration").ValueKind);
    }

    [Fact]
    public async Task Blank_answer_is_rejected_and_the_lease_stopped()
    {
        var leases = new MemoryLeases();
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(new CapturingChatClient("  ")), new DigestCatalog());
        var call = new AgentCall(ProjectId.New(), AgentRole.ProductOwner, AgentPurpose.Interview, "qwen2.5-coder:14b",
            "interview:1", null, "P", [new AgentMessage(AgentSpeaker.User, "objective")]);

        await Assert.ThrowsAsync<DomainException>(() => invoker.InvokeAsync(call, Token));

        Assert.Equal(InferenceLeaseState.Stopped, Assert.Single(leases.States.Values));
    }

    [Fact]
    public async Task Technical_lead_communication_uses_exact_accepted_lease_and_pinned_digest()
    {
        const string model = "qwen2.5-coder:14b";
        const string raw = """{"toAgent":"ProductOwner","kind":"ReviewRequested","summary":"Inspect current source.","requestedRole":"LeadSoftwareEngineer"}""";
        var leases = new MemoryLeases();
        var chat = new CapturingChatClient(raw);
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(chat), new DigestCatalog());
        var agent = new TechnicalLeadCommunicationAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance));
        var hash = Sha256Hex.Of("fixture").Value;
        var scope = new CommunicationContext(ProjectId.New(), HexId.New(), "notes-page", 1, AgentRole.TechnicalLead,
            hash, hash, 1, hash, HexId.New());
        var request = new TechnicalLeadCommunicationRequest(HexId.New(), 1, scope, model,
            Sha256Hex.Of("digest:" + model).Value, "{}");

        var submission = await agent.ProposeAsync(request, Token);

        Assert.Equal(scope, submission.Context);
        Assert.Equal(raw, submission.RawReply);
        Assert.Equal(AgentRole.ProductOwner, submission.Parse().To);
        Assert.Equal("LeadSoftwareEngineer", submission.Parse().Draft.RequestedRole);
        var accepted = Assert.Single(leases.States);
        Assert.Equal(submission.LeaseId, accepted.Key);
        Assert.Equal(InferenceLeaseState.ResponseAccepted, accepted.Value);
        Assert.True(chat.Tools is null or { Count: 0 });

        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            agent.ProposeAsync(request with { ModelDigest = Sha256Hex.Of("wrong model").Value }, Token));
        Assert.Equal(ErrorCode.LocalModelUnavailable, refused.Error);
        Assert.Contains(InferenceLeaseState.Stopped, leases.States.Values);
    }

    [Theory]
    [InlineData(AgentRole.ProductOwner, AgentPurpose.Interview, "product-owner.interview", AgentObservationOperation.ProductOwnerInterview)]
    [InlineData(AgentRole.ProductOwner, AgentPurpose.Specification, "product-owner.specification", AgentObservationOperation.ProductOwnerSpecification)]
    [InlineData(AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, "technical-lead.reorganize", AgentObservationOperation.TechnicalLeadReorganization)]
    [InlineData(AgentRole.SoftwareEngineer, AgentPurpose.DraftPlan, "draft.manifest", AgentObservationOperation.DraftManifest)]
    [InlineData(AgentRole.SoftwareEngineer, AgentPurpose.DraftFile, "draft.file", AgentObservationOperation.DraftFile)]
    [InlineData(AgentRole.SoftwareEngineer, AgentPurpose.HtmlPreview, "html.preview", AgentObservationOperation.HtmlPreview)]
    [InlineData(AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, "repair.recheck", AgentObservationOperation.RepairRecheck)]
    [InlineData(AgentRole.QaEngineer, AgentPurpose.QaEngineer, "repair.recheck", AgentObservationOperation.RepairRecheck)]
    [InlineData(AgentRole.SolutionArchitect, AgentPurpose.Architecture, "solution-architect.recommendation", AgentObservationOperation.SolutionArchitectRecommendation)]
    [InlineData(AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, "technical-lead.plan", AgentObservationOperation.TechnicalLeadPlan)]
    [InlineData(AgentRole.SoftwareEngineer, AgentPurpose.SoftwareEngineer, "software-engineer.repair", AgentObservationOperation.SoftwareEngineerRepair)]
    [InlineData(AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, "lead-review.file", AgentObservationOperation.LeadFileReview)]
    [InlineData(AgentRole.QaEngineer, AgentPurpose.QaEngineer, "qa-review.file", AgentObservationOperation.QaFileReview)]
    public async Task Ao4_pipeline_records_six_roles_without_expanding_capture(AgentRole role, AgentPurpose purpose,
        string name, AgentObservationOperation operation)
    {
        var observations = new NullActivity();
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var invoker = new ScriptedInvoker("rejected private answer", "accepted private answer");
        var pipeline = new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer,
            roleCoverage: new RoleObservationCoverage());
        var contract = new AgentContract<string>(name, 2, (text, attempt) =>
            Task.FromResult<AgentVerdict<string>>(attempt == 1
                ? new AgentVerdict<string>.Retry("private correction")
                : new AgentVerdict<string>.Accept(text)), (_, _) => Task.FromResult<string?>(null));
        var call = new AgentCall(ProjectId.New(), role, purpose, "qwen2.5-coder:14b",
            "private reference", null, "private policy", [new(AgentSpeaker.User, "private input")]);

        Assert.Equal("accepted private answer", await pipeline.RunAsync(contract, call, Token));

        Assert.Equal(2, invoker.Calls.Count);
        Assert.All(invoker.Calls, round => Assert.True(round.Trace!.ObservationHealth.CaptureSuppressed));
        Assert.Single(invoker.Calls.Select(round => round.Trace!.InvocationId).Distinct());
        Assert.Equal(new[] { 1, 2 }, invoker.Calls.Select(round => round.Trace!.Round));
        var stages = new List<string>();
        foreach (var row in observations.Events)
        {
            Assert.Equal(ActivityActors.From(role), row.Actor);
            Assert.DoesNotContain("private", row.PayloadJson, StringComparison.Ordinal);
            using var payload = System.Text.Json.JsonDocument.Parse(row.PayloadJson);
            stages.Add(payload.RootElement.GetProperty("stage").GetString()!);
            var identity = payload.RootElement.GetProperty("operation");
            Assert.Equal(operation.ToString(), identity.GetProperty("id").GetString());
            Assert.Equal("Pipeline", identity.GetProperty("path").GetString());
            Assert.Equal(2, identity.GetProperty("maxAttempts").GetInt32());
            Assert.Equal(0, identity.GetProperty("maxConsultations").GetInt32());
            Assert.Equal(Sha256Hex.Of(AgentRoster.Instructions(role) + "\n" + call.Policy).Value,
                identity.GetProperty("policySha256").GetString());
            Assert.Equal(Sha256Hex.Of(call.ReferenceId).Value, identity.GetProperty("referenceSha256").GetString());
        }

        Assert.Equal("InvocationStarted", stages[0]);
        Assert.Contains("ValidationRejected", stages);
        Assert.Contains("CorrectionAppended", stages);
        Assert.Equal("CandidateAccepted", stages[^1]);
        Assert.DoesNotContain("ProviderObserved", stages);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ao4_direct_round_does_not_claim_candidate_validation(bool rejected)
    {
        var leases = new MemoryLeases();
        var observations = new NullActivity();
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(new CapturingChatClient("private answer")),
            new DigestCatalog(), observer, roleCoverage: new RoleObservationCoverage());
        const string model = "qwen2.5-coder:14b";
        var call = new AgentCall(ProjectId.New(), AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, model,
            "private reference", null, "private policy", [new(AgentSpeaker.User, "private input")])
        {
            ObservationOperation = AgentObservationOperation.TechnicalLeadCommunication,
        };
        var digest = Sha256Hex.Of(rejected ? "wrong digest" : "digest:" + model).Value;
        if (rejected)
        {
            Assert.Equal(ErrorCode.LocalModelUnavailable, (await Assert.ThrowsAsync<DomainException>(() =>
                invoker.InvokeBoundAsync(call, digest, Token))).Error);
        }
        else
        {
            Assert.Equal("private answer", (await invoker.InvokeBoundAsync(call, digest, Token)).Text);
        }

        Assert.Null(call.Trace);
        Assert.Equal(4, observations.Events.Count);
        Assert.Single(observations.Events.Select(row => row.ReferenceId).Distinct());
        var stages = new List<string>();
        foreach (var row in observations.Events)
        {
            Assert.Equal(ActivityActor.TechnicalLead, row.Actor);
            Assert.DoesNotContain("private", row.PayloadJson, StringComparison.Ordinal);
            using var payload = System.Text.Json.JsonDocument.Parse(row.PayloadJson);
            stages.Add(payload.RootElement.GetProperty("stage").GetString()!);
            var identity = payload.RootElement.GetProperty("operation");
            Assert.Equal("TechnicalLeadCommunication", identity.GetProperty("id").GetString());
            Assert.Equal("DirectRound", identity.GetProperty("path").GetString());
        }

        Assert.Equal(new[] { "InvocationStarted", "RoundStarted", "LeaseLinked",
            rejected ? "InvocationStopped" : "TransportReturned" }, stages);
        Assert.DoesNotContain("CandidateAccepted", stages);
        Assert.Equal(rejected ? InferenceLeaseState.Stopped : InferenceLeaseState.ResponseAccepted,
            Assert.Single(leases.States.Values));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    public async Task Ao4_optional_observation_does_not_change_pipeline_or_direct_acceptance(bool enabled,
        bool failWrite, bool failHint)
    {
        var observations = new NullActivity { FailWrite = failWrite, FailHint = failHint };
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var leases = new MemoryLeases();
        var coverage = enabled ? new RoleObservationCoverage() : null;
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(new CapturingChatClient("answer")),
            new DigestCatalog(), observer, roleCoverage: coverage);
        var pipeline = new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer, roleCoverage: coverage);
        const string model = "qwen2.5-coder:14b";
        var call = new AgentCall(ProjectId.New(), AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, model,
            "private reference", null, "private policy", [new(AgentSpeaker.User, "private input")])
        {
            ObservationOperation = AgentObservationOperation.TechnicalLeadCommunication,
        };
        var contract = new AgentContract<string>("technical-lead.plan", 1,
            (text, _) => Task.FromResult<AgentVerdict<string>>(new AgentVerdict<string>.Accept(text)),
            (_, _) => Task.FromResult<string?>(null));

        Assert.Equal("answer", await pipeline.RunAsync(contract, call, Token));
        Assert.Equal("answer", (await invoker.InvokeBoundAsync(call, Sha256Hex.Of("digest:" + model).Value, Token)).Text);
        Assert.Equal(2, leases.States.Count);
        Assert.All(leases.States.Values, state => Assert.Equal(InferenceLeaseState.ResponseAccepted, state));
        Assert.Null(call.Trace);
        if (!enabled)
        {
            Assert.Equal(0, observations.AppendAttempts);
            Assert.Equal(0, observations.NotifyAttempts);
        }
        else if (failWrite)
        {
            Assert.Equal(2, observations.AppendAttempts);
            Assert.Equal(0, observations.NotifyAttempts);
            Assert.Empty(observations.Events);
        }
        else
        {
            Assert.Equal(9, observations.Events.Count);
            Assert.Equal(failHint ? 2 : 9, observations.NotifyAttempts);
            Assert.All(observations.Events, row => Assert.DoesNotContain("private", row.PayloadJson, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("cancelled")]
    [InlineData("revoked")]
    [InlineData("interrupted")]
    public async Task Ao4_direct_terminal_paths_preserve_the_authoritative_lease(string disposition)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var leases = new MemoryLeases { RefuseAcceptedFinish = disposition == "interrupted" };
        var observations = new NullActivity();
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var chat = new CapturingChatClient("private answer");
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(chat),
            new DigestCatalog(), observer, roleCoverage: new RoleObservationCoverage());
        const string model = "qwen2.5-coder:14b";
        var call = new AgentCall(ProjectId.New(), AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, model,
            "private reference", null, "private policy", [new(AgentSpeaker.User, "private input")])
        {
            ObservationOperation = AgentObservationOperation.TechnicalLeadCommunication,
        };
        Task RequireCurrent(CancellationToken token)
        {
            if (disposition == "revoked")
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            if (disposition == "cancelled")
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }

            return Task.CompletedTask;
        }

        Task Invoke() => invoker.InvokeBoundAsync(call, Sha256Hex.Of("digest:" + model).Value,
            cancellation.Token, RequireCurrent);
        if (disposition == "cancelled")
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(Invoke);
        }
        else
        {
            var error = await Assert.ThrowsAsync<DomainException>(Invoke);
            Assert.Equal(disposition == "revoked" ? ErrorCode.DelegationNotAuthorized : ErrorCode.InferenceLeaseInterrupted, error.Error);
        }

        var expected = disposition == "cancelled" ? InferenceLeaseState.Cancelled
            : disposition == "revoked" ? InferenceLeaseState.Stopped : InferenceLeaseState.Interrupted;
        Assert.Equal(expected, Assert.Single(leases.States.Values));
        Assert.Equal(4, observations.Events.Count);
        using var terminal = System.Text.Json.JsonDocument.Parse(observations.Events[^1].PayloadJson);
        Assert.Equal(disposition == "cancelled" ? "InvocationCancelled" : "InvocationStopped",
            terminal.RootElement.GetProperty("stage").GetString());
        if (disposition != "cancelled")
        {
            Assert.Equal(disposition == "revoked" ? "DELEGATION_NOT_AUTHORIZED" : "INFERENCE_LEASE_INTERRUPTED",
                terminal.RootElement.GetProperty("decision").GetProperty("code").GetString());
        }

        Assert.All(observations.Events, row => Assert.DoesNotContain("private", row.PayloadJson, StringComparison.Ordinal));
        Assert.DoesNotContain(observations.Events, row => row.PayloadJson.Contains("CandidateAccepted", StringComparison.Ordinal));
        Assert.DoesNotContain(observations.Events, row => row.PayloadJson.Contains("TransportReturned", StringComparison.Ordinal));
        if (disposition != "interrupted")
        {
            Assert.Null(chat.Instructions);
        }
    }

    [Fact]
    public async Task Ao4_slow_optional_writer_times_out_once_without_changing_the_lease()
    {
        var observations = new NullActivity { SlowWrite = true };
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var leases = new MemoryLeases();
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(new CapturingChatClient("answer")),
            new DigestCatalog(), observer, roleCoverage: new RoleObservationCoverage());
        const string model = "qwen2.5-coder:14b";
        var call = new AgentCall(ProjectId.New(), AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, model,
            "fixture", null, "private policy", [new(AgentSpeaker.User, "private input")])
        {
            ObservationOperation = AgentObservationOperation.TechnicalLeadCommunication,
        };

        var result = await invoker.InvokeBoundAsync(call, Sha256Hex.Of("digest:" + model).Value, Token)
            .WaitAsync(TestLimits.Stuck, Token);
        Assert.Equal("answer", result.Text);
        Assert.Equal(InferenceLeaseState.ResponseAccepted, Assert.Single(leases.States.Values));
        Assert.Equal(1, observations.AppendAttempts);
        Assert.Empty(observations.Events);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ao4_adjacent_batches_preserve_stages_and_flush_before_async_validation(bool asynchronous)
    {
        var leases = new MemoryLeases();
        var observations = new BatchActivity();
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var coverage = new RoleObservationCoverage();
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(new CapturingChatClient("answer")),
            new DigestCatalog(), observer, roleCoverage: coverage);
        var pipeline = new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance, observer, roleCoverage: coverage);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<AgentVerdict<string>> Evaluate(string text, int attempt)
        {
            if (asynchronous)
            {
                await release.Task.WaitAsync(Token);
            }

            return new AgentVerdict<string>.Accept(text);
        }

        var contract = new AgentContract<string>("technical-lead.plan", 1, Evaluate, (_, _) => Task.FromResult<string?>(null));
        var call = new AgentCall(ProjectId.New(), AgentRole.TechnicalLead, AgentPurpose.TechnicalLead,
            "qwen2.5-coder:14b", "fixture", null, "private policy", [new(AgentSpeaker.User, "private input")]);
        var run = pipeline.RunAsync(contract, call, Token);
        if (asynchronous)
        {
            try
            {
                await observations.TransportWritten.Task.WaitAsync(TestLimits.Stuck, Token);
                Assert.Equal(new[] { 3, 1 }, observations.BatchSizes.ToArray());
                Assert.DoesNotContain("CandidateAccepted", observations.Stages.ToArray());
            }
            finally
            {
                release.TrySetResult(true);
            }
        }

        Assert.Equal("answer", await run);
        Assert.Equal(asynchronous ? new[] { 3, 1, 1 } : new[] { 3, 2 }, observations.BatchSizes.ToArray());
        Assert.Equal(new[] { "InvocationStarted", "RoundStarted", "LeaseLinked", "TransportReturned", "CandidateAccepted" },
            observations.Stages.ToArray());
        Assert.Equal(InferenceLeaseState.ResponseAccepted, Assert.Single(leases.States.Values));
    }

    [Fact]
    public async Task Ao4_pending_initial_pair_is_durable_before_waiting_for_scheduler()
    {
        var leases = new MemoryLeases();
        var scheduler = new InferenceScheduler(new InferenceSchedulerOptions());
        var gate = new InferenceGate(scheduler, leases, new NullActivity(), new NullActivity(), TimeProvider.System,
            NullLogger<InferenceGate>.Instance);
        var observations = new BatchActivity();
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var invoker = new AgentInvoker(gate, new FixedFactory(new CapturingChatClient("answer")),
            new DigestCatalog(), observer, roleCoverage: new RoleObservationCoverage());
        var call = new AgentCall(ProjectId.New(), AgentRole.TechnicalLead, AgentPurpose.TechnicalLead,
            "qwen2.5-coder:14b", "fixture", null, "private policy", [new(AgentSpeaker.User, "private input")]);
        using var slot = await scheduler.AcquireAsync(Token);
        var run = invoker.InvokeAsync(call, Token);
        try
        {
            await observations.FirstWritten.Task.WaitAsync(TestLimits.Stuck, Token);
            Assert.Equal(new[] { "InvocationStarted", "RoundStarted" }, observations.Stages.ToArray());
            Assert.Empty(leases.States);
        }
        finally
        {
            slot.Dispose();
        }

        Assert.Equal("answer", await run);
        Assert.Equal(new[] { 2, 1, 1 }, observations.BatchSizes.ToArray());
        Assert.Equal(new[] { "InvocationStarted", "RoundStarted", "LeaseLinked", "TransportReturned" },
            observations.Stages.ToArray());
    }

    [Fact]
    public async Task Ao4_cancel_before_admission_flushes_initial_and_cancelled_without_a_lease()
    {
        var leases = new MemoryLeases();
        var observations = new BatchActivity();
        var observer = new OperationalTrace(observations, observations, TimeProvider.System,
            NullLogger<OperationalTrace>.Instance);
        var invoker = new AgentInvoker(Gate(leases), new FixedFactory(new CapturingChatClient("answer")),
            new DigestCatalog(), observer, roleCoverage: new RoleObservationCoverage());
        var call = new AgentCall(ProjectId.New(), AgentRole.TechnicalLead, AgentPurpose.TechnicalLead,
            "qwen2.5-coder:14b", "fixture", null, "private policy", [new(AgentSpeaker.User, "private input")]);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invoker.InvokeAsync(call, cancelled.Token));
        Assert.Equal(new[] { 3 }, observations.BatchSizes.ToArray());
        Assert.Equal(new[] { "InvocationStarted", "RoundStarted", "InvocationCancelled" }, observations.Stages.ToArray());
        Assert.Empty(leases.States);
    }

    private sealed class BatchActivity : IActivityWriter, IActivityNotifier, IObservatoryObservationBatchWriter
    {
        public ConcurrentQueue<int> BatchSizes { get; } = new();
        public ConcurrentQueue<string> Stages { get; } = new();
        public TaskCompletionSource<bool> FirstWritten { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> TransportWritten { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AppendAsync(ActivityEvent activity, CancellationToken cancellation) => AppendBatchAsync([activity], cancellation);

        public Task AppendBatchAsync(IReadOnlyList<ActivityEvent> observations, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            BatchSizes.Enqueue(observations.Count);
            foreach (var row in observations)
            {
                using var document = System.Text.Json.JsonDocument.Parse(row.PayloadJson);
                Stages.Enqueue(document.RootElement.GetProperty("stage").GetString()!);
            }

            FirstWritten.TrySetResult(true);
            if (Stages.Contains("TransportReturned"))
            {
                TransportWritten.TrySetResult(true);
            }

            return Task.CompletedTask;
        }

        public Task NotifyAsync(ProjectId projectId, CancellationToken cancellation) => Task.CompletedTask;
    }

    private static InferenceGate Gate(MemoryLeases leases) =>
        new(new InferenceScheduler(new InferenceSchedulerOptions()), leases, new NullActivity(), new NullActivity(),
            TimeProvider.System, NullLogger<InferenceGate>.Instance);

    /// <summary>Reports one stable digest per model, as an unchanged local model would.</summary>
    internal sealed class DigestCatalog : IModelCatalog
    {
        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<string>>(["qwen2.5-coder:14b"]);

        public Task<string?> DigestAsync(string model, CancellationToken cancellation) =>
            Task.FromResult<string?>(Sha256Hex.Of("digest:" + model).Value);
    }

    private sealed class FixedFactory(IChatClient client) : IChatClientFactory
    {
        public IChatClient Create(string model, AgentPurpose purpose) => client;
    }

    private sealed class CapturingChatClient(string answer) : IChatClient
    {
        public string? Instructions { get; private set; }

        public IList<AITool>? Tools { get; private set; }

        public ChatResponseFormat? Format { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Instructions = options?.Instructions ?? messages.FirstOrDefault(m => m.Role == ChatRole.System)?.Text;
            Tools = options?.Tools;
            Format = options?.ResponseFormat;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class MemoryLeases : IInferenceLeaseStore
    {
        public ConcurrentDictionary<string, InferenceLeaseState> States { get; } = new();
        public bool RefuseAcceptedFinish { get; init; }

        public Task StartAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation)
        {
            States[lease.Id] = lease.State;
            return Task.CompletedTask;
        }

        public Task<bool> FinishAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation)
        {
            if (RefuseAcceptedFinish && lease.State == InferenceLeaseState.ResponseAccepted)
            {
                States[lease.Id] = InferenceLeaseState.Interrupted;
                return Task.FromResult(false);
            }

            States[lease.Id] = lease.State;
            return Task.FromResult(true);
        }

        public Task<IReadOnlyList<InferenceLease>> ListAsync(ProjectId projectId, int limit, CancellationToken cancellation) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<InferenceLease>> InterruptActiveAsync(DateTimeOffset now, CancellationToken cancellation) =>
            throw new NotSupportedException();
    }

    private sealed class NullActivity : IActivityWriter, IActivityNotifier
    {
        public List<ActivityEvent> Events { get; } = [];
        public bool FailWrite { get; init; }
        public bool SlowWrite { get; init; }
        public bool FailHint { get; init; }
        public int AppendAttempts { get; private set; }
        public int NotifyAttempts { get; private set; }

        public async Task AppendAsync(ActivityEvent activity, CancellationToken cancellation)
        {
            AppendAttempts++;
            if (SlowWrite)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
            }
            if (FailWrite)
            {
                throw new InvalidOperationException("private write failure");
            }

            Events.Add(activity);
        }

        public Task NotifyAsync(ProjectId projectId, CancellationToken cancellation)
        {
            NotifyAttempts++;
            if (FailHint)
            {
                throw new InvalidOperationException("private hint failure");
            }

            return Task.CompletedTask;
        }
    }
}
