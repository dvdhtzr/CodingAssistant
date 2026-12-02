using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Agents.Planning;
using CodingAssistant.Agents.ProductOwner;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Planning;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class PlanningAgentTests
{
    private const string Recommendation = """
        {"recommendedOptionId":"static-site","rationale":"Smallest thing that works.",
         "options":[{"id":"static-site","label":"Static site","benefit":"Simple","tradeoff":"No server","runtimeProfileId":"static-web"},
                    {"id":"small-api","label":"Small API","benefit":"Server logic","tradeoff":"More parts","runtimeProfileId":null}]}
        """;

    private const string Plan = """
        {"summary":"Build the notes page first, then storage.",
         "tasks":[{"id":"notes-page","title":"Notes page","description":"Write the page markup and script.","dependsOn":[],
                   "acceptanceCriteria":["The page lists saved notes"]}],
         "testStrategy":["Open the page and add a note"],"risks":[]}
        """;

    private static readonly SolutionArchitectRequest ArchitectRequest =
        new(ProjectId.New(), "qwen2.5-coder:14b", "technology-stack", "Build notes", "# Spec\nNotes offline.", "architecture:technology-stack:1");

    private static readonly ArchitectureBinding Binding = new(ArchitectureReadinessStatus.Ready, Sha256Hex.Of("arch").Value, [],
    [
        new("technology-stack", 1, Sha256Hex.Of("a").Value, "static-site", "Static site", "Simple", "No server", "static-web"),
        new("architecture-style", 1, Sha256Hex.Of("b").Value, "small-modules", "Small modules", "Clear", "Some files", null),
    ]);

    private static readonly TechnicalLeadRequest LeadRequest =
        new(ProjectId.New(), "qwen2.5-coder:14b", "Build notes", "# Spec\nNotes offline.", Binding, "plan:1");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static AgentPipeline Pipeline(ScriptedInvoker invoker) => new(invoker, NullLogger<AgentPipeline>.Instance);

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Policies_are_v1_verbatim()
    {
        // Hashes of v1 LocalArchitectureAdvisor.Policy and MafAgentTeam.TechnicalLeadPolicy after raw-string processing.
        // Raw strings keep the source file's line endings (CRLF in a Windows checkout), so compare with LF line endings.
        Assert.Equal("4485876eb2a4c44db607c2e9477ada062471480906dcb29ad16cff8e106df9a0",
            Sha256(SolutionArchitectContracts.Policy.ReplaceLineEndings("\n")));
        Assert.Equal("9ccc0e8a445edba437c92cb4789a0dd92bc5d32eb8396e0c096178b3bff8daa7",
            Sha256(TechnicalLeadContracts.Policy.ReplaceLineEndings("\n")));
    }

    [Fact]
    public async Task Architect_recommends_once_with_the_v1_message_and_advisory_skill_context()
    {
        var invoker = new ScriptedInvoker(Recommendation);

        var result = await new SolutionArchitectAgent(Pipeline(invoker))
            .RecommendAsync(ArchitectRequest with { SkillInstructions = "SKILL TEXT" }, Token);

        Assert.Equal(("static-site", 2, "static-web"), (result.RecommendedOptionId, result.Options.Count, result.Options[0].RuntimeProfileId));
        var call = Assert.Single(invoker.Calls);
        Assert.Equal((AgentRole.SolutionArchitect, AgentPurpose.Architecture), (call.Role, call.Purpose));
        Assert.StartsWith("DECISION TOPIC: technology-stack\nPROJECT OBJECTIVE:\nBuild notes\nAPPROVED PRODUCT SPECIFICATION",
            Assert.Single(call.Messages).Text);
        Assert.Equal(SolutionArchitectContracts.Policy + "\n" + ProductOwnerContracts.SkillContextHeader + "\nSKILL TEXT", call.Policy);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"recommendedOptionId":"a","rationale":"r","options":[]}""")]
    [InlineData("""{"recommendedOptionId":"a","rationale":"r","options":[{"id":"a","label":"l","benefit":"b","tradeoff":"t","runtimeProfileId":3},{"id":"b","label":"l","benefit":"b","tradeoff":"t"}]}""")]
    public async Task Architect_does_not_retry_an_invalid_reply(string reply)
    {
        var invoker = new ScriptedInvoker(reply, Recommendation);

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new SolutionArchitectAgent(Pipeline(invoker)).RecommendAsync(ArchitectRequest, Token));

        Assert.Equal((ErrorCode.ModelOutputRejected, 1), (error.Error, invoker.Calls.Count));
    }

    [Fact]
    public void Architect_parser_allows_two_to_four_options()
    {
        var five = Recommendation.Replace("""{"id":"small-api""", """{"id":"c","label":"l","benefit":"b","tradeoff":"t"},{"id":"d","label":"l","benefit":"b","tradeoff":"t"},{"id":"e","label":"l","benefit":"b","tradeoff":"t"},{"id":"small-api""", StringComparison.Ordinal);

        Assert.Equal(ErrorCode.ModelOutputRejected, Assert.Throws<DomainException>(() => SolutionArchitectContracts.Parse(five)).Error);
    }

    [Fact]
    public async Task Lead_sends_the_approved_choices_and_corrects_with_the_safe_hint_only()
    {
        var invoker = new ScriptedInvoker("""{"summary":"short","tasks":[],"testStrategy":[],"risks":[]}""", Plan);

        var outline = await new TechnicalLeadAgent(Pipeline(invoker)).PlanAsync(LeadRequest, Token);

        Assert.Equal("notes-page", Assert.Single(outline.Tasks).Id);
        var first = invoker.Calls[0];
        Assert.Equal((AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, Binding.Sha256), (first.Role, first.Purpose, first.SourceSha256));
        Assert.Equal(TechnicalLeadContracts.Policy, first.Policy);
        Assert.Equal(3, first.Messages.Count);
        Assert.Contains("\"SelectedOptionId\":\"static-site\"", first.Messages[2].Text, StringComparison.Ordinal);
        var correction = invoker.Calls[1].Messages[^1].Text;
        Assert.Equal(TechnicalLeadContracts.Correction("SUMMARY: Provide a summary of 20-1800 characters."), correction);
        Assert.DoesNotContain("\"summary\":\"short\"", correction, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lead_gives_up_after_three_attempts()
    {
        var invoker = new ScriptedInvoker("x", "y", "z", Plan);

        var error = await Assert.ThrowsAsync<DomainException>(() => new TechnicalLeadAgent(Pipeline(invoker)).PlanAsync(LeadRequest, Token));

        Assert.Equal((ErrorCode.ModelOutputRejected, 3), (error.Error, invoker.Calls.Count));
    }

    [Fact]
    public async Task Lead_refuses_to_plan_without_ready_architecture()
    {
        var invoker = new ScriptedInvoker(Plan);
        var notReady = LeadRequest with { Architecture = Binding with { Status = ArchitectureReadinessStatus.Incomplete } };

        var error = await Assert.ThrowsAsync<DomainException>(() => new TechnicalLeadAgent(Pipeline(invoker)).PlanAsync(notReady, Token));

        Assert.Equal((ErrorCode.InvalidInput, 0), (error.Error, invoker.Calls.Count));
    }

    [Theory]
    [InlineData("", "EMPTY_RESPONSE")]
    [InlineData("{", "JSON_SYNTAX")]
    [InlineData("[]", "ROOT_SHAPE")]
    [InlineData("""{"summary":"Build the notes page first, then storage.","tasks":[],"extra":1}""", "EXTRA_FIELDS")]
    [InlineData("""{"summary":"Build the notes page first, then storage.","tasks":[]}""", "TASK_COUNT")]
    [InlineData("""{"summary":"Build the notes page first, then storage.","tasks":[{"id":"a-b","title":"Title","description":"Write the page markup.","dependsOn":["later"],"acceptanceCriteria":["Notes are listed"]}]}""", "DEPENDENCY_ORDER")]
    [InlineData("""{"summary":"Build the notes page first, then storage.","tasks":[{"id":"a-b","title":"Title","description":"Write the page markup.","dependsOn":[],"acceptanceCriteria":["Notes are listed"]}],"testStrategy":[]}""", "TEST_STRATEGY")]
    public void Diagnosis_names_the_first_problem(string raw, string code)
    {
        Assert.False(TechnicalLeadContracts.TryParse(raw, out var outline, out var reason));
        Assert.Null(outline);
        Assert.StartsWith(code + ":", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Fenced_plan_is_accepted() =>
        Assert.True(TechnicalLeadContracts.TryParse("```json\n" + Plan + "\n```", out _, out _));
}
