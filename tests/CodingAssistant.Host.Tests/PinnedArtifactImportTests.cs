using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Benchmark;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// Opening a frozen local snapshot read-only: that it is pinned to its own digest and refuses to be
/// saved under another, that it is never described as a repository, and that a cohort's frozen starting
/// artifact can be opened as the exact artifact the cohort froze.
/// </summary>
public sealed class PinnedArtifactImportTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Digest(IReadOnlyList<(string Path, string Content)> files) =>
        BenchmarkCohortFile.Artifact([.. files.Select(file => (file.Path, Text: file.Content))]);

    private static IReadOnlyList<(string Path, string Content)> Fixture(string name) =>
        [.. Directory.GetFiles(Path.Combine(Aei1.Folder, "fixtures", name))
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(path => (Path.GetFileName(path), File.ReadAllText(path)))];

    private AtlasImportService Imports => host.Services.GetRequiredService<AtlasImportService>();

    [Fact]
    public async Task A_frozen_snapshot_opens_pinned_to_its_own_digest_and_is_not_a_repository()
    {
        var project = await host.SeedProjectAsync();
        var files = Fixture("notes-base");

        var import = await Imports.ImportPinnedAsync(project.Id, "notes-base", Digest(files), files, Digest, Token);

        Assert.Equal(AtlasImportOrigin.PinnedArtifact, import.Origin);
        Assert.Equal(Digest(files), import.ArtifactSha256);
        Assert.Equal("notes-base", import.Label);
        Assert.Equal(files.Count, import.FileCount);

        // It came from no repository, so it answers none. An address here would read as a public
        // project that does not exist.
        Assert.Null(import.RepositoryUrl);
        Assert.Equal("", import.CommitSha);

        // Its files are readable through the same store the Code Atlas reads, which is what the change
        // and review flows need.
        var saved = await host.Services.GetRequiredService<IAtlasImportStore>()
            .FilesAsync(project.Id, import.Id, Token);
        Assert.Equal([.. files.Select(file => file.Path)], saved.Select(file => file.Path).Order(StringComparer.Ordinal));

        // Opening it again is the same snapshot, not a second one.
        var again = await Imports.ImportPinnedAsync(project.Id, "notes-base", Digest(files), files, Digest, Token);
        Assert.Equal(import.Id, again.Id);
    }

    [Fact]
    public async Task A_snapshot_cannot_be_opened_under_a_digest_that_is_not_its_own()
    {
        var project = await host.SeedProjectAsync();
        var files = Fixture("notes-base");
        var other = Digest(Fixture("notes-regression"));

        // The digest is checked against the files rather than taken on trust. Saving a snapshot under
        // another artifact's digest would bind every later reading of it to the wrong artifact, and a
        // benchmark trial would then be judged against something it did not start from.
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Imports.ImportPinnedAsync(project.Id, "notes-base", other, files, Digest, Token));
        Assert.Equal(ErrorCode.InvalidInput.Code, refused.Error.Code);
        Assert.Empty(await Imports.PinnedAsync(project.Id, Token));
    }

    [Fact]
    public async Task A_pinned_snapshot_is_not_listed_among_the_repository_imports()
    {
        var project = await host.SeedProjectAsync();
        var files = Fixture("notes-misleading");

        var import = await Imports.ImportPinnedAsync(project.Id, "notes-misleading", Digest(files), files, Digest, Token);

        // The Code Atlas features here are about public commits. A snapshot with no repository would
        // have to be described as one to appear in that list, so it does not appear in it.
        Assert.Empty(await Imports.ListAsync(project.Id, Token));
        Assert.Equal(import.Id, Assert.Single(await Imports.PinnedAsync(project.Id, Token)).Id);

        // It is still reachable by id, because the change and review flows read it that way.
        Assert.Equal(import.Id, (await Imports.GetAsync(project.Id, import.Id, Token)).Id);
    }

    [Fact]
    public async Task A_pinned_snapshot_is_refused_for_a_container_run()
    {
        var project = await host.SeedProjectAsync();
        var files = Fixture("notes-base");
        var import = await Imports.ImportPinnedAsync(project.Id, "notes-base", Digest(files), files, Digest, Token);

        // Not a repository the owner approved for running, and nothing to look one up by. The allow-list
        // would refuse it anyway; this refuses it by name.
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            host.Services.GetRequiredService<RepositoryRunService>().ReadAsync(project.Id, import.Id, Token));
        Assert.Equal(ErrorCode.ExecutionUnavailable.Code, refused.Error.Code);
    }

    [Fact]
    public async Task Every_cohort_case_that_starts_from_an_artifact_can_open_the_one_it_was_frozen_with()
    {
        var cohort = BenchmarkCohortFile.Read(File.ReadAllText(Path.Combine(Aei1.Folder, "cohort.json")));
        var folders = Directory.GetDirectories(Path.Combine(Aei1.Folder, "fixtures"))
            .Select(Path.GetFileName).Select(name => name!).Order(StringComparer.Ordinal).ToArray();

        foreach (var subject in cohort.Cases.Where(entry => entry.StartingArtifactSha256 is not null))
        {
            // The fixture is found by matching the cohort's own digest, not by a name written down
            // twice. A second mapping is a second thing that can disagree with the frozen cohort.
            var match = folders.Select(name => (Name: name, Files: Fixture(name)))
                .Single(candidate => BenchmarkCohortFile.Starts(subject,
                    [.. candidate.Files.Select(file => (file.Path, Text: file.Content))]));

            var project = await host.SeedProjectAsync(subject.CaseId, "Start from the frozen artifact.");
            var import = await Imports.ImportPinnedAsync(project.Id, match.Name, Digest(match.Files), match.Files,
                Digest, Token);

            // This is what unblocks the change and review families: the trial starts from the exact
            // artifact the cohort froze, and the binding is the digest the cohort states.
            Assert.Equal(subject.StartingArtifactSha256, import.ArtifactSha256);
            Assert.Equal(AtlasImportOrigin.PinnedArtifact, import.Origin);
        }
    }
}
