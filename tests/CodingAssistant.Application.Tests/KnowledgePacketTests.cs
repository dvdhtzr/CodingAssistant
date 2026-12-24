using System.Text.Json;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

/// <summary>
/// What a citation looks like inside a packet. An official fact says which version it describes and
/// what authority it carries; project knowledge is composed exactly as it was before documentation
/// existed, so a project with none sees no change at all.
/// </summary>
public sealed class KnowledgePacketTests
{
    private static KnowledgeCitation Citation(string text, DocumentationCitation? documentation = null) =>
        new(HexId.New(), 1, "csv - Reader objects", Sha256Hex.Of("source").Value, Sha256Hex.Of("approval").Value,
            Sha256Hex.Of("index").Value, 0, Sha256Hex.Of(text).Value, text, 0.9)
        {
            Documentation = documentation,
        };

    [Fact]
    public void Project_knowledge_is_written_exactly_as_it_always_was()
    {
        var message = KnowledgePacket.Message(Citation("Use SQLite WAL."), 0);

        Assert.Equal(KnowledgePacket.Header + "\n" +
            JsonSerializer.Serialize(new { citationId = "K1", Text = "Use SQLite WAL." }), message);
        Assert.Equal("", KnowledgePacket.Policy([Citation("Use SQLite WAL.")]));
    }

    [Fact]
    public void An_official_fact_says_what_it_is_and_which_version_it_describes()
    {
        var citation = Citation("A reader object is an iterator.", new DocumentationCitation("NormativeReference",
            "Python", "3.13", "https://docs.python.org/3.13/library/csv.html"));

        var message = KnowledgePacket.Message(citation, 1);
        var json = JsonDocument.Parse(message[(KnowledgePacket.Header.Length + 1)..]).RootElement;

        Assert.Equal("K2", json.GetProperty("citationId").GetString());
        Assert.Equal("officialDocumentation", json.GetProperty("kind").GetString());
        Assert.Equal("NormativeReference", json.GetProperty("authority").GetString());
        Assert.Equal("Python", json.GetProperty("language").GetString());
        Assert.Equal("3.13", json.GetProperty("documentVersion").GetString());
        Assert.Equal("https://docs.python.org/3.13/library/csv.html", json.GetProperty("source").GetString());
        // The text field is written exactly as project knowledge writes it, so one reader handles both.
        Assert.Equal(citation.Text, json.GetProperty("Text").GetString());

        // And the packet tells the agent what an official fact is not: a rule, a decision or a proof.
        var policy = KnowledgePacket.Policy([Citation("Use SQLite WAL."), citation]);
        Assert.Contains("not a project rule", policy, StringComparison.Ordinal);
        Assert.Contains("conflict to report", policy, StringComparison.Ordinal);
        Assert.Contains("give each one's authority", policy, StringComparison.Ordinal);
        Assert.Contains("does not settle the question", policy, StringComparison.Ordinal);
    }
}
