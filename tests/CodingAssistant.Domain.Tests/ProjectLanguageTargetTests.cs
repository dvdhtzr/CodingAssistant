using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Domain.Tests;

public sealed class ProjectLanguageTargetTests
{
    private static ProjectLanguageTarget Target() => new(
        DocumentationLanguage.Python, "3.13", "CPython", DocumentationStability.Stable);

    [Fact]
    public void A_target_requires_an_explicit_valid_language_version_and_runtime()
    {
        var target = Target().Require();
        Assert.Equal("3.13", target.LanguageVersion);
        Assert.Equal(64, target.Digest().Length);
    }

    [Fact]
    public void Changing_any_target_field_changes_its_binding_digest()
    {
        var target = Target();
        var digests = new[]
        {
            target.Digest(),
            (target with { Language = DocumentationLanguage.CSharp, LanguageVersion = "14" }).Digest(),
            (target with { LanguageVersion = "3.13.1" }).Digest(),
            (target with { RuntimeFamily = "PyPy" }).Digest(),
            (target with { Stability = DocumentationStability.Unstable }).Digest(),
        };

        Assert.Equal(digests.Length, digests.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [MemberData(nameof(InvalidTargets))]
    public void Invalid_or_implicit_targets_are_refused(ProjectLanguageTarget target) =>
        Assert.Throws<DomainException>(() => target.Require());

    public static IEnumerable<object[]> InvalidTargets() =>
    [
        [new ProjectLanguageTarget(DocumentationLanguage.Python, "latest", "CPython", DocumentationStability.Stable)],
        [new ProjectLanguageTarget(DocumentationLanguage.JavaScript, "2024", "Node", DocumentationStability.Stable)],
        [new ProjectLanguageTarget(DocumentationLanguage.Python, "3.13", " CPython", DocumentationStability.Stable)],
        [new ProjectLanguageTarget(DocumentationLanguage.Python, "3.13", "CPython\n", DocumentationStability.Stable)],
    ];

    [Fact]
    public void Project_target_change_requires_current_revision_and_advances_it()
    {
        var project = Project.Create(HexId.New(), "Title", "Objective", DateTimeOffset.UtcNow);
        project.SetLanguageTarget(Target(), 1);
        Assert.Equal(2, project.Revision);
        Assert.Equal(Target().Digest(), project.LanguageTargetDigest);
        Assert.Throws<DomainException>(() => project.SetLanguageTarget(Target(), 1));
    }
}
