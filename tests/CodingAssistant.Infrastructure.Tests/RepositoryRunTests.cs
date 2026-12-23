using CodingAssistant.Infrastructure.Execution.Repositories;

namespace CodingAssistant.Infrastructure.Tests;

/// <summary>What must hold before a container is started. No container runs here.</summary>
public sealed class RepositoryRunTests
{
    private static string Fingerprint(string sample) =>
        new RepositoryArchiveReader().Fingerprint(RepositoryRunSamples.Archive(RepositoryRunSamples.Files(sample)));

    [Fact]
    public void Every_sample_may_run_under_its_own_name()
    {
        var runner = new DockerRepositoryRunner(() => null, _ => throw new InvalidOperationException());

        Assert.All(RepositoryRunSamples.Names, name =>
            Assert.True(runner.PermissionFor(Fingerprint(name)) == "sample:" + name, $"\"{name}\": \"{Fingerprint(name)}\""));
    }
}
