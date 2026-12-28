using System.Text.Json;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Knowledge;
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
            JsonSerializer.Serialize(new { citationId = "K1", kind = "projectReference", Text = "Use SQLite WAL." }), message);
        Assert.Contains("projectReference is an approved project rule", KnowledgePacket.Policy([Citation("Use SQLite WAL.")]),
            StringComparison.Ordinal);
    }

    [Fact]
    public void An_official_fact_says_what_it_is_and_which_version_it_describes()
    {
        var citation = Citation("A reader object is an iterator.", new DocumentationCitation("NormativeReference",
            "Python", "3.13", "https://docs.python.org/3.13/library/csv.html",
            Sha256Hex.Of("snapshot").Value));

        var message = KnowledgePacket.Message(citation, 1);
        var json = JsonDocument.Parse(message[(KnowledgePacket.Header.Length + 1)..]).RootElement;

        Assert.Equal("K2", json.GetProperty("citationId").GetString());
        Assert.Equal("officialDocumentation", json.GetProperty("kind").GetString());
        Assert.Equal("NormativeReference", json.GetProperty("authority").GetString());
        Assert.Equal("Python", json.GetProperty("language").GetString());
        Assert.Equal("3.13", json.GetProperty("documentVersion").GetString());
        Assert.Equal("https://docs.python.org/3.13/library/csv.html", json.GetProperty("source").GetString());
        Assert.Equal(Sha256Hex.Of("snapshot").Value, json.GetProperty("snapshotSha256").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("profileId").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("profileSha256").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("registrySha256").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("framework").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("frameworkVersion").ValueKind);
        // The text field is written exactly as project knowledge writes it, so one reader handles both.
        Assert.Equal(citation.Text, json.GetProperty("Text").GetString());

        // And the packet tells the agent what an official fact is not: a rule, a decision or a proof.
        var policy = KnowledgePacket.Policy([Citation("Use SQLite WAL."), citation]);
        Assert.Contains("not a project rule", policy, StringComparison.Ordinal);
        Assert.Contains("conflict to report", policy, StringComparison.Ordinal);
        Assert.Contains("give each one's authority", policy, StringComparison.Ordinal);
        Assert.Contains("does not settle the question", policy, StringComparison.Ordinal);
    }

    [Fact]
    public void A_framework_documentation_fact_names_the_exact_framework_layer()
    {
        var citation = Citation("Use the approved React guidance.", new DocumentationCitation(
            "OfficialEcosystem", "JavaScript", "ES2022", "https://react.dev/learn/",
            Sha256Hex.Of("react snapshot").Value, DocumentationFramework.React, "19.3.1"));

        var json = JsonDocument.Parse(KnowledgePacket.Message(citation, 0)
            [(KnowledgePacket.Header.Length + 1)..]).RootElement;

        Assert.Equal("React", json.GetProperty("framework").GetString());
        Assert.Equal("19.3.1", json.GetProperty("frameworkVersion").GetString());
    }

    [Fact]
    public void An_official_fact_preserves_the_profile_and_registry_bindings()
    {
        var profile = Sha256Hex.Of("react profile").Value;
        var registry = Sha256Hex.Of("reviewed registry").Value;
        var citation = Citation("Use the approved React guidance.", new DocumentationCitation(
            "OfficialEcosystem", "JavaScript", "19.3.1", "https://react.dev/reference/react/useEffect",
            Sha256Hex.Of("react snapshot").Value, DocumentationFramework.React, "19.3.1",
            "react-best-practices", profile, registry));

        var json = JsonDocument.Parse(KnowledgePacket.Message(citation, 0)
            [(KnowledgePacket.Header.Length + 1)..]).RootElement;

        Assert.Equal("react-best-practices", json.GetProperty("profileId").GetString());
        Assert.Equal(profile, json.GetProperty("profileSha256").GetString());
        Assert.Equal(registry, json.GetProperty("registrySha256").GetString());
    }

    [Fact]
    public void A_Unity_fact_keeps_CSharp_and_editor_version_distinct_in_the_packet()
    {
        var citation = Citation("MonoBehaviour lifecycle methods are called by the Unity runtime.",
            new DocumentationCitation("OfficialGuide", "CSharp", "12",
                "https://docs.unity3d.com/6000.7/Documentation/Manual/", Sha256Hex.Of("unity snapshot").Value,
                DocumentationFramework.Unity, "6000.7.1f1"));

        var json = JsonDocument.Parse(KnowledgePacket.Message(citation, 0)
            [(KnowledgePacket.Header.Length + 1)..]).RootElement;

        Assert.Equal("officialDocumentation", json.GetProperty("kind").GetString());
        Assert.Equal("CSharp", json.GetProperty("language").GetString());
        Assert.Equal("12", json.GetProperty("documentVersion").GetString());
        Assert.Equal("Unity", json.GetProperty("framework").GetString());
        Assert.Equal("6000.7.1f1", json.GetProperty("frameworkVersion").GetString());
        Assert.Contains("not a project rule", KnowledgePacket.Policy([citation]), StringComparison.Ordinal);
    }

    [Fact]
    public void Institutional_learning_is_explicitly_separate_from_project_rules()
    {
        var citation = Citation("A prior review observed this edge case.") with
        {
            Kind = KnowledgeCitationKind.InstitutionalLearning,
        };

        var json = JsonDocument.Parse(KnowledgePacket.Message(citation, 0)[(KnowledgePacket.Header.Length + 1)..]).RootElement;
        Assert.Equal("institutionalLearning", json.GetProperty("kind").GetString());
        Assert.Contains("not independent verification", KnowledgePacket.SeparationPolicy, StringComparison.Ordinal);
    }
}
