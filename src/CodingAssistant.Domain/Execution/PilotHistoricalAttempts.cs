using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>Identity exclusion guard only; does not attest receipt content, policy or runtime qualification.</summary>
public static class PilotHistoricalAttempts
{
    public static void RequireFresh(JsonElement evidence, string attemptId)
    {
        _ = HexId.Require(attemptId);
        if (ReadIds(evidence).Contains(attemptId))
        {
            throw new DomainException(ErrorCode.PilotAdmissionAttemptReused);
        }
    }

    public static IReadOnlySet<string> ReadIds(JsonElement evidence)
    {
        try
        {
            if (evidence.ValueKind != JsonValueKind.Object || evidence.GetRawText().Length > 90000)
            {
                throw new DomainException(ErrorCode.PilotHostResponseInvalid);
            }

            // Reject duplicate property names throughout, including outside the attempt identities.
            _ = CanonicalJson.Canonicalize(evidence);
            if (!evidence.TryGetProperty("buildQualification", out var build))
            {
                throw new DomainException(ErrorCode.PilotBuildEvidenceRequired);
            }

            if (!evidence.TryGetProperty("dispatchQualification", out var dispatch))
            {
                throw new DomainException(ErrorCode.PilotDispatchEvidenceRequired);
            }

            if (!evidence.TryGetProperty("jobQualification", out var job) ||
                !evidence.TryGetProperty("jobIoQualification", out var io))
            {
                throw new DomainException(ErrorCode.PilotJobIoEvidenceRequired);
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            AddGroup(evidence.GetProperty("attempts"), ids, "working", "broken", "spoof", "cancel", "crash");
            AddAttempt(evidence.GetProperty("boundary"), ids);
            AddGroup(build.GetProperty("attempts"), ids, "build-working", "build-broken", "build-spoof", "build-missing-asset", "build-invalid-syntax");
            AddGroup(dispatch.GetProperty("attempts"), ids, "working", "cancel", "crash");
            AddGroup(job.GetProperty("attempts"), ids, "build-working", "build-spoof", "build-missing-asset", "crash");
            AddGroup(io.GetProperty("attempts"), ids, "build-working", "build-spoof", "build-missing-asset", "cancellation", "crash");

            if (ids.Count != 23)
            {
                throw new DomainException(ErrorCode.PilotHostResponseInvalid);
            }

            return ids;
        }
        catch (DomainException exception) when (exception.Error == ErrorCode.InvalidInput)
        {
            throw new DomainException(ErrorCode.PilotHostResponseInvalid);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new DomainException(ErrorCode.PilotHostResponseInvalid);
        }
    }

    private static void AddGroup(JsonElement group, HashSet<string> ids, params string[] expected)
    {
        if (group.ValueKind != JsonValueKind.Object || group.EnumerateObject().Count() != expected.Length ||
            !group.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(expected))
        {
            throw new DomainException(ErrorCode.PilotHostResponseInvalid);
        }

        foreach (var entry in group.EnumerateObject())
        {
            AddAttempt(entry.Value, ids);
        }
    }

    private static void AddAttempt(JsonElement entry, HashSet<string> ids)
    {
        var id = entry.GetProperty("attemptId").GetString();
        if (!HexId.IsValid(id) || !ids.Add(id!))
        {
            throw new DomainException(ErrorCode.PilotHostResponseInvalid);
        }
    }
}
