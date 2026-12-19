using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Agents.Drafts;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Drafts;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.Logging.Abstractions;

namespace CodingAssistant.Agents.Tests;

public sealed class DraftAgentTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"))));

    [Fact]
    public void Prompts_are_v1_verbatim()
    {
        Assert.Equal("a62c9401f799890d6d48bd3c3f8b0aef63155af7de8ec3c97f0de11ed3c97255", Hash(DraftContracts.ManifestPolicy));
        Assert.Equal("372c3172084d62a67795524e29d511637e034f65f9446b5e9bd0225c565df4ac", Hash(DraftContracts.FilePolicy));
        Assert.Equal("687a52742ee46e8b1c626dff237b62064eef92b898e2e8f67c473394ffe0b360", Hash(DraftContracts.HtmlPolicy));
    }

    [Theory]
    [InlineData("""[{"path":"index.html","purpose":"Browser entry point"}]""", "INVALID_PROJECT_PLAN")]
    [InlineData("""{"summary":"Plan","tasks":[]}""", "INVALID_PROJECT_PLAN")]
    [InlineData("""{"files":[{"path":"index.html"}]}""", "INVALID_PROJECT_PLAN")]
    [InlineData("""{"files":[{"path":"/etc/x.js","purpose":"Escape attempt"}]}""", "INVALID_PROJECT_PATH")]
    [InlineData("not json", "INVALID_PROJECT_PLAN")]
    public void Only_a_files_manifest_is_accepted(string reply, string code) =>
        Assert.Equal(code, Assert.Throws<DomainException>(() => DraftContracts.ParseManifest(reply)).Error.Code);

    [Fact]
    public void Long_inputs_are_split_under_the_transport_limit()
    {
        var parts = DraftContracts.Labelled("APPROVED SPECIFICATION:", new string('s', 40000)).ToList();

        Assert.Equal(3, parts.Count);
        Assert.All(parts, p => Assert.True(p.Text.Length <= DraftContracts.MaxMessageCharacters));
        Assert.StartsWith("APPROVED SPECIFICATION: (continued)\n", parts[1].Text, StringComparison.Ordinal);
        Assert.Equal(40000, parts.Sum(p => p.Text.Length - p.Text.IndexOf('\n', StringComparison.Ordinal) - 1));
    }

    [Fact]
    public async Task Draft_calls_use_their_purposes_and_validate_output()
    {
        var invoker = new ScriptedInvoker("""{"files":[{"path":"index.html","purpose":"Browser entry point"}]}""", "x");
        var agent = new ProjectDraftAgent(new AgentPipeline(invoker, NullLogger<AgentPipeline>.Instance));
        var request = new DraftModelRequest(ProjectId.New(), "qwen2.5-coder:14b", "Notes", "# Spec", "draft:1");

        var plan = await agent.PlanAsync(request, Token);
        var error = await Assert.ThrowsAsync<DomainException>(() => agent.WriteAsync(request, plan[0], [], Token));

        Assert.Equal("index.html", Assert.Single(plan).Path);
        Assert.Equal(ErrorCode.ModelOutputRejected, error.Error); // "x" is too short to be a file.
        Assert.Equal([AgentPurpose.DraftPlan, AgentPurpose.DraftFile], invoker.Calls.Select(c => c.Purpose));
        Assert.Equal("draft:1:index.html", invoker.Calls[1].ReferenceId);
    }
}
