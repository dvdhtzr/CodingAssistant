using CodingAssistant.Domain;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class ObservatoryRecordingPolicyTests
{
    [Fact]
    public void Default_and_unqualified_recording_cannot_admit_content()
    {
        var policy = RecordingPolicy.Default(ProjectId.New());
        Assert.Equal(0, policy.Revision);
        Assert.Equal(RecordingLevel.Operational, policy.Level);
        Assert.False(policy.Allows(policy.ProjectId, 0, CaptureClassification.Context, true));
        var error = Assert.Throws<DomainException>(() =>
            policy.Change(0, RecordingLevel.Detailed, policy.ConfirmationFor(RecordingLevel.Detailed), false));
        Assert.Equal(ErrorCode.InvalidState, error.Error);
        Assert.Throws<DomainException>(() => RecordingPolicy.Restore(policy.ProjectId, 0, RecordingLevel.FullProtocol));
    }

    [Fact]
    public void Consent_is_exact_project_revision_level_and_qualification_bound()
    {
        var policy = RecordingPolicy.Default(ProjectId.New());
        var other = RecordingPolicy.Default(ProjectId.New());
        Assert.Equal(ErrorCode.ApprovalMismatch, Assert.Throws<DomainException>(() =>
            policy.Change(0, RecordingLevel.Detailed, other.ConfirmationFor(RecordingLevel.Detailed), true)).Error);
        var detailed = policy.Change(0, RecordingLevel.Detailed, policy.ConfirmationFor(RecordingLevel.Detailed), true);
        Assert.Equal(1, detailed.Revision);
        Assert.True(detailed.Allows(policy.ProjectId, 1, CaptureClassification.Context, true));
        Assert.False(detailed.Allows(other.ProjectId, 1, CaptureClassification.Context, true));
        Assert.False(detailed.Allows(policy.ProjectId, 0, CaptureClassification.Context, true));
        Assert.False(detailed.Allows(policy.ProjectId, 1, CaptureClassification.Context, false));
        Assert.False(detailed.Allows(policy.ProjectId, 1, CaptureClassification.ProviderRequest, true));
        Assert.False(detailed.Allows(policy.ProjectId, 1, (CaptureClassification)999, true));
        Assert.Equal(ErrorCode.StaleRevision, Assert.Throws<DomainException>(() =>
            detailed.Change(0, RecordingLevel.Operational, detailed.ConfirmationFor(RecordingLevel.Operational), true)).Error);
        var full = detailed.Change(1, RecordingLevel.FullProtocol, detailed.ConfirmationFor(RecordingLevel.FullProtocol), true);
        Assert.True(full.Allows(policy.ProjectId, 2, CaptureClassification.ProviderResponse, true));
        var revoked = full.Change(2, RecordingLevel.Operational, full.ConfirmationFor(RecordingLevel.Operational), false);
        Assert.Equal(3, revoked.Revision);
        Assert.False(revoked.Allows(policy.ProjectId, 2, CaptureClassification.ProviderResponse, true));
        Assert.False(revoked.Allows(policy.ProjectId, 3, CaptureClassification.Context, true));
    }

    [Fact]
    public void Capture_identity_requires_current_consent_and_unexpired_exact_metadata()
    {
        var project = ProjectId.New();
        var policy = RecordingPolicy.Restore(project, 1, RecordingLevel.Detailed);
        var now = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        var identity = new CaptureIdentity(project, HexId.New(), HexId.New(), 1, null, 1,
            RecordingLevel.Detailed, CaptureClassification.Context, now, now.AddDays(7), true, false, 42);
        Assert.True(identity.IsCurrent(policy, now, true));
        Assert.False(identity.IsCurrent(policy, now.AddTicks(-1), true));
        Assert.False(identity.IsCurrent(policy, identity.ExpiresUtc, true));
        Assert.False(identity.IsCurrent(policy, now, false));
        Assert.False(identity.IsCurrent(RecordingPolicy.Restore(project, 2, RecordingLevel.Detailed), now, true));
        Assert.Throws<DomainException>(() => (identity with { Round = 0 }).Validate());
        Assert.Throws<DomainException>(() => (identity with { ExpiresUtc = now.AddDays(8) }).Validate());
        Assert.Throws<DomainException>(() => (identity with { PlaintextBytes = CaptureLimits.MaxCaptureBytes + 1 }).Validate());
        Assert.Throws<DomainException>(() => (identity with { Classification = CaptureClassification.ProviderResponse }).Validate());
        Assert.Throws<DomainException>(() => (identity with { Classification = CaptureClassification.AtlasResult }).Validate());
        (identity with { Classification = CaptureClassification.AtlasResult, ConsultationOrdinal = 2 }).Validate();
    }
}
