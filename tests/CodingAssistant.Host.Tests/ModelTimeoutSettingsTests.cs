using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Inference;
using CodingAssistant.Host.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class ModelTimeoutSettingsTests(TestHost host) : IClassFixture<TestHost>
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(30, true)]
    [InlineData(55, true)]
    [InlineData(56, false)]
    public void Model_timeout_is_bounded_and_the_queue_always_waits_longer(int minutes, bool valid)
    {
        var options = new CodingAssistantOptions { OwnerToken = TestHost.OwnerToken, ModelTimeoutMinutes = minutes };

        Assert.Equal(valid, options.Validate().Count == 0);
        Assert.True(options.InferenceQueueTimeout > TimeSpan.FromMinutes(minutes));
        if (valid)
        {
            // The scheduler refuses a wait it cannot support, so every valid setting must construct one.
            _ = new InferenceScheduler(new InferenceSchedulerOptions { WaitTimeout = options.InferenceQueueTimeout });
        }
    }

    [Fact]
    public void Running_host_uses_the_thirty_minute_default()
    {
        Assert.Equal(TimeSpan.FromMinutes(30), host.Services.GetRequiredService<OllamaTransportOptions>().RequestTimeout);
    }
}
