using CodingAssistant.Application.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>
/// SQLite journal for the explicitly registered M1 qualification seam. It is not part of the
/// default host composition and never creates or dispatches a worker process.
/// </summary>
public sealed class SqliteM1QualificationJournal(SqliteDatabase database) : IM1QualificationJournal
{
    private const string CreateTable = """
        CREATE TABLE IF NOT EXISTS m1_qualification_journal (
            run_id TEXT NOT NULL PRIMARY KEY,
            task_id TEXT NOT NULL,
            plan_hash TEXT NOT NULL,
            source_hash TEXT NOT NULL,
            evaluator_hash TEXT NOT NULL,
            state TEXT NOT NULL,
            dispatch_count INTEGER NOT NULL,
            evidence_sha256 TEXT NULL,
            terminal_committed INTEGER NOT NULL
        );
        """;

    public async Task<M1QualificationSnapshot?> ReadAsync(string runId, CancellationToken cancellation)
    {
        await using var connection = await OpenAsync(cancellation);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT task_id, plan_hash, source_hash, evaluator_hash, state, dispatch_count,
                   evidence_sha256, terminal_committed
            FROM m1_qualification_journal
            WHERE run_id = $run_id;
            """;
        command.Parameters.AddWithValue("$run_id", runId);
        await using var reader = await command.ExecuteReaderAsync(cancellation);
        if (!await reader.ReadAsync(cancellation))
        {
            return null;
        }

        return new M1QualificationSnapshot(
            new M1QualificationBinding(reader.GetString(0), runId, reader.GetString(1), reader.GetString(2), reader.GetString(3)),
            Enum.Parse<M1QualificationState>(reader.GetString(4), ignoreCase: false),
            reader.GetInt32(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetInt32(7) != 0);
    }

    public async Task WriteAsync(M1QualificationSnapshot snapshot, CancellationToken cancellation)
    {
        await using var connection = await OpenAsync(cancellation);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO m1_qualification_journal
                (run_id, task_id, plan_hash, source_hash, evaluator_hash, state,
                 dispatch_count, evidence_sha256, terminal_committed)
            VALUES
                ($run_id, $task_id, $plan_hash, $source_hash, $evaluator_hash, $state,
                 $dispatch_count, $evidence_sha256, $terminal_committed)
            ON CONFLICT(run_id) DO UPDATE SET
                task_id = excluded.task_id,
                plan_hash = excluded.plan_hash,
                source_hash = excluded.source_hash,
                evaluator_hash = excluded.evaluator_hash,
                state = excluded.state,
                dispatch_count = excluded.dispatch_count,
                evidence_sha256 = excluded.evidence_sha256,
                terminal_committed = excluded.terminal_committed;
            """;
        command.Parameters.AddWithValue("$run_id", snapshot.Binding.RunId);
        command.Parameters.AddWithValue("$task_id", snapshot.Binding.TaskId);
        command.Parameters.AddWithValue("$plan_hash", snapshot.Binding.PlanHash);
        command.Parameters.AddWithValue("$source_hash", snapshot.Binding.SourceHash);
        command.Parameters.AddWithValue("$evaluator_hash", snapshot.Binding.EvaluatorHash);
        command.Parameters.AddWithValue("$state", snapshot.State.ToString());
        command.Parameters.AddWithValue("$dispatch_count", snapshot.DispatchCount);
        command.Parameters.AddWithValue("$evidence_sha256", (object?)snapshot.EvidenceSha256 ?? DBNull.Value);
        command.Parameters.AddWithValue("$terminal_committed", snapshot.TerminalCommitted ? 1 : 0);
        await command.ExecuteNonQueryAsync(cancellation);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellation)
    {
        database.EnsurePrivateStorage();
        var connection = new SqliteConnection(database.ConnectionString);
        try
        {
            await connection.OpenAsync(cancellation);
            await using var command = connection.CreateCommand();
            command.CommandText = CreateTable;
            await command.ExecuteNonQueryAsync(cancellation);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }
}
