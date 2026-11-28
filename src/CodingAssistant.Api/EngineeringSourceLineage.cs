using Microsoft.Data.Sqlite;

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
}
