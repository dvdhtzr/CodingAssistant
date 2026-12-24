using System.Text;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Domain.Tests;

public sealed class DocumentationExcerptTests
{
    private const int Limit = KnowledgeSourceApproval.MaximumSourceBytes;

    private static string Page(string body) =>
        "<title>A long page</title><h1>Heading</h1>" + body;

    [Fact]
    public void Every_passage_fits_what_one_approved_source_may_carry()
    {
        var excerpts = DocumentationPage.Excerpts(DocumentationFixtures.Page(DocumentationFixtures.CsvLibrary));
        Assert.NotEmpty(excerpts);
        Assert.All(excerpts, excerpt =>
        {
            Assert.True(Encoding.UTF8.GetByteCount(excerpt.Text) <= Limit);
            Assert.Equal(Sha256Hex.Of(excerpt.Text).Value, excerpt.TextSha256);
            Assert.Equal(excerpt.HeadingPath[^1], excerpt.Title);
            Assert.True(excerpt.Title.Length <= KnowledgeSourceApproval.MaximumTitleCharacters);
            Assert.NotEmpty(excerpt.Text);
        });
        Assert.Equal([.. Enumerable.Range(0, excerpts.Count)], excerpts.Select(e => e.Ordinal));
    }

    [Fact]
    public void A_long_section_splits_at_paragraphs_before_it_splits_a_paragraph()
    {
        var paragraph = new string('a', 3_000);
        var excerpts = DocumentationPage.Excerpts(Page(string.Concat(
            Enumerable.Repeat("<p>" + paragraph + "</p>", 5))));

        // Two whole paragraphs fit, a third does not: 3,000 characters each against 8,192 bytes.
        Assert.Equal(3, excerpts.Count);
        Assert.All(excerpts, excerpt => Assert.True(Encoding.UTF8.GetByteCount(excerpt.Text) <= Limit));

        // Whole paragraphs, kept whole, and all of them.
        Assert.All(excerpts, excerpt => Assert.All(excerpt.Text.Split("\n\n"), part => Assert.Equal(paragraph, part)));
        Assert.Equal(5, excerpts.Sum(excerpt => excerpt.Text.Split("\n\n").Length));

        // The heading path travels with every passage of the section.
        Assert.All(excerpts, excerpt => Assert.Equal(["A long page", "Heading"], excerpt.HeadingPath));
    }

    [Fact]
    public void One_paragraph_too_long_to_fit_is_cut_at_a_space_and_never_mid_word()
    {
        var word = "reproducible ";
        var excerpts = DocumentationPage.Excerpts(Page("<p>" + string.Concat(Enumerable.Repeat(word, 900)) + "</p>"));

        Assert.True(excerpts.Count > 1);
        Assert.All(excerpts, excerpt =>
        {
            Assert.True(Encoding.UTF8.GetByteCount(excerpt.Text) <= Limit);
            Assert.All(excerpt.Text.Split(' '), part => Assert.Equal("reproducible", part));
        });
    }

    [Fact]
    public void A_passage_of_a_page_is_a_draft_the_existing_approval_path_accepts()
    {
        var excerpt = DocumentationPage.Excerpts(
            DocumentationFixtures.Page(DocumentationFixtures.CsvLibrary))[0];
        var draft = DocumentationPage.Draft(ProjectId.New(), HexId.New(), excerpt, "nomic-embed-text:v1.5",
            Sha256Hex.Of("model").Value);

        var preview = KnowledgeSourceApproval.Preview(draft);
        Assert.Equal(1, preview.Version);
        Assert.True(preview.ChunkCount >= 1);
        Assert.Equal(Sha256Hex.Of(excerpt.Text).Value, preview.SourceSha256);
        Assert.StartsWith("APPROVE KNOWLEDGE ", preview.Confirmation, StringComparison.Ordinal);

        // The owner still approves it exactly, as for any other source: nothing here approves itself.
        Assert.Throws<DomainException>(() => KnowledgeSourceVersion.Approve(draft, "APPROVE KNOWLEDGE wrong",
            DateTimeOffset.UnixEpoch));
        var version = KnowledgeSourceVersion.Approve(draft, preview.Confirmation, DateTimeOffset.UnixEpoch);
        version.RequireCurrent(preview.ApprovalSha256);
        Assert.Equal(excerpt.Text, version.Text);
    }

    [Fact]
    public void A_page_with_nothing_to_read_has_no_passages()
    {
        Assert.Throws<DomainException>(() => DocumentationPage.Excerpts("<title>T</title><h1>H</h1>"));
        Assert.Throws<DomainException>(() => DocumentationPage.Excerpts(null));
    }
}
