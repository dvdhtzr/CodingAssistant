using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class DocumentationSelectionTests
{
    private static readonly DateTimeOffset Retrieved = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 11, 0, 0, TimeSpan.Zero);

    private static DocumentationCandidate Candidate(string sourceId, string documentVersion,
        DocumentationAuthority authority = DocumentationAuthority.NormativeReference,
        DocumentationStability stability = DocumentationStability.Stable,
        DocumentationLanguage language = DocumentationLanguage.Python,
        KnowledgePurpose purpose = KnowledgePurpose.Implementation,
        DocumentationFramework? framework = null, string? frameworkVersion = null) =>
        new(sourceId, 1, Sha256Hex.Of(sourceId).Value, "csv - Reader objects",
            new DocumentationReference("python-library-reference", 1, documentVersion,
                Sha256Hex.Of(sourceId).Value[..16], "https://docs.python.org/" + documentVersion + "/library/csv.html",
                Sha256Hex.Of(sourceId + " snapshot").Value),
            language, authority, stability, [purpose], framework, frameworkVersion);

    [Fact]
    public void The_version_in_hand_comes_first_and_a_newer_document_is_refused()
    {
        var result = DocumentationSelection.Select(DocumentationLanguage.Python, "3.13",
            KnowledgePurpose.Implementation,
            [
                Candidate("a", "3.11"),
                Candidate("b", "3.13"),
                Candidate("c", "3.14"),
                Candidate("d", "3.12"),
            ], 4);

        // The exact version first; then the nearest below it, latest first. Nothing above the target.
        Assert.Equal(["b", "d", "a"], result.Chosen.Select(choice => choice.Candidate.SourceId));
        Assert.Equal([true, false, false], result.Chosen.Select(choice => choice.ExactVersion));
        Assert.Equal(DocumentationSelection.NewerThanTarget,
            Assert.Single(result.Skipped, skip => skip.SourceId == "c").Reason);
        Assert.False(result.Empty);
        Assert.False(result.NearestOnly);
    }

    [Fact]
    public void Authority_orders_what_is_equally_well_versioned()
    {
        var result = DocumentationSelection.Select(DocumentationLanguage.Python, "3.13",
            KnowledgePurpose.Implementation,
            [
                Candidate("guide", "3.13", DocumentationAuthority.OfficialGuide),
                Candidate("ecosystem", "3.13", DocumentationAuthority.OfficialEcosystem),
                Candidate("normative", "3.13"),
            ], 3);

        Assert.Equal(["normative", "guide", "ecosystem"], result.Chosen.Select(choice => choice.Candidate.SourceId));
        Assert.Empty(result.Skipped);
    }

    [Fact]
    public void What_it_will_not_select_it_records_instead_of_dropping()
    {
        var result = DocumentationSelection.Select(DocumentationLanguage.Python, "3.13",
            KnowledgePurpose.Implementation,
            [
                Candidate("other-language", "3.13", language: DocumentationLanguage.Rust),
                Candidate("other-purpose", "3.13", purpose: KnowledgePurpose.Requirements),
                Candidate("unstable", "3.13", stability: DocumentationStability.Unstable),
                Candidate("web", "3.13", DocumentationAuthority.UntrustedWeb),
            ], 4);

        Assert.True(result.Empty);
        Assert.Equal(DocumentationSelection.OtherLanguage,
            Assert.Single(result.Skipped, skip => skip.SourceId == "other-language").Reason);
        Assert.Equal(DocumentationSelection.NotThisPurpose,
            Assert.Single(result.Skipped, skip => skip.SourceId == "other-purpose").Reason);
        Assert.Equal(DocumentationSelection.Unstable,
            Assert.Single(result.Skipped, skip => skip.SourceId == "unstable").Reason);
        Assert.Equal(DocumentationSelection.Inadmissible,
            Assert.Single(result.Skipped, skip => skip.SourceId == "web").Reason);
    }

    [Fact]
    public void Over_the_limit_is_recorded_as_over_the_limit_and_nothing_else_moves()
    {
        var result = DocumentationSelection.Select(DocumentationLanguage.Python, "3.13",
            KnowledgePurpose.Implementation,
            [Candidate("a", "3.13"), Candidate("b", "3.13"), Candidate("c", "3.13")], 2);

        Assert.Equal(["a", "b"], result.Chosen.Select(choice => choice.Candidate.SourceId));
        Assert.Equal(DocumentationSelection.OverBudget, Assert.Single(result.Skipped).Reason);
    }

    [Fact]
    public void Only_older_documentation_is_marked_as_standing_in()
    {
        var result = DocumentationSelection.Select(DocumentationLanguage.Python, "3.13",
            KnowledgePurpose.Implementation, [Candidate("a", "3.11")], 4);

        Assert.True(result.NearestOnly);
        Assert.False(result.Empty);
        Assert.False(Assert.Single(result.Chosen).ExactVersion);
    }

    [Fact]
    public void A_framework_target_requires_the_exact_approved_framework_profile()
    {
        var result = DocumentationSelection.Select(DocumentationLanguage.JavaScript, "ES2022",
            KnowledgePurpose.Implementation,
            [
                Candidate("ecma", "ES2022", language: DocumentationLanguage.JavaScript),
                Candidate("react", "ES2022", DocumentationAuthority.OfficialEcosystem,
                    language: DocumentationLanguage.JavaScript, framework: DocumentationFramework.React,
                    frameworkVersion: "19.3.1"),
            ], 4, DocumentationFramework.React, "19.3.1");

        Assert.Equal(["react"], result.Chosen.Select(choice => choice.Candidate.SourceId));
        Assert.Equal(DocumentationSelection.OtherFramework,
            Assert.Single(result.Skipped, skip => skip.SourceId == "ecma").Reason);
    }

    [Fact]
    public void Plain_javascript_selection_refuses_framework_specific_documentation()
    {
        var result = DocumentationSelection.Select(DocumentationLanguage.JavaScript, "ES2024",
            KnowledgePurpose.Implementation,
            [
                Candidate("ecma", "ES2024", language: DocumentationLanguage.JavaScript),
                Candidate("react", "ES2024", DocumentationAuthority.OfficialEcosystem,
                    language: DocumentationLanguage.JavaScript, framework: DocumentationFramework.React,
                    frameworkVersion: "19.3.1"),
            ], 4);

        Assert.Equal(["ecma"], result.Chosen.Select(choice => choice.Candidate.SourceId));
        Assert.Equal(DocumentationSelection.OtherFramework,
            Assert.Single(result.Skipped, skip => skip.SourceId == "react").Reason);
    }

    [Fact]
    public void A_Unity_framework_target_selects_only_CSharp_Unity_documentation()
    {
        var result = DocumentationSelection.Select(DocumentationLanguage.CSharp, "12",
            KnowledgePurpose.Implementation,
            [
                Candidate("csharp", "12", DocumentationAuthority.NormativeReference,
                    language: DocumentationLanguage.CSharp),
                Candidate("unity", "12", DocumentationAuthority.OfficialGuide,
                    language: DocumentationLanguage.CSharp, framework: DocumentationFramework.Unity,
                    frameworkVersion: "6000.7.1f1"),
                Candidate("unity-other-editor", "12", DocumentationAuthority.OfficialGuide,
                    language: DocumentationLanguage.CSharp, framework: DocumentationFramework.Unity,
                    frameworkVersion: "6000.0.2f1"),
            ], 4, DocumentationFramework.Unity, "6000.7.1f1");

        Assert.Equal(["unity"], result.Chosen.Select(choice => choice.Candidate.SourceId));
        Assert.Equal(DocumentationSelection.OtherFramework,
            Assert.Single(result.Skipped, skip => skip.SourceId == "csharp").Reason);
        Assert.Equal(DocumentationSelection.OtherFramework,
            Assert.Single(result.Skipped, skip => skip.SourceId == "unity-other-editor").Reason);
    }

    [Fact]
    public void A_version_it_cannot_compare_or_a_purpose_it_does_not_know_is_refused_outright()
    {
        Assert.Throws<DomainException>(() => DocumentationSelection.Select(DocumentationLanguage.Python, "three",
            KnowledgePurpose.Implementation, [Candidate("a", "3.13")], 4));
        Assert.Throws<DomainException>(() => DocumentationSelection.Select(DocumentationLanguage.Python, "3.13",
            (KnowledgePurpose)99, [Candidate("a", "3.13")], 4));
        Assert.Throws<DomainException>(() => DocumentationSelection.Select(DocumentationLanguage.Python, "3.13",
            KnowledgePurpose.Implementation, [Candidate("a", "3.13"), Candidate("a", "3.12")], 4));
        Assert.Throws<DomainException>(() => DocumentationSelection.Select(DocumentationLanguage.Python, "3.13",
            KnowledgePurpose.Implementation, [Candidate("a", "3.13")], 0));
    }

    [Fact]
    public void An_approved_passage_describes_itself_well_enough_to_be_chosen()
    {
        var profile = DocumentationProfileTests.Profile();
        var excerpt = DocumentationPage.Excerpts(DocumentationFixtures.Page(DocumentationFixtures.CsvLibrary))[0];
        const string url = "https://docs.python.org/3.13/library/csv.html";
        var snapshot = DocumentationPage.Snapshots(profile, "3.13", url, "3.13", [excerpt], Retrieved,
            DocumentationCacheStatus.Fetched, Now)[0];
        var staged = StagedDocumentation.Stage(HexId.New(), ProjectId.New(), profile, snapshot, excerpt, 7,
            Sha256Hex.Of("read event").Value, Now);
        var draft = DocumentationApproval.Draft(staged, profile, [KnowledgePurpose.Implementation],
            "nomic-embed-text:v1.5", Sha256Hex.Of("model").Value, Now);

        // The revision line the approval wrote is the one selection reads back, with no guessing.
        var reference = DocumentationApproval.Reference(draft.Provenance!);
        Assert.Equal(profile.ProfileId, reference.ProfileId);
        Assert.Equal(profile.ProfileVersion, reference.ProfileVersion);
        Assert.Equal("3.13", reference.DocumentVersion);
        Assert.Equal(url, reference.Locator);
        Assert.Equal(snapshot.ContentSha256[..16], reference.ContentDigest);
        Assert.Equal(snapshot.Digest(profile, Now), reference.SnapshotSha256);
    }

    [Fact]
    public void A_provenance_that_is_not_a_documentation_reference_is_not_read_as_one()
    {
        var today = DateOnly.FromDateTime(Now.UtcDateTime);
        var documentation = new KnowledgeProvenance(KnowledgeOrigin.AuthoritativeDocumentation,
            KnowledgeClaim.Reference, "https://docs.python.org/3.13/library/csv.html", "3.13 @ " +
            Sha256Hex.Of("text").Value[..16] + " (python-library-reference v1)", "PSF-2.0", today,
            today.AddDays(180), "One version only.", [KnowledgePurpose.Implementation],
            [new(1, Sha256Hex.Of("read").Value)], Sha256Hex.Of("snapshot").Value);
        Assert.Equal("python-library-reference", DocumentationApproval.Reference(documentation).ProfileId);

        foreach (var revision in new[]
        {
            "3.13", "3.13 @ short (python-library-reference v1)", "3.13 @ " + Sha256Hex.Of("t").Value[..16],
            " @ " + Sha256Hex.Of("t").Value[..16] + " (python-library-reference v1)",
            "3.13 @ " + Sha256Hex.Of("t").Value[..16] + " (python-library-reference v0)",
            "3.13 @ " + Sha256Hex.Of("t").Value[..16] + " (python-library-reference)",
        })
        {
            Assert.Throws<DomainException>(() =>
                DocumentationApproval.Reference(documentation with { Revision = revision }));
        }

        Assert.Throws<DomainException>(() => DocumentationApproval.Reference(documentation with
        {
            Origin = KnowledgeOrigin.ProjectReference,
        }));
    }
}
