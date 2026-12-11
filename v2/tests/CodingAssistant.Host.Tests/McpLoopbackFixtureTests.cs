using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Host.Capabilities;
using CodingAssistant.Infrastructure.Capabilities;

namespace CodingAssistant.Host.Tests;

/// <summary>Real loopback HTTP protocol fixture; no Ollama or generated execution.</summary>
public sealed class McpLoopbackFixtureTests
{
    [Fact]
    public async Task Actual_initialize_list_and_call_against_owned_ephemeral_loopback_fixture()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var fixture = McpFixtureServer.Create(0, "WAL");
        await fixture.StartAsync(cancellation);
        try
        {
            var endpoint = new Uri(fixture.Urls.Single());
            Assert.Equal("127.0.0.1", endpoint.Host);
            var grant = new McpFixtureGrant(ProjectId.New(), HexId.New(), AgentRole.SoftwareEngineer,
                McpFixtureGrant.QualificationPurpose, endpoint.Port, "qwen3.5:9b", Sha256Hex.Of("fixture-model").Value);
            // Disposable transport control, not owner grant or actual model admission.
            var result = await new McpFixtureClient().CallAsync(grant, grant.Confirmation(), "journal",
                _ => Task.CompletedTask, cancellation);
            Assert.Equal("WAL", result.Text);
            Assert.Equal(Sha256Hex.Of("WAL").Value, result.ResultSha256);
        }
        finally
        {
            await fixture.StopAsync(CancellationToken.None);
        }
    }
}
