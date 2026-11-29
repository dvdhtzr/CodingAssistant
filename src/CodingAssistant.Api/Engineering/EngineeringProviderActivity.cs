using System.Security.Cryptography;
using System.Text;

namespace CodingAssistant.Api;

/// <summary>Trusted invocation context for the real local provider. AsyncLocal
/// keeps concurrent project calls separate and restores any enclosing scope.
/// Only fixed request lifecycle metadata is recorded. No prompt, response,
/// hidden reasoning, endpoint override or execution permission is accepted.</summary>
public static class EngineeringProviderActivity
{
    private sealed record Scope(TaskStore Tasks,string TaskId,string AgentId,
        string ReferenceId,string? SourceSha256)
    {
        public string? AcceptedLeaseId { get; set; }
        public string? AcceptedResponseSha { get; set; }
        public string? ValidatedChangeSha { get; set; }
    }
    private static readonly AsyncLocal<Scope?> Current = new();

    private sealed class Restore(Scope? prior) : IDisposable
    {
        public void Dispose() => Current.Value = prior;
    }

    public static IDisposable Enter(TaskStore tasks,string taskId,string agentId,
        string referenceId,string? sourceSha256 = null)
    {
        var previous = Current.Value;
        Current.Value = new Scope(tasks,taskId,agentId,referenceId,sourceSha256);
        return new Restore(previous);
    }

    internal static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    // Called only after the real engineer has validated its final answer.
    // A new transport attempt clears the previous answer identity.
    internal static string? MatchAcceptedResponse(string? response)
    {
        var scope=Current.Value;
        return response is not null && scope is {AgentId:"SoftwareEngineer",AcceptedLeaseId:not null}
            && scope.AcceptedResponseSha==HashText(response)?scope.AcceptedLeaseId:null;
    }

    // Source validation normalizes text (including line endings/trailing
    // newline). Compare the same canonical changeset at both boundaries.
    private static string CanonicalChangeSha(EngineeringChangeSet changes)
    {
        var canonical=MafSoftwareEngineer.Parse(System.Text.Json.JsonSerializer.Serialize(changes));
        return HashText(System.Text.Json.JsonSerializer.Serialize(canonical));
    }

    internal static void BindValidatedChange(string? response,EngineeringChangeSet changes)
    {
        var scope=Current.Value;
        if(scope is not null && MatchAcceptedResponse(response) is not null)
            scope.ValidatedChangeSha=CanonicalChangeSha(changes);
    }

    internal static string? TakeValidatedLease(string taskId,string runId,EngineeringChangeSet changes)
    {
        var scope=Current.Value;
        if(scope is null || scope.AgentId!="SoftwareEngineer" || scope.TaskId!=taskId ||
            scope.ReferenceId!=runId || scope.ValidatedChangeSha!=CanonicalChangeSha(changes))
            return null;
        var id=scope.AcceptedLeaseId;
        scope.ValidatedChangeSha=null;
        return id;
    }

    private static string Role(MafAgentPurpose purpose) => purpose switch
    {
        MafAgentPurpose.Interview or MafAgentPurpose.Specification => "ProductOwner",
        MafAgentPurpose.Architecture => "SolutionArchitect",
        MafAgentPurpose.TechnicalLead => "TechnicalLead",
        MafAgentPurpose.SoftwareEngineer => "SoftwareEngineer",
        MafAgentPurpose.QaEngineer => "QaEngineer",
        MafAgentPurpose.LeadSoftwareEngineer => "LeadSoftwareEngineer",
        _ => ""
    };

    public static void RecordQueued(string model,MafAgentPurpose purpose)
    {
        var scope=Current.Value;
        if(scope is null || Role(purpose)!=scope.AgentId || !LocalInterviewModel.AllowedModel(model))return;
        try
        {
            using var db=scope.Tasks.Open();using var tx=db.BeginTransaction();
            EngineeringActivityStore.Record(db,tx,scope.TaskId,"OllamaRequestQueued",scope.AgentId,
                "OllamaQueue",scope.ReferenceId+":"+Guid.NewGuid().ToString("N"),sourceSha256:scope.SourceSha256,model:model);
            tx.Commit();scope.Tasks.SignalEngineeringActivity(scope.TaskId);
        }
        catch(Exception){/* No fabricated provider activity on telemetry failure. */}
    }

    public static ProviderRequest? StartProvider(string model,MafAgentPurpose purpose,
        CancellationToken cancellation)
    {
        var scope = Current.Value;
        if (scope is null || Role(purpose) != scope.AgentId ||
            !LocalInterviewModel.AllowedModel(model)) return null;
        scope.AcceptedLeaseId=null;scope.AcceptedResponseSha=null;scope.ValidatedChangeSha=null;
        return new ProviderRequest(scope.Tasks,scope.TaskId,scope.AgentId,scope.ReferenceId,
            scope.ReferenceId + ":" + Guid.NewGuid().ToString("N"),
            scope.SourceSha256,model,cancellation);
    }

    public sealed class ProviderRequest : IDisposable
    {
        private readonly TaskStore _tasks;
        private readonly string _taskId,_agentId,_referenceId,_model;
        private readonly string? _sourceSha256;
        private readonly CancellationToken _cancellation;
        private int _finished;

        internal ProviderRequest(TaskStore tasks,string taskId,string agentId,
            string workReferenceId,string referenceId,string? sourceSha256,string model,CancellationToken cancellation)
        {
            _tasks=tasks; _taskId=taskId; _agentId=agentId; _referenceId=referenceId;
            _sourceSha256=sourceSha256; _model=model; _cancellation=cancellation;
            using var db=_tasks.Open();using var tx=db.BeginTransaction();
            InferenceLeaseStore.Start(db,tx,_referenceId,_taskId,_agentId,workReferenceId,_sourceSha256,_model);
            EngineeringActivityStore.Record(db,tx,_taskId,"OllamaRequestStarted",_agentId,
                "OllamaRequest",_referenceId,sourceSha256:_sourceSha256,model:_model);
            tx.Commit();_tasks.SignalEngineeringActivity(_taskId);
        }
        private bool Finish(string state,string kind,string? before=null,string? after=null,string? responseSha=null)
        {
            using var db=_tasks.Open();using var tx=db.BeginTransaction();
            if(!InferenceLeaseStore.Finish(db,tx,_referenceId,_taskId,state))return false;
            if(state=="ResponseAccepted" && _agentId=="SoftwareEngineer")
                InferenceLeaseStore.RecordDigestObservation(db,tx,_referenceId,_taskId,before,after,responseSha);
            EngineeringActivityStore.Record(db,tx,_taskId,kind,_agentId,
                "OllamaRequest",_referenceId,sourceSha256:_sourceSha256,model:_model);
            tx.Commit();_tasks.SignalEngineeringActivity(_taskId);return true;
        }
        public void Complete() => Complete(null,null,null);

        internal void Complete(string? before,string? after,string? responseSha)
        {
            if(Interlocked.Exchange(ref _finished,1)!=0)return;
            if(!Finish("ResponseAccepted","OllamaResponseAccepted",before,after,responseSha))
                throw new StoreFailure("INFERENCE_LEASE_INTERRUPTED");
            var scope=Current.Value;
            if(scope is not null && scope.AgentId=="SoftwareEngineer" &&
                scope.TaskId==_taskId && _referenceId.StartsWith(scope.ReferenceId+":",StringComparison.Ordinal) &&
                InferenceLeaseStore.ValidDigest(before) && before==after &&
                InferenceLeaseStore.ValidDigest(responseSha))
            {
                scope.AcceptedLeaseId=_referenceId;scope.AcceptedResponseSha=responseSha;
            }
        }
        public void Dispose()
        {
            if(Interlocked.Exchange(ref _finished,1)==0)
                try
                {
                    if(_cancellation.IsCancellationRequested)Finish("Cancelled","OllamaRequestCancelled");
                    else Finish("Stopped","OllamaRequestStopped");
                }
                catch(Exception){/* Never mask original failure. Recovery retains uncertain work. */}
        }
    }
}
