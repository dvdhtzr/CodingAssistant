using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>Qualification-only composition of the G1 primitives. No production registration.
/// No key creation, raw persistence, queue or access to other projects.</summary>
internal sealed class EfProtectedRoundCapture(IDbContextFactory<AppDbContext> contexts,
    EfObservatoryCaptureStore store, CaptureAssociation association, WindowsObservatoryKeyStore keys,
    TimeProvider clock, Func<IReadOnlyList<string>> knownSecrets) : IProtectedRoundCapture
{
    public async Task<RecordingPolicy?> BeginAsync(AgentCall call, string leaseId, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !await MatchesLeaseAsync(call, leaseId, cancellation))
        {
            return null;
        }

        var policy = await store.ReadPolicyAsync(call.ProjectId, cancellation);
        return policy.Level is RecordingLevel.Detailed or RecordingLevel.FullProtocol ? policy : null;
    }

    public async Task<bool> RecordAsync(AgentCall call, string leaseId, RecordingPolicy policy, string requestBody,
        string responseBody, string? answer, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || call.Trace is not { } trace || policy.ProjectId != call.ProjectId ||
            policy != await store.ReadPolicyAsync(call.ProjectId, cancellation) ||
            !await MatchesLeaseAsync(call, leaseId, cancellation))
        {
            return false;
        }

        var secrets = knownSecrets();
        var now = clock.GetUtcNow();
        var check = Identity(CaptureClassification.Response, 1, false);
        if (await association.ResolveAsync(check, leaseId, cancellation) is null)
        {
            return false;
        }

        using var request = CaptureSanitizer.Provider(call.ProjectId, call.ProjectId,
            CaptureClassification.ProviderRequest, requestBody, secrets);
        using var response = CaptureSanitizer.Provider(call.ProjectId, call.ProjectId,
            CaptureClassification.ProviderResponse, responseBody, secrets);
        var key = keys.Open();
        try
        {
            if (policy.Level == RecordingLevel.FullProtocol &&
                (!await SaveAsync(CaptureClassification.ProviderRequest, request) ||
                 !await SaveAsync(CaptureClassification.ProviderResponse, response)))
            {
                return false;
            }

            // Use the actual prepared system and conversation messages, not reconstructed host prompts.
            // A missing body in the projection suppresses the entire Detailed request.
            if (request is not null)
            {
                using var document = JsonDocument.Parse(request.Bytes);
                var messages = document.RootElement.GetProperty("messages").EnumerateArray().ToArray();
                if (messages.All(m => m.TryGetProperty("content", out _)))
                {
                    using var instructions = Text(CaptureClassification.Instructions, messages
                        .Where(m => m.GetProperty("role").GetString() == "system")
                        .Select(m => m.GetProperty("content").GetString()!).ToArray());
                    using var context = Text(CaptureClassification.Context, messages
                        .Where(m => m.GetProperty("role").GetString() != "system")
                        .Select(m => m.GetProperty("content").GetString()!).ToArray());
                    if (!await SaveAsync(CaptureClassification.Instructions, instructions) ||
                        !await SaveAsync(CaptureClassification.Context, context))
                    {
                        return false;
                    }
                }
            }

            // Only the adapter's actual usable answer, not private reasoning or rejected raw envelopes.
            using var final = answer is null ? null : Text(CaptureClassification.Response, [answer]);
            return await SaveAsync(CaptureClassification.Response, final);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        CaptureIdentity Identity(CaptureClassification classification, int length, bool redacted) =>
            new(call.ProjectId, HexId.New(), trace.InvocationId, trace.Round, null, policy.Revision, policy.Level,
                classification, now, now.AddDays(CaptureLimits.ContentDays), redacted, false, length);

        SanitizedCapture? Text(CaptureClassification classification, IReadOnlyList<string> segments) =>
            CaptureSanitizer.Text(call.ProjectId, call.ProjectId, classification, segments, secrets);

        async Task<bool> SaveAsync(CaptureClassification classification, SanitizedCapture? content)
        {
            if (content is null)
            {
                return true; // Omitted, never substituted or reconstructed.
            }

            var identity = Identity(classification, content.Bytes.Length, content.Redacted);
            var encrypted = ObservatoryCaptureCipher.Encrypt(identity, content.Bytes.Span, key);
            return await store.AppendAsync(identity, encrypted, true, cancellation);
        }
    }

    private async Task<bool> MatchesLeaseAsync(AgentCall call, string leaseId, CancellationToken cancellation)
    {
        if (call.Role != AgentRole.SoftwareEngineer || call.Purpose != AgentPurpose.SoftwareEngineer ||
            call.Trace is not { Round: >= 1 and <= 5 } trace || !HexId.IsValid(trace.InvocationId) ||
            call.WorkBinding is not { } work || !HexId.IsValid(work.RunId) || !HexId.IsValid(work.JobId) ||
            !ImplementationOutline.IsTaskId(work.WorkItemId) ||
            call.ReferenceId != EngineeringRunState.ReferenceFor(work.RunId, work.WorkItemId) ||
            !HexId.IsValid(leaseId))
        {
            return false;
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        var job = JobId.Parse(work.JobId);
        if (!await db.EngineeringRuns.AnyAsync(run => run.Id == work.RunId && run.ProjectId == call.ProjectId &&
            run.JobId == job, cancellation) ||
            !await db.EngineeringRunTasks.AnyAsync(task => task.RunId == work.RunId && task.WorkItemId == work.WorkItemId, cancellation))
        {
            return false;
        }

        return await db.InferenceLeases.AnyAsync(lease => lease.Id == leaseId && lease.ProjectId == call.ProjectId &&
            lease.Role == call.Role && lease.ReferenceId == call.ReferenceId && lease.Model == call.Model &&
            lease.SourceSha256 == call.SourceSha256 && lease.State == InferenceLeaseState.Active, cancellation);
    }
}
