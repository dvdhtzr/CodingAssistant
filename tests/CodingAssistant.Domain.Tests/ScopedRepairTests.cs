using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class ScopedRepairTests
{
    private static EngineeringSourceFile Source(string path, string content) =>
        new(path, "Existing source", content, Sha256Hex.Of(content).Value, "notes-page", "");

    private static EngineeringChangeSet Changes(string path, string content) =>
        new("Repairs the approved source defect.", [new EngineeringFileChange(path, "Repair the defect", content)], []);

    [Fact]
    public void Replacement_preserves_unaffected_source_and_parent()
    {
        var source = new[] { Source("index.html", "<p>old</p>\n"), Source("app.js", "let x = 1;\n") };
        var result = ScopedRepair.Validate(source, SourceFingerprints.Of(source), ["index.html"],
            Changes("index.html", "<p>new</p>"));
        Assert.Equal("<p>new</p>\n", Assert.Single(result.Files).Content);
        Assert.Equal("<p>old</p>\n", source[0].Content);
        Assert.Equal("let x = 1;\n", source[1].Content);
    }

    [Theory]
    [InlineData("INDEX.html")]
    [InlineData("app.js")]
    [InlineData("new.js")]
    public void Rejects_paths_outside_exact_scope(string path)
    {
        var source = new[] { Source("index.html", "<p>old</p>\n"), Source("app.js", "let x = 1;\n") };
        Assert.Throws<DomainException>(() => ScopedRepair.Validate(source, SourceFingerprints.Of(source),
            ["index.html"], Changes(path, "<p>new</p>")));
    }

    [Fact]
    public void Rejects_stale_source_and_empty_scope()
    {
        var source = new[] { Source("index.html", "<p>old</p>\n") };
        var changes = Changes("index.html", "<p>new</p>");
        Assert.Throws<DomainException>(() => ScopedRepair.Validate(source, Sha256Hex.Of("stale").Value, ["index.html"], changes));
        Assert.Throws<DomainException>(() => ScopedRepair.Validate(source, SourceFingerprints.Of(source), [], changes));
    }

    [Fact]
    public void Rejects_tampered_content_and_no_op_repair()
    {
        var original = Source("index.html", "<p>old</p>\n");
        var source = new[] { original };
        var digest = SourceFingerprints.Of(source);
        Assert.Throws<DomainException>(() => ScopedRepair.Validate([original with { Content = "<p>tampered</p>\n" }],
            digest, ["index.html"], Changes("index.html", "<p>new</p>")));
        Assert.Throws<DomainException>(() => ScopedRepair.Validate(source, digest, ["index.html"], Changes("index.html", "<p>old</p>")));
    }
}
