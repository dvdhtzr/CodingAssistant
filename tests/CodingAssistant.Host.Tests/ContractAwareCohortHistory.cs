using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D5ValidatedCommit = "a7e60fff0bd86bf439b1f8caec2c77b9b34b3068";
    private const string D4FailedCommit = "cdd5ed441b3acced1a1b4f0524741b6c83975744";

    private static void RequireD5Acceptance(JsonElement evidence)
    {
        Assert.Equal(D5ValidatedCommit, Field(evidence, "commit"));
        Assert.Equal("Passed", Field(evidence, "status"));
        Assert.Equal("V8_TASK_SOURCE_CONTRACT_PASS", Field(evidence, "marker"));
        Assert.Equal("ModelFree", Field(evidence, "mode"));
        foreach (var flag in new[] { "actualInferenceRequested", "cohortCommissioned", "generatedSourceExecuted",
            "executionEnabled", "schemaChange", "runtimeQualified", "productAccepted" })
        {
            Assert.False(evidence.GetProperty(flag).GetBoolean());
        }

        var stages = evidence.GetProperty("stages").EnumerateArray().ToArray();
        Assert.Equal(new[] { "format", "build", "task-contract-domain", "task-contract-agents", "task-contract-host",
            "backend", "ef", "frontend-install", "frontend-unit", "frontend-build", "frontend-browser" },
            stages.Select(stage => Field(stage, "name")));
        Assert.All(stages, stage => Assert.Equal(0, stage.GetProperty("exitCode").GetInt32()));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("commit")]
    [InlineData("marker")]
    [InlineData("inference")]
    [InlineData("stage")]
    [InlineData("exit")]
    public void Contract_aware_preparation_requires_complete_model_free_D5_evidence(string control)
    {
        var stages = new[] { "format", "build", "task-contract-domain", "task-contract-agents", "task-contract-host",
            "backend", "ef", "frontend-install", "frontend-unit", "frontend-build", "frontend-browser" };
        var evidence = JsonSerializer.SerializeToElement(new
        {
            commit = control == "commit" ? D4FailedCommit : D5ValidatedCommit,
            status = "Passed",
            marker = control == "marker" ? "WRONG" : "V8_TASK_SOURCE_CONTRACT_PASS",
            mode = "ModelFree",
            actualInferenceRequested = control == "inference",
            cohortCommissioned = false,
            generatedSourceExecuted = false,
            executionEnabled = false,
            schemaChange = false,
            runtimeQualified = false,
            productAccepted = false,
            stages = stages.Where(stage => control != "stage" || stage != "ef")
                .Select(stage => new { name = stage, exitCode = control == "exit" && stage == "build" ? 1 : 0 }).ToArray(),
        });
        if (control == "valid")
        {
            RequireD5Acceptance(evidence);
        }
        else
        {
            Assert.NotNull(Record.Exception(() => RequireD5Acceptance(evidence)));
        }
    }

    private static async Task<string> ReadFailedBoundedLedgerAsync(string directory, BoundedCommissionBinding prior,
        NativeEvaluationBinderPins pins, CancellationToken token)
    {
        var names = new[] { "commission.claim", "positive.admission", "positive.run", "positive.job-result",
            "positive.source.json", "positive.diagnostic.json" };
        Assert.Equal(names.Order(StringComparer.Ordinal),
            Directory.EnumerateFileSystemEntries(directory).Select(file => Path.GetFileName(file)!).Order(StringComparer.Ordinal));
        foreach (var name in names)
        {
            PrivateDataDirectory.ValidateFile(Path.Combine(directory, name));
        }

        string Digest() => CanonicalJson.Hash(names.Select(name => new { Name = name, Sha256 = BoundedHash(Path.Combine(directory, name)) }).ToArray()).Value;
        var ledgerHash = Digest();
        async Task<JsonElement> Read(string name) => await ReadBoundedJsonAsync(Path.Combine(directory, name), token);
        var claim = await Read("commission.claim");
        Assert.Equal(FailedBoundedBinding, prior.Digest());
        Assert.Equal(prior.Digest(), CanonicalJson.Hash(claim.GetProperty("binding")).Value);
        Assert.Equal(prior.Confirmation(), Field(claim, "confirmation"));
        var admission = await Read("positive.admission");
        Assert.Equal(prior.Digest(), Field(admission, "bindingSha256"));
        Assert.Equal("positive", Field(admission, "scenario"));
        Assert.Equal(prior.PositiveRequestId, Field(admission, "requestId"));
        Assert.Equal(1, admission.GetProperty("generation").GetInt32());
        var project = ProjectId.Parse(Field(admission, "projectId"));
        var run = await Read("positive.run");
        Assert.Equal(project.Value, Field(run, "projectId"));
        var runId = Field(run, "runId");
        var jobId = JobId.Parse(Field(run, "jobId"));
        Assert.Equal("Succeeded", Field(await Read("positive.job-result"), "state"));
        var sourcePath = Path.Combine(directory, "positive.source.json");
        Assert.Equal(FailedBoundedPackage, BoundedHash(sourcePath));
        var package = await Read("positive.source.json");
        var scope = package.GetProperty("scope");
        Assert.Equal(FailedBoundedSource, Field(scope, "sourceFingerprint"));
        Assert.Equal(runId, Field(scope, "engineeringRunId"));
        Assert.Equal(Field(admission, "planSha256"), Field(scope, "planSha256"));
        Assert.False(scope.GetProperty("executionEnabled").GetBoolean());
        var diagnostic = await Read("positive.diagnostic.json");
        Assert.Equal(BoundedSourceDiagnostic.Version, Field(diagnostic, "version"));
        Assert.Equal(FailedBoundedSource, Field(diagnostic, "sourceSha256"));
        Assert.Equal(FailedBoundedPackage, Field(diagnostic, "packageSha256"));
        Assert.Equal("SOURCE_CONTRACT_VIOLATIONS", Field(diagnostic, "disposition"));
        Assert.Equal(new[] { "NATIVE_DISPLAY_OUTPUT_REQUIRED", "NATIVE_HISTORY_SECTION_REQUIRED" },
            diagnostic.GetProperty("findings").EnumerateArray().Select(finding => Field(finding, "code")));
        foreach (var flag in new[] { "generatedSourceExecuted", "executionEnabled", "coverageApproved", "runtimeQualified", "productAccepted" })
        {
            Assert.False(diagnostic.GetProperty(flag).GetBoolean());
        }

        // The frozen diagnostic parses inert JSON only. No generated source is materialized or run.
        var (recaptured, exit) = await RunBoundedDiagnosticAsync(pins, "diagnose", sourcePath, FailedBoundedSource, token);
        Assert.Equal(2, exit);
        Assert.Equal(CanonicalJson.Hash(diagnostic), CanonicalJson.Hash(recaptured));
        await ReadFailedBoundedSourceAsync(project, runId, jobId, prior, admission, package, token);
        Assert.Equal(ledgerHash, Digest());
        return ledgerHash;
    }

    private static async Task ReadFailedBoundedSourceAsync(ProjectId project, string runId, JobId jobId,
        BoundedCommissionBinding prior, JsonElement admission, JsonElement package, CancellationToken token)
    {
        var storage = new SqliteDatabase(Path.Combine(OriginalWorkspace, "host"));
        storage.ValidateFiles();
        var lockPath = Path.Combine(storage.Directory, NativeOwnerLease.FileName);
        PrivateDataDirectory.ValidateFile(lockPath);
        using var owner = new FileStream(lockPath, FileMode.Open, FileAccess.Read, FileShare.None);
        var connectionString = new SqliteConnectionStringBuilder(storage.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
        await using var connection = new SqliteConnection(connectionString.ToString());
        await connection.OpenAsync(token);
        using var tx = connection.BeginTransaction(deferred: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.UseTransactionAsync(tx, token);
        var source = await EfEngineeringVerificationReader.ReadAsync(db, project, runId, token);
        var scope = StaticWebVerificationScope.Preview(source);
        Assert.Equal(FailedBoundedSource, scope.SourceFingerprint);
        Assert.Equal(Field(package.GetProperty("scope"), "lineageSha256"), scope.LineageSha256);
        Assert.Equal(Field(admission, "planSha256"), scope.PlanSha256);
        Assert.False(scope.ExecutionEnabled);
        Assert.False(source.SourceDiagnosticCurrent);
        Assert.Equal(EngineeringRunStatus.Generated, source.State.Run.Status);
        Assert.Equal<JobId?>(jobId, source.State.Run.JobId);
        Assert.Equal(CanonicalJson.Hash(package.GetProperty("sourceFiles")),
            CanonicalJson.Hash(source.State.Sources.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray()));
        var projectRow = await db.Projects.AsNoTracking().SingleAsync(row => row.Id == project, token);
        Assert.Equal(prior.PositiveRequestId, projectRow.RequestId);
        Assert.False(await db.Projects.AnyAsync(row => row.RequestId == prior.NegativeRequestId, token));
        var job = await db.Jobs.AsNoTracking().SingleAsync(row => row.Id == jobId, token);
        Assert.Equal<ProjectId?>(project, job.ProjectId);
        Assert.Equal(JobState.Succeeded, job.State);
        var admissionRow = await db.ActivityEvents.AsNoTracking().SingleAsync(row =>
            row.ProjectId == project && row.Kind == "BoundedGenerationAdmitted", token);
        using var payload = JsonDocument.Parse(admissionRow.PayloadJson!);
        var grant = new BoundedGenerationAdmission(prior.Digest(), BoundedDraftHash, "positive", prior.PositiveRequestId,
            project.Value, scope.PlanSha256, Field(prior.ModelPins, "coder"));
        Assert.Equal(grant.Digest(), CanonicalJson.Hash(payload.RootElement.GetProperty("grant")).Value);
        Assert.Equal(runId, Field(payload.RootElement, "runId"));
        Assert.False(await db.ActivityEvents.AnyAsync(row => row.ProjectId == project &&
            (row.Kind == "BehavioralMappingApproved" || row.Kind == "BoundedSourceDiagnosticRecorded"), token));
        var writes = await db.EngineeringSourceWrites.AsNoTracking().Where(row => row.RunId == runId)
            .OrderBy(row => row.Sequence).ToArrayAsync(token);
        Assert.Equal(2, writes.Length);
        Assert.Equal(SourceFingerprints.OfAny([]), writes[0].BeforeSourceSha256);
        Assert.Equal(writes[0].AfterSourceSha256, writes[1].BeforeSourceSha256);
        Assert.Equal(FailedBoundedSource, writes[1].AfterSourceSha256);
        Assert.Equal(2, writes.Select(write => write.LeaseId).Distinct().Count());
        foreach (var write in writes)
        {
            var proof = await db.EngineeringSourceProvenance.AsNoTracking().SingleAsync(row =>
                row.RunId == runId && row.LeaseId == write.LeaseId, token);
            var lease = await db.InferenceLeases.AsNoTracking().SingleAsync(row =>
                row.ProjectId == project && row.Id == write.LeaseId, token);
            Assert.Equal(AgentRole.SoftwareEngineer, lease.Role);
            Assert.Equal(InferenceLeaseState.ResponseAccepted, lease.State);
            Assert.Equal(Field(prior.ModelPins, "coder"), lease.Model);
            Assert.Equal(Field(prior.ModelPins, "coderDigest"), lease.ModelDigest);
            Assert.Equal(scope.PlanSha256, proof.PlanSha256);
            Assert.Equal(EngineeringRunState.ReferenceFor(runId, proof.WorkItemId), lease.ReferenceId);
            Assert.Equal(write.BeforeSourceSha256, proof.BeforeSourceSha256);
            Assert.Equal(write.BeforeSourceSha256, lease.SourceSha256);
            Assert.Equal(write.AfterSourceSha256, proof.AfterSourceSha256);
            Assert.True(Sha256Hex.IsValid(proof.ChangesSha256));
            Assert.True(Sha256Hex.IsValid(lease.ResponseSha256));
        }

        await tx.RollbackAsync(token);
    }
}
