using Microsoft.Data.Sqlite;

namespace CodingAssistant.Api;

/// <summary>
/// Owner-configured Ollama preferences for individual MAF participants.
/// These are model choices, not new skills, privileges or execution approvals.
/// A running job pins its selected model in the existing immutable job record.
/// </summary>
public sealed record SetAgentRoleModelRequest(string? Model);
public sealed record AgentRoleModelSelection(
    string Role, string Model, bool Overridden, string Source);

public sealed class AgentRoleModelSettings(TaskStore tasks)
{
    public const string PreferredCoder = "qwen2.5-coder:14b";
    public const string PreferredReviewer = "qwen3.5:9b";
    public const string PreferredQa = "qwen3.6:35b-a3b";
    private static readonly string[] Configurable =
        ["SolutionArchitect", "TechnicalLead", "SoftwareEngineer", "LeadSoftwareEngineer", "QaEngineer"];

    public void Initialize()
    {
        using var db = tasks.Open();
        TaskStore.Execute(db, null, """
            CREATE TABLE IF NOT EXISTS agent_role_models (
                task_id TEXT NOT NULL REFERENCES tasks(id),
                agent_id TEXT NOT NULL CHECK(agent_id IN
                    ('SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')),
                model TEXT NOT NULL,
                updated_utc TEXT NOT NULL,
                PRIMARY KEY(task_id,agent_id)
            );
            """);
        var definition = TaskStore.Scalar(db, null,
            "SELECT sql FROM sqlite_master WHERE name='agent_role_models'");
        if (definition?.Contains("'LeadSoftwareEngineer'", StringComparison.Ordinal) != true)
        {
            using var tx = db.BeginTransaction();
            TaskStore.Execute(db, tx, """
                CREATE TABLE agent_role_models_v2 (
                    task_id TEXT NOT NULL REFERENCES tasks(id),
                    agent_id TEXT NOT NULL CHECK(agent_id IN
                        ('SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')),
                    model TEXT NOT NULL, updated_utc TEXT NOT NULL,
                    PRIMARY KEY(task_id,agent_id)
                );
                INSERT INTO agent_role_models_v2 SELECT * FROM agent_role_models;
                DROP TABLE agent_role_models;
                ALTER TABLE agent_role_models_v2 RENAME TO agent_role_models;
                """);
            tx.Commit();
        }
    }

    // Production hosts lock new work to the owner-approved roster. Existing
    // preference rows remain historical data and never override a locked roster.
    internal void LockAssignments()
    {
        using var db=tasks.Open();
        TaskStore.Execute(db,null,"""
            CREATE TABLE IF NOT EXISTS fixed_agent_model_policy (id INTEGER PRIMARY KEY CHECK(id=1));
            INSERT OR IGNORE INTO fixed_agent_model_policy(id) VALUES(1);
            """);
    }

    internal static bool IsFixed(SqliteConnection db,SqliteTransaction? tx)
        =>TaskStore.Scalar(db,tx,"SELECT name FROM sqlite_master WHERE type='table' AND name='fixed_agent_model_policy'") is not null;

    internal bool IsFixed()
    {
        using var db=tasks.Open();
        return IsFixed(db,null);
    }

    public static string FixedModel(string role) => role switch {
        "ProductOwner" or "SolutionArchitect" or "TechnicalLead" or "LeadSoftwareEngineer" => PreferredReviewer,
        "SoftwareEngineer" => PreferredCoder,
        "QaEngineer" => PreferredQa,
        _ => throw new StoreFailure("INVALID_AGENT_ROLE")
    };

    private static void ValidateRole(string role)
    {
        if (!Configurable.Contains(role, StringComparer.Ordinal))
            throw new StoreFailure("INVALID_AGENT_ROLE");
    }

    private static string DefaultFor(string role, string inherited) =>
        role == "LeadSoftwareEngineer" ? PreferredReviewer :
        role == "SoftwareEngineer" ? PreferredCoder :
        role == "QaEngineer" ? PreferredQa : inherited;

    private static string DefaultSource(string role) =>
        role == "LeadSoftwareEngineer" ? "Screened lead reviewer default" :
        role == "QaEngineer" ? "Screened QA default" :
        role == "SoftwareEngineer" ? "Screened coding default" : "Inherited specification model";

    public string Resolve(string taskId, string role, string inherited)
    {
        ValidateRole(role);
        if (!LocalOllamaModelCatalog.ValidLocalName(inherited))
            throw new StoreFailure("INVALID_INPUT");
        using var db = tasks.Open();
        _ = tasks.GetTask(taskId);
        return Resolve(db, null, taskId, role, inherited);
    }

    internal static string Resolve(SqliteConnection db, SqliteTransaction? tx,
        string taskId, string role, string inherited)
    {
        ValidateRole(role);
        if (!LocalOllamaModelCatalog.ValidLocalName(inherited))
            throw new StoreFailure("INVALID_INPUT");
        if(IsFixed(db,tx))return FixedModel(role);
        var selected = TaskStore.Scalar(db, tx, """
            SELECT model FROM agent_role_models
            WHERE task_id=@task AND agent_id=@role
            """, ("@task", taskId), ("@role", role));
        return selected ?? DefaultFor(role, inherited);
    }

    public IReadOnlyList<AgentRoleModelSelection> Read(string taskId, string inherited,
        string? interviewModel = null)
    {
        if (!LocalOllamaModelCatalog.ValidLocalName(inherited))
            throw new StoreFailure("INVALID_INPUT");
        _ = tasks.GetTask(taskId);
        using var db = tasks.Open();
        if(IsFixed(db,null))return new[]{"ProductOwner"}.Concat(Configurable)
            .Select(role=>new AgentRoleModelSelection(role,FixedModel(role),false,"Fixed team policy")).ToArray();
        var selections = new List<AgentRoleModelSelection> {
            new("ProductOwner", interviewModel ?? inherited, false,
                interviewModel is null ? "Default for Product Discovery" :
                    "Pinned interview model")
        };
        foreach (var role in Configurable)
        {
            var selected = TaskStore.Scalar(db, null, """
                SELECT model FROM agent_role_models
                WHERE task_id=@task AND agent_id=@role
                """, ("@task", taskId), ("@role", role));
            selections.Add(new(role, selected ?? DefaultFor(role, inherited),
                selected is not null,
                selected is not null ? "Owner choice" :
                    DefaultSource(role)));
        }
        return selections;
    }

    public AgentRoleModelSelection Set(string taskId, string role, string? model,
        string inherited)
    {
        ValidateRole(role);
        if (!LocalOllamaModelCatalog.ValidLocalName(inherited) ||
            model is not null && !LocalOllamaModelCatalog.ValidLocalName(model))
            throw new StoreFailure("INVALID_INPUT");
        _ = tasks.GetTask(taskId);
        using var db = tasks.Open();
        using var tx = db.BeginTransaction();
        if(IsFixed(db,tx))throw new StoreFailure("MODEL_ASSIGNMENTS_FIXED");
        if (model is null)
            TaskStore.Execute(db, tx, """
                DELETE FROM agent_role_models
                WHERE task_id=@task AND agent_id=@role
                """, ("@task", taskId), ("@role", role));
        else
            TaskStore.Execute(db, tx, """
                INSERT INTO agent_role_models(task_id,agent_id,model,updated_utc)
                VALUES(@task,@role,@model,@time)
                ON CONFLICT(task_id,agent_id) DO UPDATE
                SET model=excluded.model,updated_utc=excluded.updated_utc
                """, ("@task", taskId), ("@role", role), ("@model", model),
                ("@time", DateTimeOffset.UtcNow.ToString("O")));
        tx.Commit();
        return new AgentRoleModelSelection(role,
            model ?? DefaultFor(role, inherited), model is not null,
            model is not null ? "Owner choice" :
                DefaultSource(role));
    }
}
