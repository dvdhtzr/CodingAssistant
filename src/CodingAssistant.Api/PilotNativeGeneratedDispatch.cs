using System.Text;
using System.Text.Json;

namespace CodingAssistant.Api;

internal sealed partial class PilotExecutionAdmissionStore
{
    // #76 host-owned generated-source dispatch integration. This is the
    // production method that composes the single-use owner-lease admission
    // (BeginNativeDispatch) with the native generated-dispatch launcher,
    // transactional provenance-bound result persistence and independent
    // cleanup observation. It reuses the existing native ownership, candidate
    // reconstruction, bounded process I/O, result ledger and cleanup
    // infrastructure; it adds no new execution authority.
    //
    // It FAILS CLOSED on every platform today and introduces no bypass:
    //   * No admission can reach Authorized, because Authorize and
    //     RequireExecutablePolicy are both closed, so BeginNativeDispatch
    //     throws (PILOT_ADMISSION_NOT_AUTHORIZED / EVALUATION_* ) before any
    //     Windows lease, container create or process launch.
    //   * Even past that gate the generated-dispatch bridge fails closed at
    //     requireGeneratedExecutionGrant, so no generated source executes.
    // Opening either gate is a separate owner decision under exact
    // plan/version/hash, qualified on the owner's Windows host; no HTTP route,
    // model output, caller flag or environment variable can open it here.
    internal async Task<PilotExecutionResult> DispatchGeneratedCandidateAsync(string taskId,string admissionId,
        string ownerDataDirectory,string trustedReceiptName,JsonElement freshTransport,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Owner-lease admission. The closed executable policy and the required
        // Authorized state make this throw before acquiring the Windows lease.
        using var ownership=BeginNativeDispatch(taskId,admissionId,freshTransport);
        // --- Reached only after the owner lifts the closed executable policy on
        // a qualified Windows host. The host already holds the exclusive native
        // owner lease, the single-use dispatch reservation and launch claim. ---
        if(!OperatingSystem.IsWindows())throw new StoreFailure("PILOT_LOCAL_WINDOWS_ONLY");
        token.ThrowIfCancellationRequested();
        var obligation=RequireOwnedDispatchObligation(ownership.Admission);
        var identity=GetNativeRecoveryIdentity(obligation);
        var request=BuildGeneratedDispatchRequest(taskId,ownership.Admission,trustedReceiptName);
        var (dispatchConfig,bridgeSha256)=EvaluationPlanningHostConfiguration.LoadNativeDispatch(ownerDataDirectory);
        JsonElement receipt;
        using(var job=PilotWindowsJob.Create(@"Local\CodingAssistant-Pilot-"+Guid.NewGuid().ToString("N")))
        {
            var dispatched=await job.InvokeGeneratedDispatchAsync(dispatchConfig,bridgeSha256,request,
                TimeSpan.FromMinutes(4),token);
            // Fails closed at requireGeneratedExecutionGrant: a non-zero exit is
            // the expected outcome until the owner lifts the grant gate. The
            // single-use cleanup obligation stays pending for independent
            // recovery; no result is recorded on an interrupted/blocked path.
            if(dispatched.ExitCode!=0)throw new StoreFailure("PILOT_NATIVE_DISPATCH_BLOCKED");
            receipt=dispatched.Response;
            job.ConfirmEmpty();
        }
        token.ThrowIfCancellationRequested();
        // Independent cleanup observation under the same exclusive owner lease,
        // then transactional provenance binding. RecordObservedNativeResult
        // requires archiveSha256 == independently observed JournalSha256 and a
        // confirmed cleanup; a structural fixture alone cannot satisfy it.
        var recovery=EvaluationPlanningHostConfiguration.LoadNativeRecovery(ownerDataDirectory);
        void RequireCurrentRecoveryPins()
        {
            var current=EvaluationPlanningHostConfiguration.LoadNativeRecovery(ownerDataDirectory);
            if(PilotProposalBinding.ConfigurationSha256(current.Config)!=PilotProposalBinding.ConfigurationSha256(recovery.Config)||
                current.BridgeSha256!=recovery.BridgeSha256||current.AdapterSha256!=recovery.AdapterSha256)
                throw new StoreFailure("PILOT_HOST_CONFIGURATION_CHANGED");
        }
        var (response,_)=await ObserveNativeCleanupUnderLeaseAsync(identity,recovery.Config,
            recovery.BridgeSha256,recovery.AdapterSha256,RequireCurrentRecoveryPins,token);
        using var connection=tasks.Open();
        using var tx=connection.BeginTransaction();
        var persisted=RecordObservedNativeResult(connection,tx,identity,taskId,receipt,response);
        token.ThrowIfCancellationRequested();
        tx.Commit();
        return persisted;
    }

    // The obligation and recovery identity were recorded by ClaimNativeLaunch
    // inside BeginNativeDispatch under the same exclusive lease. Re-derive the
    // exact obligation and confirm it is a live, un-discharged dispatch.
    private PilotNativeCleanupObligation RequireOwnedDispatchObligation(PilotExecutionAdmission item)
    {
        var obligation=new PilotNativeCleanupObligation(item.Id,item.AttemptId,item.ConsentSha256,
            item.TransportSha256,@"Local\CodingAssistant-Pilot-"+item.AttemptId);
        if(!PendingNativeCleanup().Contains(obligation))
            throw new StoreFailure("PILOT_NATIVE_CLEANUP_IDENTITY_INVALID");
        return obligation;
    }

    // Reconstruct the exact dispatch request from the owner-private bound
    // transport (identical inputs to the read-only candidate preview) plus the
    // reserved transport descriptor the single-use admission was staged with.
    // No caller supplies the archive, scope, criteria, contract or descriptor.
    private string BuildGeneratedDispatchRequest(string taskId,PilotExecutionAdmission item,string trustedReceiptName)
    {
        var store=new EvaluationExecutionAuthorizationStore(tasks);
        var captured=store.CaptureBoundTransport(taskId,item.ProposalId);
        using var historical=JsonDocument.Parse(captured.Binding.GetProperty("evidenceJson").GetString()!);
        var evidence=historical.RootElement;
        if(!evidence.TryGetProperty("buildQualification",out var build))
            throw new StoreFailure("PILOT_BUILD_EVIDENCE_REQUIRED");
        var receiptNames=captured.Binding.GetProperty("receiptNames").EnumerateArray().Select(x=>x.GetString()!).ToArray();
        if(receiptNames.Length!=10)throw new StoreFailure("PILOT_JOB_IO_EVIDENCE_REQUIRED");
        var selection=new {
            attemptId=item.AttemptId,
            admissionSha256=captured.Descriptor.GetProperty("admissionSha256").GetString(),
            candidateSha256=captured.Descriptor.GetProperty("candidateSha256").GetString(),
            archiveSha256=captured.Input.ArchiveSha256,
            completeEvidenceSha256=evidence.GetProperty("dispatchEvidenceSha256").GetString(),
            policySha256=build.GetProperty("policySha256").GetString(),
            adapterSha256=build.GetProperty("policy").GetProperty("adapterSha256").GetString()
        };
        JsonElement reservedDescriptor;
        using(var db=tasks.Open())
        using(var tx=db.BeginTransaction(deferred:true))
        {
            reservedDescriptor=StoredTransport(db,tx,item);
            tx.Commit();
        }
        var request=JsonSerializer.Serialize(new {
            operation="dispatch-reviewed-candidate",trustedReceiptName,
            receiptNames=receiptNames.Take(7).ToArray(),currentScope=captured.Input.Scope,
            criteria=captured.Input.Criteria,reviewedContract=captured.Contract,
            archiveBase64=Convert.ToBase64String(captured.Input.Archive),selection,reservedDescriptor
        },new JsonSerializerOptions(JsonSerializerDefaults.Web));
        if(Encoding.UTF8.GetByteCount(request)>3*1024*1024)
            throw new StoreFailure("EVALUATION_HOST_REQUEST_TOO_LARGE");
        return request;
    }
}
