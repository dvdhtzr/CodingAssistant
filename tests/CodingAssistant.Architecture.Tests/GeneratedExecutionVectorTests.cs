using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Architecture.Tests;

/// <summary>
/// The grant is decided in two places -- here, where the host owns the decision, and in
/// <c>tools/m4/generated_execution_grant.mjs</c>, beside the dispatch gate that is still shut. Two
/// implementations are two things that can disagree, and the one that mattered would be whichever the
/// attempt happened to go through. So both read one vector file and must reach its answers.
///
/// Writing these vectors already earned their keep: the Node half folded an unqualified profile into
/// the missing-authorization blocker, and this side refuses it as a runtime problem, ahead of the
/// adapter question entirely. The vectors found that before either side was wired to anything.
/// </summary>
public sealed class GeneratedExecutionVectorTests
{
    private const string VectorFile = "tools/m4/generated_execution_vectors.json";

    private static JsonElement Vectors()
    {
        var path = Path.Combine(Repository.Root, VectorFile);
        Assert.True(File.Exists(path), VectorFile + " is the shared decision vector file.");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.Clone();
    }

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    private static GeneratedExecutionSubject Subject(JsonElement subject) => new(
        Text(subject, "artifactSha256"), Text(subject, "scopeSha256"), Text(subject, "reviewBindingSha256"),
        Text(subject, "planSha256"), Text(subject, "profileId"), Text(subject, "profileVersion"),
        Text(subject, "toolchainImageDigest"), Text(subject, "evaluatorImageDigest"));

    [Fact]
    public void The_subject_digest_is_computed_the_same_on_both_sides()
    {
        var vectors = Vectors();
        var expected = Text(vectors, "subjectSha256");
        var admissible = vectors.GetProperty("cases").EnumerateArray()
            .First(item => item.GetProperty("blockers").GetArrayLength() == 0);

        // If these two disagree, both sides are deciding about different artifacts while appearing to
        // agree about one, which is the worst way for this to be wrong.
        Assert.Equal(expected, Subject(admissible.GetProperty("attempt").GetProperty("subject")).Digest());
        Assert.Equal("AUTHORIZE GENERATED VERIFICATION " + expected,
            new GeneratedExecutionAuthorization("a", expected, DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch.AddHours(1)).Confirmation());
    }

    [Fact]
    public void Every_vector_reaches_the_same_answer_here()
    {
        var vectors = Vectors();
        var readUtc = DateTimeOffset.Parse(Text(vectors, "readUtc"));
        var checkedCases = 0;

        foreach (var item in vectors.GetProperty("cases").EnumerateArray())
        {
            var attempt = item.GetProperty("attempt");
            var name = Text(item, "name");
            var subject = Subject(attempt.GetProperty("subject"));

            // The profile vector cannot be driven from here, and that is the point: this side reads the
            // profile from the registry rather than taking it as input, so a caller cannot name one.
            var profile = attempt.GetProperty("profile");
            if (Text(profile, "qualificationStatus") != "QUALIFIED")
            {
                Assert.Equal("EVALUATION_RUNTIME_UNQUALIFIED", item.GetProperty("blockers")[0].GetString());
                continue;
            }

            var blockers = item.GetProperty("blockers").EnumerateArray()
                .Select(blocker => blocker.GetString()!).ToArray();
            Assert.Equal(blockers.Length == 0 ? null : blockers[0], Blocker(attempt, subject, readUtc));
            checkedCases++;
        }

        Assert.Equal(14, checkedCases);
    }

    /// <summary>The first reason this attempt is refused, as a blocker name, or null if none of them is.</summary>
    private static string? Blocker(JsonElement attempt, GeneratedExecutionSubject subject, DateTimeOffset readUtc)
    {
        var authorization = attempt.GetProperty("authorization");
        var reservation = attempt.GetProperty("reservation");
        var receipt = attempt.GetProperty("receipt");
        var spent = authorization.GetProperty("spentByAttemptId");

        var built = new GeneratedVerificationAttempt(
            subject,
            new GeneratedExecutionAuthorization(Text(authorization, "authorizationId"),
                Text(authorization, "subjectSha256"),
                DateTimeOffset.Parse(Text(authorization, "grantedUtc")),
                DateTimeOffset.Parse(Text(authorization, "expiresUtc")),
                spent.ValueKind == JsonValueKind.Null ? null : spent.GetString()),
            Text(attempt, "confirmation"),
            new VerificationAttemptReservation(Text(reservation, "attemptId"), Text(reservation, "subjectSha256"),
                Text(reservation, "challengeSha256"), DateTimeOffset.Parse(Text(reservation, "reservedUtc"))),
            new VerificationReceipt(Text(receipt, "attemptId"), Text(receipt, "challengeSha256"),
                Text(receipt, "subjectSha256"), Text(receipt, "toolchainImageDigest"),
                Text(receipt, "evaluatorImageDigest"), receipt.GetProperty("containerRemoved").GetBoolean(),
                receipt.GetProperty("networkDisabled").GetBoolean(), receipt.GetProperty("imagePulled").GetBoolean(),
                VerificationHostProvenance.RequiredSecurityCases,
                DateTimeOffset.Parse(Text(receipt, "recordedAtUtc")),
                new Dictionary<string, bool>(StringComparer.Ordinal),
                receipt.GetProperty("reason").ValueKind == JsonValueKind.Null ? null : Text(receipt, "reason")));

        try
        {
            _ = GeneratedVerificationAdmission.Admissible(built, readUtc, readUtc);
            return null;
        }
        catch (DomainException error)
        {
            return error.Error.Code switch
            {
                "GENERATED_EXECUTION_AUTHORIZATION_REQUIRED" or "GENERATED_EXECUTION_AUTHORIZATION_SPENT"
                    => "DURABLE_OWNER_EXECUTION_AUTHORIZATION_REQUIRED",
                "VERIFICATION_HOST_PROVENANCE_UNESTABLISHED" => "HOST_PROVENANCE_NOT_ESTABLISHED",
                var other => other,
            };
        }
    }

    [Fact]
    public void The_vectors_profile_is_the_one_the_registry_actually_pins()
    {
        // A vector set that drifted from the registry would be checking a profile nobody runs.
        var vectors = Vectors();
        var subject = vectors.GetProperty("cases").EnumerateArray()
            .First(item => item.GetProperty("blockers").GetArrayLength() == 0)
            .GetProperty("attempt").GetProperty("subject");
        var profile = RuntimeProfiles.Find(Text(subject, "profileId"));

        Assert.NotNull(profile);
        Assert.Equal("QUALIFIED", profile.QualificationStatus);
        Assert.False(profile.ExecutableViaRegistry, "the registry still opens no execution");
    }
}
