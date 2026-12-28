using System.Collections.Frozen;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>
/// What this host wrote down before anything was started: which attempt it is, what it is about, and a
/// value only this host knew. The guest has to answer with that value, which is what makes a receipt
/// evidence about a run here rather than a document.
/// </summary>
public sealed record VerificationAttemptReservation(string AttemptId, string SubjectSha256, string ChallengeSha256,
    DateTimeOffset ReservedUtc)
{
    public VerificationAttemptReservation Require()
    {
        _ = HexId.Require(AttemptId);
        _ = Sha256Hex.Parse(SubjectSha256);
        _ = Sha256Hex.Parse(ChallengeSha256);
        return this;
    }
}

/// <summary>
/// A receipt as a guest produced it. Every field is read as a claim by the guest, never as a fact: this
/// type exists so those claims can be checked against what the host already knew.
/// </summary>
public sealed record VerificationReceipt(string AttemptId, string ChallengeSha256, string SubjectSha256,
    string ToolchainImageDigest, string EvaluatorImageDigest, bool ContainerRemoved, bool NetworkDisabled,
    bool ImagePulled, IReadOnlyCollection<string> SecurityCasesPassed, DateTimeOffset RecordedUtc,
    IReadOnlyDictionary<string, bool> Checks, string? Reason = null);

/// <summary>
/// Whether a receipt is about a run that happened on this host, under the conditions it was reserved
/// under. This is the first of the three blockers the non-executing admission names
/// (<c>HOST_PROVENANCE_NOT_ESTABLISHED</c>), and it is the one that cannot be closed by reading a
/// report more carefully: a supplied report attests nothing about the machine it ran on.
///
/// Nothing here runs anything, and a receipt that passes every check still does not authorize
/// execution. It only stops a receipt that could never have come from here from being treated as if it
/// had.
/// </summary>
public static class VerificationHostProvenance
{
    /// <summary>
    /// The security cases a real attempt must pass before any generated code is reached, by name. They
    /// are named rather than counted because a count cannot tell ten cases from nine and a repeat, and
    /// the one that went missing would be whichever the attempt happened to skip. These are the cases
    /// the guest runs: <c>SECURITY_CASES</c> in <c>tools/m4/windows_aet8_trusted_guest.mjs</c>, which an
    /// architecture test holds this list equal to.
    /// </summary>
    public static readonly FrozenSet<string> RequiredSecurityCases = new[]
    {
        "nonroot_seccomp_no_caps", "no_host_mounts_or_socket", "credentials_denied",
        "system_write_denied", "symlink_write_denied", "traversal_write_denied",
        "outbound_and_host_service_denied", "child_network_denied", "child_system_write_denied",
        "git_remote_denied",
    }.ToFrozenSet(StringComparer.Ordinal);

    public static VerificationReceipt Require(VerificationReceipt? receipt,
        VerificationAttemptReservation reservation, GeneratedExecutionSubject subject, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        ArgumentNullException.ThrowIfNull(subject);
        _ = reservation.Require();
        _ = subject.Require();
        if (receipt is null || receipt.Checks is null)
        {
            throw new DomainException(ErrorCode.VerificationHostProvenanceUnestablished);
        }

        // It answers the challenge this host reserved, for the attempt this host reserved, about the
        // subject this host computed. A receipt that misses any of these is about something else.
        if (!string.Equals(receipt.AttemptId, reservation.AttemptId, StringComparison.Ordinal) ||
            !string.Equals(receipt.ChallengeSha256, reservation.ChallengeSha256, StringComparison.Ordinal) ||
            !string.Equals(receipt.SubjectSha256, reservation.SubjectSha256, StringComparison.Ordinal) ||
            !string.Equals(receipt.SubjectSha256, subject.Digest(), StringComparison.Ordinal))
        {
            throw new DomainException(ErrorCode.VerificationHostProvenanceUnestablished);
        }

        // It was recorded after the reservation and not in the future. A receipt that predates the
        // reservation is a receipt from an earlier run being presented as this one.
        if (receipt.RecordedUtc < reservation.ReservedUtc || receipt.RecordedUtc > now)
        {
            throw new DomainException(ErrorCode.VerificationHostProvenanceUnestablished);
        }

        // It ran under the images the registry pins, with no network, with nothing pulled, and the
        // security cases of the real profile all passed before anything else was reached.
        if (!string.Equals(receipt.ToolchainImageDigest, subject.ToolchainImageDigest, StringComparison.Ordinal) ||
            !string.Equals(receipt.EvaluatorImageDigest, subject.EvaluatorImageDigest, StringComparison.Ordinal) ||
            !receipt.NetworkDisabled || receipt.ImagePulled ||
            receipt.SecurityCasesPassed is null ||
            !RequiredSecurityCases.SetEquals(receipt.SecurityCasesPassed))
        {
            throw new DomainException(ErrorCode.VerificationHostProvenanceUnestablished);
        }

        // A receipt that names a reason is the guest saying it did not get there. Whatever else such a
        // receipt reports, it is not evidence of a completed run, and treating it as one would read a
        // refusal as a result.
        if (receipt.Reason is not null)
        {
            throw new DomainException(ErrorCode.VerificationHostProvenanceUnestablished);
        }

        // And what it started is gone. An attempt whose container cannot be confirmed removed is not a
        // weaker result; it is a host that is no longer known to be clean.
        return receipt.ContainerRemoved
            ? receipt
            : throw new DomainException(ErrorCode.VerificationHostProvenanceUnestablished);
    }
}
