using CodingAssistant.Agents.Review;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class LeadSourceReviewerTests
{
    private const string Valid = """
        {"disposition":"ChangesRequested","summary":"The comparison excludes the boundary.",
         "findings":[{"severity":"Major","category":"Correctness","path":"app.js","line":1,
          "evidence":"age > 18","impact":"Rejects eligible applicants.","resolution":"Include the boundary.",
          "verification":"Check the exact boundary."}]}
        """;

    private const string Approved = """
        {"disposition":"Approved","summary":"No static concerns were found.","findings":[]}
        """;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static (LeadReviewRequest Request, List<string> Rejections) Request()
    {
        var plan = TestPlan.Approved();
        const string code = "const eligible = age > 18;\n";
        var file = new EngineeringSourceFile("app.js", "Eligibility", code, Sha256Hex.Of(code).Value, "t", "2026");
        var architecture = new ArchitectureBinding(ArchitectureReadinessStatus.Ready, plan.ArchitectureSha256, [], []);
        var rejected = new List<string>();
        return (new LeadReviewRequest(plan.ProjectId, "qwen3.5:9b", "lead-review:fixture", "Eligibility",
            "Include applicants aged eighteen or above.", plan, architecture, SourceFingerprints.Of([file]), file, [file],
            (attempt, reason) => { rejected.Add($"{attempt}:{reason}"); return Task.CompletedTask; }), rejected);
    }

    private static LeadSourceReviewer Reviewer(ScriptedInvoker invoker) =>
        new(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance));

    [Fact]
    public async Task Independent_review_returns_grounded_static_assessment()
    {
        var (request, rejected) = Request();
        var invoker = new ScriptedInvoker(Valid);
        var result = await Reviewer(invoker).ReviewAsync(request, Token);
        Assert.Equal("age > 18", Assert.Single(result.Assessment.Findings).Evidence);
        Assert.Equal(Sha256Hex.Of(Valid).Value, result.ResponseSha256);
        Assert.False(result.Assessment.Verified);
        Assert.Empty(rejected);
        var call = Assert.Single(invoker.Calls);
        Assert.Equal(AgentRole.LeadSoftwareEngineer, call.Role);
        Assert.Equal(AgentPurpose.LeadSoftwareEngineer, call.Purpose);
        Assert.Equal(request.SourceSha256, call.SourceSha256);
        Assert.Contains("1 | const eligible", call.Messages[^1].Text);
    }

    [Fact]
    public async Task Retry_contains_actual_host_excerpt_not_rejected_response()
    {
        var (request, rejected) = Request();
        var wrong = Valid.Replace("age > 18", "FABRICATED_QUOTE", StringComparison.Ordinal);
        var invoker = new ScriptedInvoker(wrong, Valid);
        await Reviewer(invoker).ReviewAsync(request, Token);
        Assert.Equal(["1:REVIEW_EVIDENCE_MISMATCH"], rejected);
        var correction = invoker.Calls[1].Messages[^1].Text;
        Assert.Contains("HOST SOURCE EXCERPT", correction);
        Assert.Contains("const eligible", correction);
        Assert.DoesNotContain("FABRICATED_QUOTE", correction);
    }

    [Theory]
    [InlineData("app.js", "other.js", "REVIEW_PATH")]
    [InlineData("\"line\":1", "\"line\":99", "REVIEW_LINE_RANGE")]
    [InlineData("age > 18", "AGE > 18", "REVIEW_EVIDENCE_MISMATCH")]
    [InlineData("Major", "Severe", "REVIEW_FINDING_CLASSIFICATION")]
    [InlineData("ChangesRequested", "Approved", "REVIEW_DISPOSITION_CONFLICT")]
    [InlineData("\"findings\":[", "\"verified\":true,\"findings\":[", "REVIEW_JSON_SCHEMA")]
    public void Review_rejects_invalid_evidence_and_disposition(string before, string after, string expected)
    {
        var (request, _) = Request();
        string? category = null;
        var exception = Assert.Throws<DomainException>(() =>
            LeadReviewContract.Parse(Valid.Replace(before, after, StringComparison.Ordinal), request.File,
                (reason, _) => category = reason));
        Assert.Equal(ErrorCode.ModelOutputRejected, exception.Error);
        Assert.Equal(expected, category);
    }

    [Fact]
    public async Task Three_invalid_responses_exhaust_the_existing_pipeline()
    {
        var (request, rejected) = Request();
        var invoker = new ScriptedInvoker("{}", "{}", "{}");
        var error = await Assert.ThrowsAsync<DomainException>(() => Reviewer(invoker).ReviewAsync(request, Token));
        Assert.Equal(ErrorCode.ModelOutputRejected, error.Error);
        Assert.Equal(3, invoker.Calls.Count);
        Assert.Equal(3, rejected.Count);
    }

    [Fact]
    public async Task A_nonretryable_transport_error_never_retries()
    {
        var (request, _) = Request();
        var invoker = new ScriptedInvoker(ErrorCode.ModelNotInstalled, Approved);
        var error = await Assert.ThrowsAsync<DomainException>(() => Reviewer(invoker).ReviewAsync(request, Token));
        Assert.Equal(ErrorCode.ModelNotInstalled, error.Error);
        Assert.Single(invoker.Calls);
    }

    [Fact]
    public async Task An_aborted_answer_uses_one_of_the_three_attempts()
    {
        var (request, rejected) = Request();
        var invoker = new ScriptedInvoker(ErrorCode.ModelOutputAborted, Valid);
        await Reviewer(invoker).ReviewAsync(request, Token);
        Assert.Equal(["1:MODEL_OUTPUT_ABORTED"], rejected);
        Assert.Equal(2, invoker.Calls.Count);

        (request, rejected) = Request();
        invoker = new ScriptedInvoker(ErrorCode.ModelOutputAborted, ErrorCode.ModelOutputAborted, ErrorCode.ModelOutputAborted, Valid);
        var error = await Assert.ThrowsAsync<DomainException>(() => Reviewer(invoker).ReviewAsync(request, Token));
        Assert.Equal(ErrorCode.ModelOutputAborted, error.Error);
        Assert.Equal(3, invoker.Calls.Count);
        Assert.Equal(3, rejected.Count);
    }

    [Fact]
    public async Task Rejection_log_names_the_category_and_never_the_answer()
    {
        var (request, _) = Request();
        var logger = new OllamaChatClientTests.RecordingLogger<LeadSourceReviewer>();
        var wrong = Valid.Replace("age > 18", "FABRICATED_QUOTE", StringComparison.Ordinal);
        await new LeadSourceReviewer(new AgentPipeline(new ScriptedInvoker(wrong, Valid), NullLogger<AgentPipeline>.Instance), logger)
            .ReviewAsync(request, Token);
        Assert.Equal("Lead file validation attempt 1 rejected: REVIEW_EVIDENCE_MISMATCH", Assert.Single(logger.Lines));
    }

    [Fact]
    public async Task Approved_review_remains_unverified()
    {
        var (request, _) = Request();
        var result = await Reviewer(new ScriptedInvoker(Approved)).ReviewAsync(request, Token);
        Assert.Empty(result.Assessment.Findings);
        Assert.Equal("Approved", result.Assessment.Disposition);
        Assert.False(result.Assessment.Verified);
    }

    [Fact]
    public async Task Changed_source_hash_is_refused_before_inference()
    {
        var (request, _) = Request();
        var invoker = new ScriptedInvoker(Approved);
        var error = await Assert.ThrowsAsync<DomainException>(() => Reviewer(invoker).ReviewAsync(
            request with { SourceSha256 = Sha256Hex.Of("different").Value }, Token));
        Assert.Equal(ErrorCode.InvalidInput, error.Error);
        Assert.Empty(invoker.Calls);
    }
}
