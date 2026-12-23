using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class NativeWindowsAdapterOptionsTests
{
    [Fact]
    public void Empty_options_are_not_complete()
    {
        Assert.False(new NativeWindowsAdapterOptions().IsComplete());
    }

    [Fact]
    public void Complete_options_require_eight_lowercase_sha256_values()
    {
        var options = new NativeWindowsAdapterOptions
        {
            WorkerExecutableSha256 = new string('a', 64),
            EvaluatorExecutableSha256 = new string('b', 64),
            WorkerModuleClosureSha256 = new string('c', 64),
            EvaluatorModuleClosureSha256 = new string('d', 64),
            FixtureSha256 = new string('e', 64),
            SourceSha256 = new string('f', 64),
            PolicySha256 = new string('1', 64),
            JobAdapterSha256 = new string('2', 64),
        };

        Assert.True(options.IsComplete());
    }

    [Fact]
    public void Uppercase_or_missing_native_pin_fails_closed()
    {
        var options = new NativeWindowsAdapterOptions
        {
            WorkerExecutableSha256 = new string('A', 64),
            EvaluatorExecutableSha256 = new string('b', 64),
            WorkerModuleClosureSha256 = new string('c', 64),
            EvaluatorModuleClosureSha256 = new string('d', 64),
            FixtureSha256 = new string('e', 64),
            SourceSha256 = new string('f', 64),
            PolicySha256 = new string('1', 64),
            JobAdapterSha256 = new string('2', 64),
        };

        Assert.False(options.IsComplete());
    }
}
