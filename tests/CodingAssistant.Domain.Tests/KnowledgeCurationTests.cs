using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class KnowledgeCurationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static KnowledgeSourceDraft Draft() => new(ProjectId.New(), HexId.New(), 0, null,
        "Reference", "Inert reference text", "nomic-embed-text:v1.5", Sha256Hex.Of("model").Value);

    private static KnowledgeProvenance Reference() => new(KnowledgeOrigin.AuthoritativeDocumentation,
        KnowledgeClaim.Reference, "https://learn.microsoft.com/dotnet/", ".NET 10", "Owner-reviewed license",
        new DateOnly(2026, 12, 10), new DateOnly(2027, 1, 10), "Owner-attested excerpt; not execution authority.",
        // One pointer, to the host read that produced the passage: the curation record requires exactly
        // one for this origin, so documentation with none, or with two, is not a provenance at all.
        [KnowledgePurpose.Requirements, KnowledgePurpose.Architecture],
        [new(1, Sha256Hex.Of("read event").Value)], Sha256Hex.Of("snapshot").Value);

    [Fact]
    public void Legacy_approval_is_unchanged_and_does_not_grant_new_roles()
    {
        var draft = Draft();
        var legacy = KnowledgeSourceApproval.Preview(draft);
        var expected = CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-source-v1",
            projectId = draft.ProjectId.Value,
            draft.SourceId,
            version = 1,
            draft.PreviousApprovalSha256,
            draft.Title,
            sourceSha256 = legacy.SourceSha256,
            draft.Model,
            draft.ModelDigest,
            purpose = "SolutionArchitect.Architecture",
        }).Value;
        Assert.Equal(expected, legacy.ApprovalSha256);
        var row = KnowledgeSourceVersion.Approve(draft, legacy.Confirmation, Now);
        row.RequireCurrent(expected);
        KnowledgeCuration.RequireUse(null, AgentRole.SolutionArchitect, KnowledgePurpose.Architecture, Now);
        Assert.Throws<DomainException>(() => KnowledgeCuration.RequireUse(null, AgentRole.ProductOwner,
            KnowledgePurpose.Requirements, Now));
    }

    [Fact]
    public void Curated_metadata_is_immutable_and_exact_confirmation_binds_role_scope()
    {
        var draft = Draft() with { Provenance = Reference() };
        var preview = KnowledgeSourceApproval.Preview(draft);
        var changed = draft with { Provenance = Reference() with { Purposes = [KnowledgePurpose.Planning] } };
        Assert.NotEqual(preview.ApprovalSha256, KnowledgeSourceApproval.Preview(changed).ApprovalSha256);
        Assert.Throws<DomainException>(() => KnowledgeSourceVersion.Approve(changed, preview.Confirmation, Now));
        var row = KnowledgeSourceVersion.Approve(draft, preview.Confirmation, Now);
        row.RequireCurrent(preview.ApprovalSha256);
        Assert.Equal(KnowledgeCuration.Serialize(Reference()), row.ProvenanceJson);
        KnowledgeCuration.RequireUse(row.ProvenanceJson, AgentRole.ProductOwner, KnowledgePurpose.Requirements, Now);
        Assert.Throws<DomainException>(() => KnowledgeCuration.RequireUse(row.ProvenanceJson, AgentRole.ProductOwner,
            KnowledgePurpose.Architecture, Now));
        Assert.Throws<DomainException>(() => KnowledgeCuration.RequireUse(row.ProvenanceJson, AgentRole.SoftwareEngineer,
            KnowledgePurpose.Implementation, Now));
        Assert.Throws<DomainException>(() => KnowledgeCuration.RequireUse(row.ProvenanceJson, AgentRole.ProductOwner,
            KnowledgePurpose.Requirements, Now.AddDays(32)));
    }

    [Fact]
    public void Invalid_provenance_never_becomes_an_approval()
    {
        var source = Reference();
        foreach (var value in new[]
        {
            source with { Locator = "http://example.com/" },
            source with { Locator = "https://user:password@example.com/" },
            source with { Locator = "https://example.com/?token=secret" },
            source with { Revision = "" },
            source with { SnapshotSha256 = null },
            source with { License = "" },
            source with { Limitations = "" },
            source with { Claim = KnowledgeClaim.AcceptedDecision },
            source with { Purposes = [KnowledgePurpose.Requirements, KnowledgePurpose.Requirements] },
            source with { ReviewBy = source.ReviewedOn.AddYears(2) },
            source with { Evidence = [] },
            source with { Evidence = [new(1, Sha256Hex.Of("read event").Value), new(2, Sha256Hex.Of("another").Value)] },
            source with { Origin = KnowledgeOrigin.ProjectReference, Revision = "unversioned", Evidence = [] },
            source with { Origin = KnowledgeOrigin.InstitutionalLearning, Claim = KnowledgeClaim.Observation,
                Revision = Sha256Hex.Of("revision").Value, Evidence = [] },
            source with { Origin = KnowledgeOrigin.InstitutionalLearning, Claim = KnowledgeClaim.Observation,
                Revision = Sha256Hex.Of("revision").Value,
                Purposes = [KnowledgePurpose.IndependentQaReview],
                Evidence = [new(1, Sha256Hex.Of("evidence").Value)] },
        })
        {
            Assert.Throws<DomainException>(() => KnowledgeCuration.Serialize(value));
        }
    }

    [Theory]
    [InlineData(KnowledgePurpose.Requirements, AgentRole.ProductOwner)]
    [InlineData(KnowledgePurpose.Architecture, AgentRole.SolutionArchitect)]
    [InlineData(KnowledgePurpose.Planning, AgentRole.TechnicalLead)]
    [InlineData(KnowledgePurpose.Implementation, AgentRole.SoftwareEngineer)]
    [InlineData(KnowledgePurpose.IndependentLeadReview, AgentRole.LeadSoftwareEngineer)]
    [InlineData(KnowledgePurpose.IndependentQaReview, AgentRole.QaEngineer)]
    public void Role_matrix_is_closed(KnowledgePurpose purpose, AgentRole role) =>
        Assert.Equal(role, KnowledgeCuration.Role(purpose));
}
