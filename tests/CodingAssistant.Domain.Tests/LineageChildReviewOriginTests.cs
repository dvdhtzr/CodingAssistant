using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed partial class DelegatedRepairGrantTests
{
    [Fact]
    public void Fresh_child_review_origin_binds_handoff_epoch_role_and_exact_predecessor()
    {
        var (authority, previous, cycle, convergence) = HandoffFixture();
        var handoff = LineageCoordinationHandoff.Capture(authority, previous, HexId.New(),
            cycle.Child!, cycle, convergence);
        var child = previous.Continue(handoff, Now.AddSeconds(1));
        var lead = LineageChildReviewOrigin.Capture(authority, handoff, child, AgentRole.LeadSoftwareEngineer,
            handoff.RecheckJobId, handoff.RecheckBindingSha256);
        Assert.Equal(handoff.Digest(), lead.HandoffSha256);
        Assert.Equal(authority.ApprovalSha256, lead.AuthorizationSha256);
        Assert.Equal(child.Binding(), lead.Source);
        Assert.Equal(child.Id, lead.SessionId);
        Assert.Equal(1, lead.SessionRevision);
        Assert.Throws<DomainException>(() => LineageChildReviewOrigin.Capture(authority, handoff, child,
            AgentRole.LeadSoftwareEngineer, HexId.New(), handoff.RecheckBindingSha256));
        Assert.Throws<DomainException>(() => LineageChildReviewOrigin.Capture(authority, handoff, child,
            AgentRole.LeadSoftwareEngineer, handoff.RecheckJobId, Sha256Hex.Of("wrong binding").Value));
        Assert.Throws<DomainException>(() => LineageChildReviewOrigin.Capture(authority, handoff, child,
            AgentRole.SoftwareEngineer, handoff.RecheckJobId, handoff.RecheckBindingSha256));
        child.Interrupt(Now.AddSeconds(2));
        Assert.Throws<DomainException>(() => LineageChildReviewOrigin.Capture(authority, handoff, child,
            AgentRole.LeadSoftwareEngineer, handoff.RecheckJobId, handoff.RecheckBindingSha256));
        Assert.Single(authority.Admissions());
    }
}
