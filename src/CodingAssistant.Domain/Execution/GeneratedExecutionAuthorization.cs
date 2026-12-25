using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>
/// Everything one attempt at verifying generated source would be about, as one value. The digest of it
/// is what the owner authorizes, so an authorization cannot survive a change to any part: another
/// artifact, another plan, another evaluator, another image.
/// </summary>
public sealed record GeneratedExecutionSubject(string ArtifactSha256, string ScopeSha256,
    string ReviewBindingSha256, string PlanSha256, string ProfileId, string ProfileVersion,
    string ToolchainImageDigest, string EvaluatorImageDigest)
{
    /// <summary>The one digest the owner's phrase names. It covers every field, in a fixed order.</summary>
    public string Digest() => Sha256Hex.Of(string.Join('\n',
        "codingassistant-generated-execution-subject-v1", ArtifactSha256, ScopeSha256, ReviewBindingSha256,
        PlanSha256, ProfileId, ProfileVersion, ToolchainImageDigest, EvaluatorImageDigest)).Value;

    public GeneratedExecutionSubject Require()
    {
        _ = Sha256Hex.Parse(ArtifactSha256);
        _ = Sha256Hex.Parse(ScopeSha256);
        _ = Sha256Hex.Parse(ReviewBindingSha256);
        _ = Sha256Hex.Parse(PlanSha256);
        if (!Named(ProfileId) || !Named(ProfileVersion) || !Pinned(ToolchainImageDigest) || !Pinned(EvaluatorImageDigest))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    /// <summary>An image is named by its immutable digest, never by a tag that can move under it.</summary>
    private static bool Pinned(string? value) =>
        value is { Length: 71 } && value.StartsWith("sha256:", StringComparison.Ordinal)
        && Sha256Hex.IsValid(value["sha256:".Length..]);

    private static bool Named(string? value) =>
        value is { Length: > 0 and <= 80 } && value.Trim() == value;
}

/// <summary>
/// The owner's authorization to verify one exact piece of generated source, once.
///
/// It is deliberately not a flag and not a setting. Generated source is the one input nobody has
/// reviewed, so what authorizes running it has to name it: the phrase covers the artifact, the scope and
/// review it was produced under, the plan, the profile and both pinned image digests, through one
/// digest. Change any of those and the phrase is for something else.
///
/// It is also spent when it is used. An authorization that stays good is a standing permission to run
/// whatever the next attempt happens to be, which is the thing this exists to prevent.
/// </summary>
public sealed record GeneratedExecutionAuthorization(string AuthorizationId, string SubjectSha256,
    DateTimeOffset GrantedUtc, DateTimeOffset ExpiresUtc, string? SpentByAttemptId = null)
{
    /// <summary>How long one authorization can wait to be used. Long enough to read, short enough not to be furniture.</summary>
    public static readonly TimeSpan MaximumValidity = TimeSpan.FromHours(2);

    /// <summary>The phrase the owner types, and the only one that authorizes this subject.</summary>
    public string Confirmation() => "AUTHORIZE GENERATED VERIFICATION " + SubjectSha256;

    public GeneratedExecutionAuthorization Require()
    {
        _ = HexId.Require(AuthorizationId);
        _ = Sha256Hex.Parse(SubjectSha256);
        if (ExpiresUtc <= GrantedUtc || ExpiresUtc - GrantedUtc > MaximumValidity ||
            (SpentByAttemptId is { } attempt && HexId.Require(attempt).Length == 0))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    /// <summary>
    /// Checks this authorization against what the host has recomputed for itself, and against when the
    /// host read it. The phrase has to have been granted before that readback: an authorization that
    /// may arrive afterwards is one that can be granted for whatever the host turns out to be running.
    /// </summary>
    public GeneratedExecutionAuthorization RequireCovers(GeneratedExecutionSubject subject, string confirmation,
        DateTimeOffset readUtc)
    {
        ArgumentNullException.ThrowIfNull(subject);
        _ = Require();
        if (SpentByAttemptId is not null)
        {
            throw new DomainException(ErrorCode.GeneratedExecutionAuthorizationSpent);
        }

        if (SubjectSha256 != subject.Require().Digest() ||
            !string.Equals(confirmation, Confirmation(), StringComparison.Ordinal) ||
            GrantedUtc > readUtc || readUtc >= ExpiresUtc)
        {
            throw new DomainException(ErrorCode.GeneratedExecutionAuthorizationRequired);
        }

        return this;
    }

    /// <summary>Spends it on one attempt. A second attempt needs the owner to say so again.</summary>
    public GeneratedExecutionAuthorization Spend(string attemptId) =>
        SpentByAttemptId is null
            ? this with { SpentByAttemptId = HexId.Require(attemptId) }
            : throw new DomainException(ErrorCode.GeneratedExecutionAuthorizationSpent);
}
