using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Application.Execution;

/// <summary>What one attempt would need, all of it recomputed by the host rather than supplied.</summary>
public sealed record GeneratedVerificationAttempt(GeneratedExecutionSubject Subject,
    GeneratedExecutionAuthorization Authorization, string Confirmation,
    VerificationAttemptReservation Reservation, VerificationReceipt? Receipt);

/// <summary>
/// Whether one attempt at verifying generated source may be admitted, and the stop that says it still
/// may not be run.
///
/// The non-executing admission in <c>tools/m4/static_web_evaluation_admission.mjs</c> names three
/// blockers. Two of them are decided here: the owner's durable authorization over this exact subject
/// (<c>DURABLE_OWNER_EXECUTION_AUTHORIZATION_REQUIRED</c>) and whether a receipt came from a run on
/// this host (<c>HOST_PROVENANCE_NOT_ESTABLISHED</c>). The third,
/// <c>EXECUTION_ADAPTER_NOT_QUALIFIED</c>, is not decided here and is not decided by code: it is lifted
/// by the owner, once the adapter has been qualified on their host, and until then this ends in the
/// same refusal <see cref="PilotConsentPreview.RequireClosedPolicy"/> ends in.
///
/// Every check runs before that refusal on purpose. A gate that is closed anyway is exactly where a
/// mistake hides, so the conditions are proved now, while nothing can run, rather than written at the
/// moment the stop comes out.
/// </summary>
public static class GeneratedVerificationAdmission
{
    /// <summary>The blocker the owner lifts, by hand, after qualifying the adapter. Nothing in code clears it.</summary>
    public const string AdapterBlocker = "EXECUTION_ADAPTER_NOT_QUALIFIED";

    /// <summary>
    /// Checks everything that can be checked and then refuses. <paramref name="readUtc"/> is when the
    /// host read the authorization back, which must be at or after it was granted.
    /// </summary>
    public static void RequireClosed(GeneratedVerificationAttempt attempt, DateTimeOffset readUtc,
        DateTimeOffset now)
    {
        _ = Admissible(attempt, readUtc, now);

        // The adapter is not qualified. This is the second stop, and it is unconditional: everything
        // above it may hold and generated source still does not run.
        throw new DomainException(ErrorCode.EvaluationExecutionAdapterNotQualified);
    }

    /// <summary>
    /// What would be admitted if the adapter were qualified: the receipt, checked against the host's own
    /// reservation. Separated from the stop so it can be proved while the stop is still there -- and so
    /// that lifting the stop is a one-line change that adds no new reasoning.
    /// </summary>
    public static VerificationReceipt Admissible(GeneratedVerificationAttempt attempt, DateTimeOffset readUtc,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        var subject = attempt.Subject.Require();

        // The profile has to be the one the registry qualified, at the version and images it pins. A
        // caller that names its own images is naming an evaluator nobody reviewed.
        var profile = RuntimeProfiles.Find(subject.ProfileId)
            ?? throw new DomainException(ErrorCode.EvaluationRuntimeUnqualified);
        if (profile.QualificationStatus != "QUALIFIED" || profile.Version != subject.ProfileVersion ||
            profile.ToolchainImageDigest != subject.ToolchainImageDigest ||
            profile.EvaluatorImageDigest != subject.EvaluatorImageDigest)
        {
            throw new DomainException(ErrorCode.EvaluationRuntimeUnqualified);
        }

        // The owner has to have said yes to this exact subject, before the host read it back, and the
        // yes has to be unspent. Then the receipt has to be about the attempt this host reserved.
        _ = attempt.Authorization.RequireCovers(subject, attempt.Confirmation, readUtc);
        if (attempt.Reservation.SubjectSha256 != subject.Digest())
        {
            throw new DomainException(ErrorCode.VerificationHostProvenanceUnestablished);
        }

        return VerificationHostProvenance.Require(attempt.Receipt, attempt.Reservation, subject, now);
    }
}
