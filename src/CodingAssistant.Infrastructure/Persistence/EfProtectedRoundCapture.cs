using System.Security.Cryptography;
using System.Text.Json;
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

    public async Task<bool> RecordQualifiedAsync(AgentCall call, NativeEngineerScope scope, string leaseId,
        RecordingPolicy policy, QualifiedRoundContent content, CancellationToken cancellation)
    {
        if (!QualifiedBinding(call, scope, leaseId) || content.Streaming != scope.Qualification.Streaming ||
            (content.Call is not null && !scope.Qualification.NativeAtlas) || !CaptureSanitizer.QualifiedBounds(content) ||
            policy.ProjectId != scope.ProjectId || policy != await store.ReadPolicyAsync(scope.ProjectId, cancellation) ||
            !await MatchesLeaseAsync(call, leaseId, cancellation))
        {
            return false;
        }

        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        {
            var state = await EfEngineeringStore.LoadAsync(db, scope.ProjectId, scope.RunId, cancellation);
            await EfNativeEngineerAuthority.RequireCurrentJobAsync(db, state, scope, cancellation);
        }

        var now = clock.GetUtcNow();
        var trace = call.Trace!;
        var check = new CaptureIdentity(scope.ProjectId, HexId.New(), trace.InvocationId, trace.Round, null,
            policy.Revision, policy.Level, CaptureClassification.Response, now, now.AddDays(CaptureLimits.ContentDays),
            false, false, 1);
        if (await association.ResolveAsync(check, leaseId, cancellation, requireQualified: true,
            expectedProviderOutcome: content.Call is null ? "AnswerReturned" : "NativeToolReturned") is null)
        {
            return false;
        }

        var secrets = knownSecrets();
        var key = keys.Open();
        try
        {
            if (policy.Level == RecordingLevel.FullProtocol &&
                (!await SaveAsync(CaptureClassification.ProviderRequest, CaptureSanitizer.QualifiedRequest(scope.ProjectId,
                    content, CaptureClassification.ProviderRequest, secrets)) ||
                 !await SaveAsync(CaptureClassification.ProviderResponse, CaptureSanitizer.QualifiedResponse(scope.ProjectId, content, secrets))))
            {
                return false;
            }

            return await SaveAsync(CaptureClassification.Instructions, CaptureSanitizer.QualifiedRequest(scope.ProjectId,
                    content, CaptureClassification.Instructions, secrets)) &&
                await SaveAsync(CaptureClassification.Context, CaptureSanitizer.QualifiedRequest(scope.ProjectId,
                    content, CaptureClassification.Context, secrets)) &&
                await SaveAsync(CaptureClassification.Response, content.Answer is { } answer
                    ? CaptureSanitizer.Text(scope.ProjectId, scope.ProjectId, CaptureClassification.Response, [answer], secrets) : null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        Task<bool> SaveAsync(CaptureClassification classification, SanitizedCapture? safe) =>
            SaveQualifiedProjectionAsync(check with { CaptureId = HexId.New(), Classification = classification },
                safe, key, secrets, cancellation);
    }

    public async Task<bool> RecordQualifiedConsultationAsync(AgentCall call, NativeEngineerScope scope, string leaseId,
        RecordingPolicy policy, int ordinal, AtlasInspection inspection, QualifiedNativeCall? nativeCall,
        string? legacyRequest, string result, CancellationToken cancellation)
    {
        if (!QualifiedBinding(call, scope, leaseId) || scope.Qualification.NativeAtlas != (nativeCall is not null) ||
            (nativeCall is null) == (legacyRequest is null) || ordinal is < 1 or > 2 ||
            policy.ProjectId != scope.ProjectId || policy != await store.ReadPolicyAsync(scope.ProjectId, cancellation) ||
            !await MatchesLeaseAsync(call, leaseId, cancellation, InferenceLeaseState.ResponseAccepted))
        {
            return false;
        }

        var trace = call.Trace!;
        await using (var db = await contexts.CreateDbContextAsync(cancellation))
        {
            var state = await EfEngineeringStore.LoadAsync(db, scope.ProjectId, scope.RunId, cancellation);
            await EfNativeEngineerAuthority.RequireCurrentJobAsync(db, state, scope, cancellation);
            if (nativeCall is { } native)
            {
                var operation = native.Name switch
                {
                    "atlas_find_symbols" => "atlas.find_symbols",
                    "atlas_get_relationships" => "atlas.get_relationships",
                    "atlas_source_excerpt" => "atlas.source_excerpt",
                    _ => "",
                };
                if (operation != inspection.Name ||
                    native.ArgumentName != (operation == "atlas.find_symbols" ? "query" : "symbolId") ||
                    string.IsNullOrWhiteSpace(native.Argument) || native.Argument.Length > 80 ||
                    native.Argument.Any(char.IsControl) || native.ProviderIndex is not (null or 0))
                {
                    return false;
                }

                var turn = new NativeAtlasTurn(leaseId, trace.Round, ordinal, operation);
                if (!await EfInferenceLeaseStore.AcceptedNativeToolAsync(db, scope, turn, cancellation) ||
                    !state.HasCompletedNativeAtlas(scope, turn))
                {
                    return false;
                }
            }
            else if (!await db.InferenceLeases.AnyAsync(lease => lease.Id == leaseId && lease.ResponseSha256 == null,
                cancellation))
            {
                return false;
            }
        }

        var now = clock.GetUtcNow();
        var check = new CaptureIdentity(scope.ProjectId, HexId.New(), trace.InvocationId, trace.Round, ordinal,
            policy.Revision, policy.Level, CaptureClassification.AtlasArguments, now, now.AddDays(CaptureLimits.ContentDays),
            false, false, 1);
        if (await association.ResolveAsync(check, leaseId, cancellation, requireQualified: true,
            expectedProviderOutcome: nativeCall is null ? "AnswerReturned" : "NativeToolReturned",
            expectedInspection: inspection) is null)
        {
            return false;
        }

        var secrets = knownSecrets();
        var request = nativeCall is null ? legacyRequest! : JsonSerializer.Serialize(new
        {
            name = nativeCall.Name,
            arguments = new Dictionary<string, string> { [nativeCall.ArgumentName] = nativeCall.Argument },
            providerIndex = nativeCall.ProviderIndex,
        });
        var key = keys.Open();
        try
        {
            return await SaveQualifiedProjectionAsync(check, CaptureSanitizer.Text(scope.ProjectId, scope.ProjectId,
                CaptureClassification.AtlasArguments, [request], secrets), key, secrets, cancellation) &&
                await SaveQualifiedProjectionAsync(check with { CaptureId = HexId.New(), Classification = CaptureClassification.AtlasResult },
                    CaptureSanitizer.AtlasResult(scope.ProjectId, inspection, result, secrets), key, secrets, cancellation);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private async Task<bool> SaveQualifiedProjectionAsync(CaptureIdentity template, SanitizedCapture? content,
        byte[] key, IReadOnlyList<string> secrets, CancellationToken cancellation)
    {
        using (content)
        using (var omitted = CaptureSanitizer.Omitted())
        {
            var safe = content ?? omitted;
            var identity = template with { PlaintextBytes = safe.Bytes.Length, Redacted = safe.Redacted };
            using var decoded = JsonDocument.Parse(safe.Bytes);
            if (!CaptureSanitizer.SafeReadback(identity, decoded.RootElement, secrets))
            {
                safe = omitted;
                identity = template with { PlaintextBytes = safe.Bytes.Length, Redacted = true };
                using var marker = JsonDocument.Parse(safe.Bytes);
                if (!CaptureSanitizer.SafeReadback(identity, marker.RootElement, secrets))
                {
                    return false;
                }
            }

            cancellation.ThrowIfCancellationRequested();
            return await store.AppendAsync(identity, ObservatoryCaptureCipher.Encrypt(identity, safe.Bytes.Span, key),
                true, cancellation);
        }
    }

    private static bool QualifiedBinding(AgentCall call, NativeEngineerScope scope, string leaseId) =>
        OperatingSystem.IsWindows() && HasValidBinding(call, leaseId) && call.TypedHistoryMessageCount is > 0 &&
        call.ProjectId == scope.ProjectId && call.Model == scope.Model && call.ReferenceId == scope.ReferenceId &&
        call.SourceSha256 == scope.SourceSha256 && call.Trace!.InvocationId == scope.InvocationId &&
        call.WorkBinding == new AgentWorkBinding(scope.RunId, scope.WorkItemId, scope.JobId.Value);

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
