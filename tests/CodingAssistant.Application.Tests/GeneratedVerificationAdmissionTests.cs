using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

/// <summary>
/// What it takes to admit one attempt at verifying generated source, written as what it refuses. The
/// stop is still there and these never run anything: every case here is about a claim being checked
/// against something the host already knew, which is the part that has to be right before the stop is
/// ever lifted.
/// </summary>
public sealed class GeneratedVerificationAdmissionTests
{
    private static readonly DateTimeOffset Granted = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Read = Granted.AddMinutes(1);
    private static readonly DateTimeOffset Reserved = Granted.AddMinutes(2);
    private static readonly DateTimeOffset Recorded = Granted.AddMinutes(3);
    private static readonly DateTimeOffset Now = Granted.AddMinutes(4);

    private static readonly RuntimeProfileDescriptor Profile = RuntimeProfiles.Find("static-web")!;

    private static GeneratedExecutionSubject Subject() => new(
        Sha256Hex.Of("the generated artifact").Value, Sha256Hex.Of("the scope").Value,
        Sha256Hex.Of("the review binding").Value, Sha256Hex.Of("the plan").Value,
        Profile.Id, Profile.Version, Profile.ToolchainImageDigest!, Profile.EvaluatorImageDigest!);

    private static GeneratedVerificationAttempt Attempt(
        Func<GeneratedExecutionSubject, GeneratedExecutionSubject>? subject = null,
        Func<GeneratedExecutionAuthorization, GeneratedExecutionAuthorization>? authorization = null,
        Func<VerificationAttemptReservation, VerificationAttemptReservation>? reservation = null,
        Func<VerificationReceipt, VerificationReceipt>? receipt = null,
        string? confirmation = null,
        bool omitReceipt = false)
    {
        var about = subject?.Invoke(Subject()) ?? Subject();
        var granted = new GeneratedExecutionAuthorization(HexId.New(), Subject().Digest(), Granted,
            Granted + GeneratedExecutionAuthorization.MaximumValidity);
        var reserved = new VerificationAttemptReservation(HexId.New(), Subject().Digest(),
            Sha256Hex.Of("the challenge only this host knew").Value, Reserved);
        reserved = reservation?.Invoke(reserved) ?? reserved;
        var answered = new VerificationReceipt(reserved.AttemptId, reserved.ChallengeSha256, reserved.SubjectSha256,
            about.ToolchainImageDigest, about.EvaluatorImageDigest, ContainerRemoved: true, NetworkDisabled: true,
            ImagePulled: false, VerificationHostProvenance.RequiredSecurityCases, Recorded,
            new Dictionary<string, bool> { ["browser_rendered"] = true });

        return new GeneratedVerificationAttempt(about, authorization?.Invoke(granted) ?? granted,
            confirmation ?? granted.Confirmation(), reserved,
            omitReceipt ? null : receipt?.Invoke(answered) ?? answered);
    }

    private static string Refused(GeneratedVerificationAttempt attempt, DateTimeOffset? readUtc = null) =>
        Assert.Throws<DomainException>(() =>
            GeneratedVerificationAdmission.Admissible(attempt, readUtc ?? Read, Now)).Error.Code;

    [Fact]
    public void Authorization_ledger_spends_once_and_binds_the_receipt_to_that_attempt()
    {
        var directory = Path.Combine(Path.GetTempPath(), "codingassistant-auth-" + Guid.NewGuid().ToString("N"));
        try
        {
            var attempt = Attempt();
            var ledger = new GeneratedExecutionAuthorizationLedger(directory);
            var spent = ledger.Reserve(attempt.Authorization, Subject(), attempt.Confirmation,
                attempt.Reservation.AttemptId, Read);

            Assert.Equal(attempt.Reservation.AttemptId, spent.SpentByAttemptId);
            ledger.RequireSpent(spent, attempt.Reservation.AttemptId);
            Assert.Equal(ErrorCode.GeneratedExecutionAuthorizationSpent.Code,
                Assert.Throws<DomainException>(() => ledger.Reserve(attempt.Authorization, Subject(),
                    attempt.Confirmation, HexId.New(), Read)).Error.Code);
            Assert.Equal(ErrorCode.GeneratedExecutionAuthorizationRequired.Code,
                Assert.Throws<DomainException>(() => ledger.RequireSpent(spent, HexId.New())).Error.Code);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void Even_when_everything_holds_generated_source_still_does_not_run()
    {
        // The whole point of the second stop: every condition met, and the answer is still no. It is
        // lifted by the owner once the adapter is qualified on their host, not by code.
        var refused = Assert.Throws<DomainException>(() =>
            GeneratedVerificationAdmission.RequireClosed(Attempt(), Read, Now));
        Assert.Equal(ErrorCode.EvaluationExecutionAdapterNotQualified.Code, refused.Error.Code);

        // And what it would have admitted is exactly the receipt, so lifting the stop adds no reasoning.
        Assert.True(GeneratedVerificationAdmission.Admissible(Attempt(), Read, Now).Checks["browser_rendered"]);
    }

    [Fact]
    public void A_receipt_that_could_not_have_come_from_this_host_is_refused()
    {
        var unestablished = ErrorCode.VerificationHostProvenanceUnestablished.Code;

        // No receipt at all, and a receipt that answers a challenge this host never set: a report that
        // was supplied rather than produced here attests nothing about the machine it ran on.
        Assert.Equal(unestablished, Refused(Attempt(omitReceipt: true)));
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt =>
            receipt with { ChallengeSha256 = Sha256Hex.Of("a challenge of its own").Value })));

        // An attempt this host did not reserve, and a subject it did not compute.
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt => receipt with { AttemptId = HexId.New() })));
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt =>
            receipt with { SubjectSha256 = Sha256Hex.Of("some other subject").Value })));

        // A receipt from before the reservation is an earlier run presented as this one; one from the
        // future is not a run at all.
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt =>
            receipt with { RecordedUtc = Reserved.AddSeconds(-1) })));
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt =>
            receipt with { RecordedUtc = Now.AddSeconds(1) })));
    }

    [Fact]
    public void A_run_that_was_not_contained_is_refused_however_well_it_went()
    {
        var unestablished = ErrorCode.VerificationHostProvenanceUnestablished.Code;

        // Network on, or an image pulled: either and the guest was not the reviewed one in isolation.
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt => receipt with { NetworkDisabled = false })));
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt => receipt with { ImagePulled = true })));

        // The security cases run before anything else is reached. Nine of ten is not nine tenths of a
        // containment; it is an escape that was not closed.
        // Nine of the ten, and nine plus one that was run twice: a count cannot tell these from ten.
        var nine = VerificationHostProvenance.RequiredSecurityCases.Where(name => name != "git_remote_denied").ToArray();
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt => receipt with { SecurityCasesPassed = nine })));
        // Ten entries, nine cases: exactly what a count cannot tell apart from a real pass.
        string[] nineWithARepeat = [.. nine, "credentials_denied"];
        Assert.Equal(10, nineWithARepeat.Length);
        Assert.Equal(unestablished,
            Refused(Attempt(receipt: receipt => receipt with { SecurityCasesPassed = nineWithARepeat })));
        Assert.Equal(unestablished,
            Refused(Attempt(receipt: receipt => receipt with { SecurityCasesPassed = Array.Empty<string>() })));
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt => receipt with
        {
            SecurityCasesPassed = [.. nine, "a_case_nobody_runs"],
        })));

        // And a container that cannot be confirmed removed leaves a host that is no longer known clean.
        Assert.Equal(unestablished, Refused(Attempt(receipt: receipt => receipt with { ContainerRemoved = false })));
    }

    [Fact]
    public void An_authorization_for_anything_other_than_this_exact_subject_is_refused()
    {
        var required = ErrorCode.GeneratedExecutionAuthorizationRequired.Code;

        // The phrase names one digest over the artifact, scope, review, plan, profile and both images.
        // Change any part and the owner said yes to something else.
        foreach (var changed in new Func<GeneratedExecutionSubject, GeneratedExecutionSubject>[]
        {
            subject => subject with { ArtifactSha256 = Sha256Hex.Of("another artifact").Value },
            subject => subject with { ScopeSha256 = Sha256Hex.Of("another scope").Value },
            subject => subject with { ReviewBindingSha256 = Sha256Hex.Of("another review").Value },
            subject => subject with { PlanSha256 = Sha256Hex.Of("another plan").Value },
        })
        {
            Assert.Equal(required, Refused(Attempt(changed)));
        }

        // A phrase that is merely close is not the phrase.
        Assert.Equal(required, Refused(Attempt(confirmation: "AUTHORIZE GENERATED VERIFICATION")));
        Assert.Equal(required, Refused(Attempt(confirmation: "authorize generated verification "
            + Subject().Digest())));
    }

    [Fact]
    public void An_authorization_granted_after_the_host_read_it_or_already_spent_is_refused()
    {
        // Granted after the readback: an authorization that may arrive later is one that can be granted
        // for whatever the host turns out to be running.
        Assert.Equal(ErrorCode.GeneratedExecutionAuthorizationRequired.Code,
            Refused(Attempt(), Granted.AddSeconds(-1)));

        // Expired by the time it was read.
        Assert.Equal(ErrorCode.GeneratedExecutionAuthorizationRequired.Code,
            Refused(Attempt(), Granted + GeneratedExecutionAuthorization.MaximumValidity));

        // Already spent on an attempt: one yes is one attempt, not a standing permission.
        Assert.Equal(ErrorCode.GeneratedExecutionAuthorizationSpent.Code,
            Refused(Attempt(authorization: granted => granted.Spend(HexId.New()))));
        Assert.Throws<DomainException>(() => Attempt().Authorization.Spend(HexId.New()).Spend(HexId.New()));
    }

    [Fact]
    public void A_profile_or_image_the_registry_does_not_pin_is_refused()
    {
        var unqualified = ErrorCode.EvaluationRuntimeUnqualified.Code;

        // A profile nobody qualified, and one that is not in the registry at all.
        Assert.Equal(unqualified, Refused(Attempt(subject => subject with { ProfileId = "node-server" })));
        Assert.Equal(unqualified, Refused(Attempt(subject => subject with { ProfileId = "not-a-profile" })));

        // The version the registry qualified, not another one.
        Assert.Equal(unqualified, Refused(Attempt(subject => subject with { ProfileVersion = "9.9.9" })));

        // And the images it pins. A caller that names its own evaluator names one nobody reviewed.
        var other = "sha256:" + Sha256Hex.Of("an image of its own").Value;
        Assert.Equal(unqualified, Refused(Attempt(subject => subject with { ToolchainImageDigest = other })));
        Assert.Equal(unqualified, Refused(Attempt(subject => subject with { EvaluatorImageDigest = other })));
    }

    [Fact]
    public void An_image_named_by_a_tag_rather_than_a_digest_is_not_a_pinned_image()
    {
        // A tag can be moved under the thing it names, so the subject will not accept one.
        Assert.Throws<DomainException>(() =>
            (Subject() with { EvaluatorImageDigest = "mcr.microsoft.com/playwright:v1.65.1-noble-amd64" }).Require());
        Assert.Throws<DomainException>(() => (Subject() with { ToolchainImageDigest = "latest" }).Require());
        Assert.Throws<DomainException>(() =>
            (Subject() with { ToolchainImageDigest = Sha256Hex.Of("bare, unprefixed").Value }).Require());
    }

    [Fact]
    public void The_subject_digest_covers_every_field_it_names()
    {
        // If two different subjects could share a digest, the phrase would authorize both.
        var digests = new HashSet<string>(StringComparer.Ordinal) { Subject().Digest() };
        var other = "sha256:" + Sha256Hex.Of("another image entirely").Value;
        foreach (var changed in new[]
        {
            Subject() with { ArtifactSha256 = Sha256Hex.Of("x").Value },
            Subject() with { ScopeSha256 = Sha256Hex.Of("x").Value },
            Subject() with { ReviewBindingSha256 = Sha256Hex.Of("x").Value },
            Subject() with { PlanSha256 = Sha256Hex.Of("x").Value },
            Subject() with { ProfileId = "node-server" },
            Subject() with { ProfileVersion = "0.2.0" },
            Subject() with { ToolchainImageDigest = other },
            Subject() with { EvaluatorImageDigest = other },
        })
        {
            Assert.True(digests.Add(changed.Digest()), "Two subjects share a digest: " + changed);
        }
    }
}
