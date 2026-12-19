using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class KnowledgeJobGrantTests
{
    private static KnowledgeJobGrant Grant() => new(ProjectId.New().Value, HexId.New(), AgentRole.SoftwareEngineer,
        Hash("work"), "qwen3.5:9b", Hash("model"), "nomic-embed-text:v1.5", Hash("embedding"), "Reference question",
        [new KnowledgeJobSourcePin(HexId.New(), 1, Hash("approval"), Hash("index"))]);

    private static string Hash(string value) => Sha256Hex.Of(value).Value;

    [Fact]
    public void Confirmation_binds_every_job_scope_field()
    {
        var grant = Grant();
        var phrase = grant.Confirmation();
        var project = ProjectId.Parse(grant.ProjectId);
        grant.RequireBinding(project, grant.Role, grant.WorkSha256, grant.Model, grant.ModelDigest, phrase);
        foreach (var changed in new[]
        {
            grant with { ProjectId = ProjectId.New().Value },
            grant with { RequestId = HexId.New() },
            grant with { Role = AgentRole.QaEngineer },
            grant with { WorkSha256 = Hash("new work") },
            grant with { Model = "qwen3.5:4b" },
            grant with { ModelDigest = Hash("new digest") },
            grant with { EmbeddingModel = "nomic-embed-text:latest" },
            grant with { EmbeddingDigest = Hash("new embedding") },
            grant with { Query = "Different question" },
            grant with { Sources = [grant.Sources[0] with { Version = 2 }] },
            grant with { Sources = [grant.Sources[0] with { ApprovalSha256 = Hash("new approval") }] },
            grant with { Sources = [grant.Sources[0] with { IndexSha256 = Hash("new index") }] },
        })
        {
            Assert.NotEqual(phrase, changed.Confirmation());
            Assert.Throws<DomainException>(() => changed.RequireBinding(project, grant.Role, grant.WorkSha256,
                grant.Model, grant.ModelDigest, phrase));
        }
    }

    [Fact]
    public void Invalid_or_ambiguous_job_grants_are_refused()
    {
        var grant = Grant();
        foreach (var changed in new[]
        {
            grant with { Role = AgentRole.ProductOwner },
            grant with { RequestId = "invalid" },
            grant with { Model = "qwen3:cloud" },
            grant with { WorkSha256 = "invalid" },
            grant with { Query = "" },
            grant with { Query = new string('x', 2001) },
            grant with { Sources = [] },
            grant with { Sources = [grant.Sources[0], grant.Sources[0]] },
            grant with { Sources = [grant.Sources[0] with { IndexSha256 = "invalid" }] },
        })
        {
            Assert.Throws<DomainException>(() => changed.Digest());
        }
    }
}
