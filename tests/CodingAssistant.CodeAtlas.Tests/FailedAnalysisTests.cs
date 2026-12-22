namespace CodingAssistant.CodeAtlas.Tests;

public sealed class FailedAnalysisTests
{
    [Fact]
    public void A_failed_analysis_keeps_the_graph_and_reports_what_went_wrong_without_the_message()
    {
        var graph = new AtlasSnapshot("run", "revision", "Partial", [], [], ["EARLIER"]);
        var step = new CodeAtlasIndexer.Enrichment("SEMANTIC_ANALYSIS_UNAVAILABLE",
            (_, _) => throw new InvalidOperationException("private source text", new FormatException("private source text")));

        var result = step.Apply(graph, []);

        Assert.Equal(["EARLIER", "SEMANTIC_ANALYSIS_UNAVAILABLE:InvalidOperationException < FormatException"], result.Diagnostics);
        Assert.Equal(graph with { Diagnostics = result.Diagnostics }, result);
    }
}
