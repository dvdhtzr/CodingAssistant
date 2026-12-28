using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Domain.Tests;

public sealed class ProjectFrameworkTargetTests
{
    [Fact]
    public void React_target_requires_a_supported_explicit_version_and_has_a_stable_digest()
    {
        var target = new ProjectFrameworkTarget(DocumentationFramework.React, "19.3.1").Require();

        Assert.Equal(target.Digest(), new ProjectFrameworkTarget(DocumentationFramework.React, "19.3.1").Digest());
        Assert.NotEqual(target.Digest(), new ProjectFrameworkTarget(DocumentationFramework.React, "19.2").Digest());
    }

    [Fact]
    public void Unity_target_accepts_an_explicit_stable_unity_6_editor_version_and_has_a_stable_digest()
    {
        var target = new ProjectFrameworkTarget(DocumentationFramework.Unity, "6000.7.1f1").Require();

        Assert.Equal(DocumentationLanguage.CSharp, target.RequiredLanguage);
        Assert.Equal(target.Digest(), new ProjectFrameworkTarget(DocumentationFramework.Unity, "6000.7.1f1")
            .Digest());
        Assert.NotEqual(target.Digest(), new ProjectFrameworkTarget(DocumentationFramework.Unity, "6000.0.2f1")
            .Digest());
    }

    [Fact]
    public void Project_framework_target_requires_a_javascript_language_target_and_advances_revision()
    {
        var project = Project.Create(HexId.New(), "Title", "Objective", DateTimeOffset.UtcNow);
        var framework = new ProjectFrameworkTarget(DocumentationFramework.React, "19.3.1");

        Assert.Throws<DomainException>(() => project.SetFrameworkTarget(framework, 1));
        project.SetLanguageTarget(new ProjectLanguageTarget(DocumentationLanguage.JavaScript, "ES2024", "Node",
            DocumentationStability.Stable), 1);
        project.SetFrameworkTarget(framework, 2);

        Assert.Equal(3, project.Revision);
        Assert.Equal(framework.Digest(), project.FrameworkTargetDigest);
        Assert.Throws<DomainException>(() => project.SetFrameworkTarget(framework, 2));
    }

    [Fact]
    public void Unity_framework_target_requires_a_csharp_language_target_and_advances_revision()
    {
        var project = Project.Create(HexId.New(), "Title", "Objective", DateTimeOffset.UtcNow);
        var framework = new ProjectFrameworkTarget(DocumentationFramework.Unity, "6000.7.1f1");

        Assert.Throws<DomainException>(() => project.SetFrameworkTarget(framework, 1));
        project.SetLanguageTarget(new ProjectLanguageTarget(DocumentationLanguage.CSharp, "12", ".NET",
            DocumentationStability.Stable), 1);
        project.SetFrameworkTarget(framework, 2);

        Assert.Equal(3, project.Revision);
        Assert.Equal(framework.Digest(), project.FrameworkTargetDigest);
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("18.3.1")]
    [InlineData("19")]
    [InlineData("19.3.1-beta")]
    public void React_target_rejects_implicit_or_unsupported_versions(string version)
    {
        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => new ProjectFrameworkTarget(DocumentationFramework.React, version)
                .Require()).Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("6.0")]
    [InlineData("6000.0")]
    [InlineData("6000.0.1b1")]
    [InlineData("6000.7.1f1-preview")]
    [InlineData("2022.3.46f1")]
    public void Unity_target_rejects_implicit_preview_old_or_unsupported_versions(string version)
    {
        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => new ProjectFrameworkTarget(DocumentationFramework.Unity, version)
                .Require()).Error);
    }
}
