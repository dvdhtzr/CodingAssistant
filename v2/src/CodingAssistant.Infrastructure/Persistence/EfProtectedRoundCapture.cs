using System.Security.Cryptography;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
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

/// <summary>Qualified bounded composition of the G1 primitives.
/// No key creation, raw persistence, queue or access to other projects.</summary>
internal sealed class EfProtectedRoundCapture(IDbContextFactory<AppDbContext> contexts,
    EfObservatoryCaptureStore store, CaptureAssociation association, WindowsObservatoryKeyStore keys,
    TimeProvider clock, Func<IReadOnlyList<string>> knownSecrets) : IProtectedRoundCapture
{
    public async Task<RecordingPolicy?> BeginAsync(AgentCall call, string leaseId, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || !HasValidBinding(call, leaseId))
        {
            return null;
        }

        // One snapshot of explicit positive consent and exact durable association.
        // An absent/Operational policy cannot admit capture. No cache, no key access,
        // no separate project/lease reads on the ordinary Operational path.
        await using var db = await contexts.CreateDbContextAsync(cancellation);
        var leases = MatchingLeases(db, call, leaseId, InferenceLeaseState.Active, null);
        var row = await db.ObservatoryPolicies.AsNoTracking().SingleOrDefaultAsync(policy =>
            policy.ProjectId == call.ProjectId && policy.Revision > 0 &&
            (policy.Level == RecordingLevel.Detailed || policy.Level == RecordingLevel.FullProtocol) &&
            db.Projects.Any(project => project.Id == policy.ProjectId) && leases.Any(), cancellation);
        return row?.ToPolicy();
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

            using var instructions = CaptureSanitizer.DetailedPrepared(call.ProjectId, requestBody,
                CaptureClassification.Instructions, secrets);
            using var context = CaptureSanitizer.DetailedPrepared(call.ProjectId, requestBody,
                CaptureClassification.Context, secrets);
            if (!await SaveAsync(CaptureClassification.Instructions, instructions) ||
                !await SaveAsync(CaptureClassification.Context, context))
            {
                return false;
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
            using var omitted = content is null ? CaptureSanitizer.Omitted() : null;
            var safe = content ?? omitted!;
            var identity = Identity(classification, safe.Bytes.Length, safe.Redacted);
            var encrypted = ObservatoryCaptureCipher.Encrypt(identity, safe.Bytes.Span, key);
            return await store.AppendAsync(identity, encrypted, true, cancellation);
        }
    }

    public async Task<bool> RecordConsultationAsync(AgentCall call, string leaseId, RecordingPolicy policy, int ordinal,
        AtlasInspection inspection, string request, string result, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsWindows() || call.Trace is not { } trace || policy.ProjectId != call.ProjectId ||
            policy != await store.ReadPolicyAsync(call.ProjectId, cancellation) ||
            !await MatchesLeaseAsync(call, leaseId, cancellation, InferenceLeaseState.ResponseAccepted, Sha256Hex.Of(request).Value))
        {
            return false;
        }

        var now = clock.GetUtcNow();
        var check = Identity(CaptureClassification.AtlasArguments, 1, false);
        if (await association.ResolveAsync(check, leaseId, cancellation) is null)
        {
            return false;
        }

        var secrets = knownSecrets();
        using var arguments = CaptureSanitizer.Text(call.ProjectId, call.ProjectId,
            CaptureClassification.AtlasArguments, [request], secrets);
        using var output = CaptureSanitizer.AtlasResult(call.ProjectId, inspection, result, secrets);
        var key = keys.Open();
        try
        {
            return await SaveAsync(CaptureClassification.AtlasArguments, arguments) &&
                await SaveAsync(CaptureClassification.AtlasResult, output);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        CaptureIdentity Identity(CaptureClassification classification, int length, bool redacted) =>
            new(call.ProjectId, HexId.New(), trace.InvocationId, trace.Round, ordinal, policy.Revision, policy.Level,
                classification, now, now.AddDays(CaptureLimits.ContentDays), redacted, false, length);

        async Task<bool> SaveAsync(CaptureClassification classification, SanitizedCapture? content)
        {
            using var omitted = content is null ? CaptureSanitizer.Omitted() : null;
            var safe = content ?? omitted!;
            var identity = Identity(classification, safe.Bytes.Length, safe.Redacted);
            return await store.AppendAsync(identity, ObservatoryCaptureCipher.Encrypt(identity, safe.Bytes.Span, key),
                true, cancellation);
        }
    }

    private async Task<bool> MatchesLeaseAsync(AgentCall call, string leaseId, CancellationToken cancellation,
        InferenceLeaseState requiredState = InferenceLeaseState.Active, string? responseSha = null)
    {
        if (!HasValidBinding(call, leaseId))
        {
            return false;
        }

        await using var db = await contexts.CreateDbContextAsync(cancellation);
        return await MatchingLeases(db, call, leaseId, requiredState, responseSha).AnyAsync(cancellation);
    }

    private static bool HasValidBinding(AgentCall call, string leaseId) =>
        call.Role == AgentRole.SoftwareEngineer && call.Purpose == AgentPurpose.SoftwareEngineer &&
        call.Trace is { Round: >= 1 and <= 5 } trace && HexId.IsValid(trace.InvocationId) &&
        call.WorkBinding is { } work && HexId.IsValid(work.RunId) && HexId.IsValid(work.JobId) &&
        ImplementationOutline.IsTaskId(work.WorkItemId) &&
        call.ReferenceId == EngineeringRunState.ReferenceFor(work.RunId, work.WorkItemId) &&
        HexId.IsValid(leaseId);

    private static IQueryable<InferenceLease> MatchingLeases(AppDbContext db, AgentCall call, string leaseId,
        InferenceLeaseState requiredState, string? responseSha)
    {
        var work = call.WorkBinding!;
        var job = JobId.Parse(work.JobId);
        return db.InferenceLeases.Where(lease => lease.Id == leaseId && lease.ProjectId == call.ProjectId &&
            lease.Role == call.Role && lease.ReferenceId == call.ReferenceId && lease.Model == call.Model &&
            lease.SourceSha256 == call.SourceSha256 && lease.State == requiredState &&
            (responseSha == null || lease.ResponseSha256 == responseSha) &&
            db.EngineeringRuns.Any(run => run.Id == work.RunId && run.ProjectId == call.ProjectId && run.JobId == job) &&
            db.EngineeringRunTasks.Any(task => task.RunId == work.RunId && task.WorkItemId == work.WorkItemId));
    }
}
