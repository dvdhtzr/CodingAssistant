using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Domain.Tests;

public sealed class RepairRecheckGateTests
{
    private const string Repaired = "<!doctype html><html><body><h2>Saved notes</h2></body></html>";

    private static EngineeringFinding Finding(string path, string evidence) =>
        new("LeadSoftwareEngineer", path, "sha", "Major", "Correctness", 1, "requirement", evidence, "recommendation",
            null, null, null);

    private static EngineeringSourceFile File(string path, string content) =>
        new(path, "Browser entry point", content, "sha", "work", "2026-12-03T00:00:00Z");

    [Fact]
    public void Finding_outside_the_authorized_paths_is_out_of_scope_even_when_its_excerpt_is_present()
    {
        var files = new[] { File("app.js", "<h1>Notes</h1>") };

        Assert.Equal("OutOfScope", RepairRecheckGate.Evaluate(Finding("app.js", "<h1>Notes</h1>"), files, ["index.html"]));
    }

    [Fact]
    public void Cited_excerpt_still_present_in_the_repaired_file_is_not_addressed_by_the_gate()
    {
        var files = new[] { File("index.html", "<h1>Notes</h1>") };

        Assert.Equal("ExcerptPresent", RepairRecheckGate.Evaluate(Finding("index.html", "<h1>Notes</h1>"), files, ["index.html"]));
    }

    [Fact]
    public void Cited_excerpt_removed_from_the_repaired_file_passes_the_gate_for_model_review()
    {
        var files = new[] { File("index.html", Repaired) };

        Assert.Equal("Passed", RepairRecheckGate.Evaluate(Finding("index.html", "<h1>Notes</h1>"), files, ["index.html"]));
    }

    [Fact]
    public void Authorized_finding_whose_file_is_missing_from_the_repaired_source_is_missing_not_passed()
    {
        Assert.Equal("Missing", RepairRecheckGate.Evaluate(Finding("index.html", "<h1>Notes</h1>"), [], ["index.html"]));
    }

    [Theory]
    [InlineData("NonBlockingImprovement")]
    [InlineData("SpecificationAmbiguity")]
    [InlineData("PlanChangeRequired")]
    [InlineData("NeedsVerification")]
    public void Owner_classifying_a_finding_as_anything_but_a_defect_settles_it(string classification) =>
        Assert.True(RepairRecheckGate.SettledByOwner(classification));

    [Fact]
    public void Owner_classifying_a_finding_as_a_defect_leaves_it_for_the_recheck() =>
        Assert.False(RepairRecheckGate.SettledByOwner("ImplementationDefect"));

    [Fact]
    public void An_unclassified_finding_is_not_settled_by_the_owner() =>
        Assert.False(RepairRecheckGate.SettledByOwner(null));
}
