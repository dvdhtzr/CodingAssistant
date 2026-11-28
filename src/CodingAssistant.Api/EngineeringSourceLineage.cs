using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace CodingAssistant.Api;

/// <summary>Host-recorded clone lineage, not execution authorization.
/// Historical runs without a receipt cannot acquire one retrospectively.</summary>
internal static class EngineeringSourceLineage
{
    internal static void RecordInheritance(SqliteConnection db,SqliteTransaction tx,
        string taskId,string runId,string parentRunId,string kind)
    {
        if(runId==parentRunId || kind is not ("Resume" or "Repair"))
            throw new StoreFailure("INVALID_STATE");
        var child=EngineeringRunStore.Find(db,tx,runId);
        var parent=EngineeringRunStore.Find(db,tx,parentRunId);
        if(child is null || parent is null || child.TaskId!=taskId || parent.TaskId!=taskId ||
            child.State!="Running" || parent.State=="Running" ||
            child.PlanSha256!=parent.PlanSha256 || child.PlanRevision!=parent.PlanRevision ||
            child.SpecificationSha256!=parent.SpecificationSha256 ||
            child.ArchitectureSha256!=parent.ArchitectureSha256)
            throw new StoreFailure("SOURCE_CHANGED");
        var source=EngineeringMessageStore.SourceFingerprint(db,tx,parentRunId);
        if(source!=EngineeringMessageStore.SourceFingerprint(db,tx,runId))
            throw new StoreFailure("SOURCE_CHANGED");
        TaskStore.Execute(db,tx,"""
            INSERT INTO engineering_source_inheritance(run_id,parent_run_id,source_sha256,kind)
            VALUES(@run,@parent,@source,@kind)
            """,("@run",runId),("@parent",parentRunId),("@source",source),("@kind",kind));
    }

    // Conservative evidence check only. An unobserved write cannot be
    // rescued by a later observed write, even if the hashes happen to agree.
    internal static bool HasCompleteLineage(SqliteConnection db,SqliteTransaction tx,
        string taskId,string runId)
    {
        return CaptureDigest(db,tx,taskId,runId) is not null;
    }

    // Digest covers the exact ordered ancestry and every observed inference,
    // not just a boolean indicating that some evidence was present.
    internal static string? CaptureDigest(SqliteConnection db,SqliteTransaction tx,
        string taskId,string runId)
    {
        var visited=new HashSet<string>(StringComparer.Ordinal);
        var evidence=new List<string>();
        return CheckRun(runId,0)
            ?EngineeringProviderActivity.HashText(JsonSerializer.Serialize(evidence)):null;

        bool CheckRun(string id,int depth)
        {
            if(depth>=128 || !visited.Add(id))return false;
            var run=EngineeringRunStore.Find(db,tx,id);
            if(run is null || run.TaskId!=taskId || run.State=="Running")return false;
            var expected=EngineeringProviderActivity.HashText(string.Empty);
            string? parentId=null, inherited=null;
            using(var command=TaskStore.Command(db,tx,"""
                SELECT parent_run_id,source_sha256 FROM engineering_source_inheritance WHERE run_id=@run
                """,("@run",id)))
            using(var reader=command.ExecuteReader())
                if(reader.Read()){parentId=reader.GetString(0);inherited=reader.GetString(1);}
            if(parentId is not null)
            {
                var parent=EngineeringRunStore.Find(db,tx,parentId);
                if(parent is null || parent.PlanSha256!=run.PlanSha256 ||
                    parent.PlanRevision!=run.PlanRevision ||
                    parent.SpecificationSha256!=run.SpecificationSha256 ||
                    parent.ArchitectureSha256!=run.ArchitectureSha256 ||
                    !CheckRun(parentId,depth+1) ||
                    inherited!=EngineeringMessageStore.SourceFingerprint(db,tx,parentId))return false;
                expected=inherited!;
            }
            evidence.Add(JsonSerializer.Serialize(new {id,run.TaskId,run.PlanRevision,
                run.PlanSha256,run.SpecificationVersion,run.SpecificationSha256,
                run.ArchitectureSha256,run.Model,parentId,inherited}));
            var count=0;
            using(var command=TaskStore.Command(db,tx,"""
                SELECT w.before_source_sha256,w.after_source_sha256,w.lease_id,
                    p.before_source_sha256,p.after_source_sha256,p.plan_sha256,
                    l.task_id,l.reference_id,l.model,l.state,l.agent_id,
                    d.before_digest,d.after_digest,d.response_sha256,p.changes_sha256
                FROM engineering_source_writes w
                LEFT JOIN engineering_source_provenance p ON p.lease_id=w.lease_id AND p.run_id=w.run_id
                LEFT JOIN engineering_inference_leases l ON l.id=p.lease_id
                LEFT JOIN engineering_inference_digest_observations d ON d.lease_id=p.lease_id
                WHERE w.run_id=@run ORDER BY w.sequence
                """,("@run",id)))
            using(var reader=command.ExecuteReader())
                while(reader.Read())
                {
                    if(++count>4096 || reader.GetString(0)!=expected ||
                        Enumerable.Range(2,13).Any(reader.IsDBNull) ||
                        reader.GetString(3)!=expected || reader.GetString(4)!=reader.GetString(1) ||
                        reader.GetString(5)!=run.PlanSha256 || reader.GetString(6)!=taskId ||
                        reader.GetString(7)!=id || reader.GetString(8)!=run.Model ||
                        reader.GetString(9)!="ResponseAccepted" || reader.GetString(10)!="SoftwareEngineer" ||
                        reader.GetString(11)!=reader.GetString(12) ||
                        !InferenceLeaseStore.ValidDigest(reader.GetString(11)) ||
                        !InferenceLeaseStore.ValidDigest(reader.GetString(13)) ||
                        !InferenceLeaseStore.ValidDigest(reader.GetString(14)))return false;
                    evidence.Add(JsonSerializer.Serialize(Enumerable.Range(0,15)
                        .Select(reader.GetString).ToArray()));
                    expected=reader.GetString(1);
                }
            return (count>0 || parentId is not null) &&
                expected==EngineeringMessageStore.SourceFingerprint(db,tx,id);
        }
    }
}
