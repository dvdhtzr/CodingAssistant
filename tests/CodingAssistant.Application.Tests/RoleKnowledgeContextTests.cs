using System.Text.Json;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

public sealed class RoleKnowledgeContextTests
{
    [Fact]
    public void Context_digest_and_durable_citation_evidence_bind_profile_and_registry_metadata()
    {
        var profileSha256 = Sha256Hex.Of("react profile").Value;
        var registrySha256 = Sha256Hex.Of("reviewed registry").Value;
        var context = Context(profileSha256, registrySha256);
        var changed = Context(Sha256Hex.Of("changed profile").Value, registrySha256);

        Assert.NotEqual(context.Digest(), changed.Digest());

        var events = new RoleKnowledgeEvidence(context, HexId.New(), Sha256Hex.Of("response").Value)
            .Activities("plan", Sha256Hex.Of("artifact").Value, DateTimeOffset.UtcNow);
        var citation = JsonDocument.Parse(events[1].PayloadJson).RootElement;
        Assert.Equal("react-best-practices", citation.GetProperty("documentation").GetProperty("ProfileId")
            .GetString());
        Assert.Equal(profileSha256, citation.GetProperty("documentation").GetProperty("ProfileSha256")
            .GetString());
        Assert.Equal(registrySha256, citation.GetProperty("documentation").GetProperty("RegistrySha256")
            .GetString());
    }

    private static RoleKnowledgeContext Context(string profileSha256, string registrySha256)
    {
        var projectId = ProjectId.New();
        var sourceId = HexId.New();
        var query = "React useEffect dependency guidance";
        var model = "qwen3.5:9b";
        var modelDigest = Sha256Hex.Of("model").Value;
        var workSha256 = Sha256Hex.Of("work").Value;
        var sourceSha256 = Sha256Hex.Of("source").Value;
        var text = "The dependency list includes every reactive value referenced by the effect.";
        var querySha256 = Sha256Hex.Of(query).Value;
        var preview = new KnowledgeSearchPreview("SEARCH ROLE KNOWLEDGE " + Sha256Hex.Of("confirmation").Value,
            querySha256, model, modelDigest);
        var request = new KnowledgeSearchRequest(query,
            [new KnowledgeSourceSelection(sourceId, 1, Sha256Hex.Of("approval").Value)],
            preview.Confirmation, 2);
        var citation = new KnowledgeCitation(sourceId, 1, "useEffect", sourceSha256,
            request.Sources[0].ApprovalSha256, Sha256Hex.Of("index").Value, 0,
            Sha256Hex.Of(text).Value, text, .9)
        {
            Kind = KnowledgeCitationKind.OfficialDocumentation,
            Documentation = new DocumentationCitation("OfficialEcosystem", "JavaScript", "19.3.1",
                "https://react.dev/reference/react/useEffect", Sha256Hex.Of("snapshot").Value,
                DocumentationFramework.React, "19.3.1", "react-best-practices", profileSha256,
                registrySha256),
        };
        var search = new KnowledgeSearchResult(querySha256, model, modelDigest, HexId.New(), [citation])
        {
            RoleQueryNonce = HexId.New(),
        };
        return new RoleKnowledgeContext(projectId,
            new RoleKnowledgeScope(AgentRole.ProductOwner, KnowledgePurpose.Requirements, workSha256, model,
                modelDigest), request, preview, search, "role-knowledge:" + HexId.New())
        {
            TargetDigest = Sha256Hex.Of("target").Value,
        };
    }
}
