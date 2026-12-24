using CodingAssistant.Host.Configuration;

namespace CodingAssistant.Host.Tests;

public sealed class DocumentationFetchSettingsTests
{
    private static CodingAssistantOptions Options() => new() { OwnerToken = TestHost.OwnerToken };

    [Fact]
    public void Documentation_fetching_cannot_be_switched_on_by_configuration()
    {
        var options = Options();
        Assert.Empty(options.Validate());

        options.DocumentationFetchEnabled = true;
        Assert.Contains(options.Validate(),
            problem => problem.Contains("not yet qualified", StringComparison.Ordinal));
    }

    [Fact]
    public void Turning_the_knowledge_workspace_on_does_not_turn_fetching_on()
    {
        var options = Options();
        options.KnowledgeEnabled = true;
        Assert.Empty(options.Validate());
        Assert.False(options.DocumentationFetchEnabled);
    }
}
