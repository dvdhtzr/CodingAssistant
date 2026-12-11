using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.Agents.Engineering;

/// <summary>
/// The Lead or QA role rechecks gated original findings against the repaired files. The answer must name every submitted
/// finding exactly once with a permitted verdict. It only proposes verdicts; the application records nothing as closed.
/// </summary>
public sealed class RepairRecheckAgent(AgentPipeline pipeline) : IRepairRechecker
{
    public const int MaxAttempts = 3;

    public const string Policy = """
        REPAIR RECHECK: Judge ONLY the listed findings against the repaired files. Each verdict is one of Addressed,
        NotAddressed or UnableToDetermine. Answer with JSON only: {"verdicts":[{"reviewId","findingIndex","verdict","rationale"}]},
        with exactly one verdict per listed finding. Do not claim that anything was tested, launched or verified.
        """;

    private static readonly string[] Verdicts = ["Addressed", "NotAddressed", "UnableToDetermine"];

    public async Task<IReadOnlyList<RepairRecheckVerdict>> VerifyAsync(RepairRecheckInput input, CancellationToken cancellation)
    {
        var expected = input.Items.Select(i => Key(i.ReviewId, i.FindingIndex)).ToHashSet(StringComparer.Ordinal);
        var contract = new AgentContract<IReadOnlyList<RepairRecheckVerdict>>("repair.recheck", MaxAttempts,
            (text, _) => Task.FromResult(Evaluate(text, expected)),
            (error, _) => Task.FromResult<string?>("RECHECK: the reply was not received. Answer with the verdict JSON only."));
        ObservedAcceptedTransport? accepted = null;
        var verdicts = await pipeline.RunAsync(contract, new AgentCall(input.ProjectId, input.Role, PurposeFor(input.Role), input.Model,
            input.ReferenceId, SourceFingerprints.OfAny(input.Files), Policy, Messages(input))
        {
            ObservationJobId = input.ObservationJobId,
        }, cancellation, observeAcceptedCandidate: value => accepted = value);
        return accepted is null ? verdicts : verdicts.Select(v => v with { ObservedTransport = accepted }).ToArray();
    }

    private static AgentVerdict<IReadOnlyList<RepairRecheckVerdict>> Evaluate(string text, HashSet<string> expected)
    {
        RecheckReply? reply;
        try
        {
            reply = JsonSerializer.Deserialize<RecheckReply>(text.Trim(), Json);
        }
        catch (JsonException)
        {
            reply = null;
        }

        if (reply?.Verdicts is null)
        {
            return Retry("RECHECK: answer with the verdict JSON object only.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var verdict in reply.Verdicts)
        {
            var key = Key(verdict.ReviewId ?? "", verdict.FindingIndex);
            if (!expected.Contains(key) || !seen.Add(key) || !Verdicts.Contains(verdict.Verdict, StringComparer.Ordinal))
            {
                return Retry("RECHECK: name each listed finding exactly once with Addressed, NotAddressed or UnableToDetermine.");
            }
        }

        if (seen.Count != expected.Count)
        {
            return Retry("RECHECK: give a verdict for every listed finding.");
        }

        return new AgentVerdict<IReadOnlyList<RepairRecheckVerdict>>.Accept(reply.Verdicts
            .Select(v => new RepairRecheckVerdict(v.ReviewId ?? "", v.FindingIndex, v.Verdict ?? "", v.Rationale ?? "")).ToArray());
    }

    private static AgentVerdict<IReadOnlyList<RepairRecheckVerdict>> Retry(string correction) =>
        new AgentVerdict<IReadOnlyList<RepairRecheckVerdict>>.Retry(correction);

    private static AgentPurpose PurposeFor(AgentRole role) => role switch
    {
        AgentRole.LeadSoftwareEngineer => AgentPurpose.LeadSoftwareEngineer,
        AgentRole.QaEngineer => AgentPurpose.QaEngineer,
        _ => throw new DomainException(ErrorCode.InvalidState),
    };

    private static List<AgentMessage> Messages(RepairRecheckInput input)
    {
        var items = input.Items.Select(i => new { i.ReviewId, i.FindingIndex, i.Path, i.Severity, i.Requirement, i.Evidence, i.Recommendation });
        var files = input.Files.Select(f => new { f.Path, f.Purpose, f.Content });
        return
        [
            new AgentMessage(AgentSpeaker.User, "PROJECT OBJECTIVE (data):\n" + input.Objective),
            new AgentMessage(AgentSpeaker.User, "FINDINGS TO RECHECK (data; original static findings, not verified defects):\n" +
                JsonSerializer.Serialize(items)),
            new AgentMessage(AgentSpeaker.User, "REPAIRED FILES (data):\n" + JsonSerializer.Serialize(files)),
        ];
    }

    private static string Key(string reviewId, int index) => reviewId + "#" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record RecheckReply(List<RecheckVerdictItem>? Verdicts);

    public sealed record RecheckVerdictItem(string? ReviewId, int FindingIndex, string? Verdict, string? Rationale);
}
