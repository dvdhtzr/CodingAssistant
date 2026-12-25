using System.Text.RegularExpressions;
using CodingAssistant.Domain.Execution;
namespace CodingAssistant.Architecture.Tests;

/// <summary>
/// The stops that keep generated source from running, read off the source itself. Work towards the
/// execution adapter is work next to a closed gate, and the way that goes wrong is quietly: a throw
/// removed while preparing the ground, a check moved after the stop, a caller admitted straight past
/// it. These are the tests that would notice.
/// </summary>
public sealed class GeneratedExecutionClosureTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(Repository.Root, relative)).Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void Both_closed_stops_are_still_unconditional_throws()
    {
        // The first: consent is necessary and never sufficient, so the throw follows the check with
        // nothing between them and no condition on it.
        var consent = Read("src/CodingAssistant.CodeAtlas/SourceSmokeConsent.cs");
        Assert.Contains("Require(request, scope);\n        throw new DomainException(ErrorCode.ExecutionUnavailable);",
            consent, StringComparison.Ordinal);

        // The second: registry promotion alone must not bypass the separately qualified adapter. The
        // comment is part of what is pinned, because it is what tells the next reader why the throw is
        // there and not an oversight.
        var pilot = Read("src/CodingAssistant.Domain/Execution/PilotConsentPreview.cs");
        Assert.Contains("// Registry promotion alone must not bypass the separately qualified adapter.\n"
            + "        throw new DomainException(ErrorCode.EvaluationExecutionAdapterNotQualified);",
            pilot, StringComparison.Ordinal);

        // The third, in the admission that composes the new checks: it ends the same way, and its checks
        // run before it rather than after.
        var admission = Read("src/CodingAssistant.Application/Execution/GeneratedVerificationAdmission.cs");
        var checks = admission.IndexOf("_ = Admissible(attempt, readUtc, now);", StringComparison.Ordinal);
        var stop = admission.IndexOf("throw new DomainException(ErrorCode.EvaluationExecutionAdapterNotQualified);",
            StringComparison.Ordinal);
        Assert.True(checks > 0 && stop > checks, "The admission must check everything and then refuse.");
    }

    [Fact]
    public void The_security_cases_the_host_requires_are_the_ones_the_guest_runs()
    {
        // The names live on both sides: in the domain, because the host decides what a pass means, and
        // in the guest, because it is what actually probes them. Two lists are two things that can
        // disagree, and the one that mattered would be whichever the attempt used -- so this fails the
        // moment they stop matching, rather than at the moment a case quietly stopped being required.
        var guest = Read("tools/m4/windows_aet8_trusted_guest.mjs");
        var declared = guest[guest.IndexOf("export const SECURITY_CASES=Object.freeze([", StringComparison.Ordinal)..];
        declared = declared[..declared.IndexOf("]);", StringComparison.Ordinal)];
        var inGuest = Regex.Matches(declared, "'([a-z0-9_]+)'").Select(match => match.Groups[1].Value).ToArray();

        Assert.Equal(10, inGuest.Length);
        Assert.Equal(
            VerificationHostProvenance.RequiredSecurityCases.Order(StringComparer.Ordinal),
            inGuest.Order(StringComparer.Ordinal));

        // And the guest that observes a generated artifact gets them from that same list, rather than
        // declaring a set of its own that merely looks like it.
        var artifactGuest = Read("tools/m4/generated_artifact_guest.mjs");
        Assert.Contains("import {security} from './windows_aet8_trusted_guest.mjs';", artifactGuest,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_static_web_profile_is_still_not_executable_through_the_registry()
    {
        var profiles = Read("src/CodingAssistant.Domain/Planning/RuntimeProfiles.cs");

        // Qualifying the verification lane was deliberately not made to open execution: the descriptor
        // says QUALIFIED and executable-via-registry false, and that pairing is the defense in depth the
        // qualification plan asks for. Flipping it is the owner's act, under exact plan, version and
        // hash -- so if this test fails, either that happened or something drifted.
        Assert.Contains("\"QUALIFIED\", false,", profiles, StringComparison.Ordinal);
        Assert.DoesNotContain("\"QUALIFIED\", true,", profiles, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_in_the_product_admits_an_attempt_without_going_through_the_stop()
    {
        // Admissible is separated from RequireClosed so the conditions can be proved while the stop is
        // still there. That separation is also a way past it, so only the tests may call it.
        var callers = Directory.EnumerateFiles(Path.Combine(Repository.Root, "src"),
                "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path => !path.EndsWith("GeneratedVerificationAdmission.cs", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains("GeneratedVerificationAdmission.Admissible", StringComparison.Ordinal))
            .ToArray();

        Assert.Empty(callers);
    }
}
