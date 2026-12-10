using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string D8Commit = "ffd59508176b60f68bffe40095638056eca684bd";
    private const string D9Version = "v8-contract-aware-d9-environmental-successor-v1";
    private const string D8ServerVersion = "0.40.18";
    private const string D9ServerVersion = "0.40.21";

    private sealed record D9ZeroEvidence(string[] RequestIds, int Projects, int EngineeringRuns, int Admissions,
        int Jobs, int InferenceLeases);

    private sealed record D9SuccessorBinding(string Version, string Commit, D7CommissionBinding Prior,
        string PriorLedgerSha256, string FailedReportSha256, string D7ValidationSha256, string D7PreviewSha256,
        D9ZeroEvidence ZeroEvidence, string PreviousServerVersion, string SuccessorServerVersion,
        int MaximumSuccessorAttempts, JsonElement EffectiveModelPins)
    {
        public string Digest() => CanonicalJson.Hash(this).Value;

        public string Confirmation() => "AUTHORIZE V8 D9 ENVIRONMENTAL SUCCESSOR " + Digest();

        public D7CommissionBinding Effective() => Prior with
        {
            Commit = Commit,
            Preparation = Prior.Preparation with { ModelPins = EffectiveModelPins },
        };
    }

    private static JsonElement D9ModelPins(JsonElement prior)
    {
        Assert.Equal(D8ServerVersion, Field(prior, "serverVersion"));
        var pins = prior.EnumerateObject().ToDictionary(item => item.Name, item => item.Value.Clone(), StringComparer.Ordinal);
        pins["serverVersion"] = JsonSerializer.SerializeToElement(D9ServerVersion);
        return JsonSerializer.SerializeToElement(pins);
    }

    private static void RequireD9Zero(D7CommissionBinding prior, D9ZeroEvidence evidence)
    {
        Assert.Equal(prior.Preparation.Scenarios.Select(item => item.RequestId), evidence.RequestIds);
        Assert.Equal(2, evidence.RequestIds.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(0, evidence.Projects);
        Assert.Equal(0, evidence.EngineeringRuns);
        Assert.Equal(0, evidence.Admissions);
        Assert.Equal(0, evidence.Jobs);
        Assert.Equal(0, evidence.InferenceLeases);
    }

    private static void RequireD9Binding(D9SuccessorBinding successor, D7CommissionBinding effective)
    {
        Assert.Equal(D9Version, successor.Version);
        Assert.Equal(1, successor.MaximumSuccessorAttempts);
        Assert.Matches("^[a-f0-9]{40}$", successor.Commit);
        Assert.Equal(D8Commit, successor.Prior.Commit);
        Assert.Equal(D7Version, successor.Prior.Version);
        Assert.Equal(D8ServerVersion, successor.PreviousServerVersion);
        Assert.Equal(D9ServerVersion, successor.SuccessorServerVersion);
        Assert.Equal(CanonicalJson.Hash(D9ModelPins(successor.Prior.Preparation.ModelPins)),
            CanonicalJson.Hash(successor.EffectiveModelPins));
        Assert.Equal(CanonicalJson.Hash(successor.Effective()), CanonicalJson.Hash(effective));
        foreach (var hash in new[] { successor.PriorLedgerSha256, successor.FailedReportSha256,
            successor.D7ValidationSha256, successor.D7PreviewSha256 })
        {
            Assert.True(Sha256Hex.IsValid(hash));
        }

        RequireD9Zero(successor.Prior, successor.ZeroEvidence);
    }

    private static async Task RequireCommissioningModelsAsync(JsonElement pins, ModelDefaults defaults,
        OllamaModelCatalog catalog, CancellationToken token)
    {
        // Metadata-only GETs against the fixed loopback catalog. No chat client,
        // generation endpoint, model load, job dispatch or host mutation.
        var server = Field(pins, "serverVersion");
        Assert.Equal(server, await catalog.ReadAsync(token));
        Assert.Equal(Field(pins, "coder"), defaults.Coder);
        Assert.Equal(Field(pins, "qa"), defaults.Qa);
        Assert.Equal(Field(pins, "reviewer"), defaults.Reviewer);
        Assert.Equal(Field(pins, "coderDigest"), await catalog.DigestAsync(defaults.Coder, token));
        Assert.Equal(Field(pins, "qaDigest"), await catalog.DigestAsync(defaults.Qa, token));
        Assert.Equal(Field(pins, "reviewerDigest"), await catalog.DigestAsync(defaults.Reviewer, token));
        Assert.Equal(server, await catalog.ReadAsync(token));
    }

    private static string D9LedgerPath(string priorLedgerPath) =>
        Path.Combine(Path.GetDirectoryName(priorLedgerPath)!, ContractAwareDraftId + "-d9-successor");

    private static async Task<string> ReadD8LedgerAsync(string directory, D7CommissionBinding prior,
        string validationHash, string previewHash, CancellationToken token)
    {
        Assert.True(Directory.Exists(directory), "Consumed D8 ledger must already exist.");
        PrivateDataDirectory.Ensure(directory);
        var names = new[] { "commission.claim", "validated-preview.json" };
        Assert.Equal(names, Directory.EnumerateFileSystemEntries(directory).Select(file => Path.GetFileName(file)!)
            .Order(StringComparer.Ordinal));
        string Digest() => CanonicalJson.Hash(names.Select(name => new
        {
            Name = name,
            Sha256 = BoundedHash(Path.Combine(directory, name)),
        }).ToArray()).Value;
        var hash = Digest();
        var claim = await ReadBoundedJsonAsync(Path.Combine(directory, names[0]), token);
        Assert.Equal(prior.Digest(), CanonicalJson.Hash(claim.GetProperty("binding")).Value);
        Assert.Equal(prior.Confirmation(), Field(claim, "confirmation"));
        var validated = await ReadBoundedJsonAsync(Path.Combine(directory, names[1]), token);
        Assert.Equal(validationHash, Field(validated, "validationSha256"));
        Assert.Equal(previewHash, Field(validated, "previewSha256"));
        Assert.Equal(names, Directory.EnumerateFileSystemEntries(directory).Select(file => Path.GetFileName(file)!)
            .Order(StringComparer.Ordinal));
        Assert.Equal(hash, Digest());
        return hash;
    }

    private static void RequireD8Failure(JsonElement report, D7CommissionBinding prior)
    {
        Assert.Equal(D8Commit, Field(report, "commit"));
        Assert.Equal(D7Version, Field(report, "version"));
        Assert.Equal("Commission", Field(report, "phase"));
        Assert.Equal("ModelPins", Field(report, "stage"));
        Assert.Equal(prior.Digest(), Field(report, "bindingSha256"));
        Assert.Equal(prior.Digest(), CanonicalJson.Hash(report.GetProperty("binding")).Value);
        Assert.Equal(prior.Confirmation(), Field(report, "confirmation"));
        foreach (var flag in new[] { "historicalEvidenceReadbackPassed", "contractReviewPassed",
            "cohortCommissioned", "generationAdmissionEnabled" })
        {
            Assert.True(report.GetProperty(flag).GetBoolean());
        }

        foreach (var flag in new[] { "passed", "actualInferenceRequested", "generatedSourceExecuted",
            "executionEnabled", "coverageApproved", "runtimeQualified", "productAccepted" })
        {
            Assert.False(report.GetProperty(flag).GetBoolean());
        }

        Assert.False(report.TryGetProperty("candidates", out _));
        // The exact historical source line at D8Commit is the final version equality
        // assertion, after the three digest comparisons and before opening the host.
        Assert.Equal("Xunit.Sdk.EqualException", Field(report, "failureType"));
        Assert.Contains(report.GetProperty("failureSourceFrames").EnumerateArray(), frame =>
            Field(frame, "file") == "ActualContractAwareCommissioningTests.cs" &&
            frame.GetProperty("line").GetInt32() == 271);
    }

    private static async Task<D9ZeroEvidence> CaptureD9ZeroAsync(AppDbContext db, D7CommissionBinding prior,
        CancellationToken token)
    {
        var ids = prior.Preparation.Scenarios.Select(item => item.RequestId).ToArray();
        var digest = prior.Digest();
        var first = ids[0];
        var second = ids[1];
        var projects = db.Projects.AsNoTracking().Where(row => ids.Contains(row.RequestId));
        var evidence = new D9ZeroEvidence(ids,
            await projects.CountAsync(token),
            await db.EngineeringRuns.CountAsync(row => projects.Any(project => project.Id == row.ProjectId), token),
            await db.ActivityEvents.CountAsync(row => row.Kind == "BoundedGenerationAdmitted" &&
                (projects.Any(project => project.Id == row.ProjectId) || (row.PayloadJson != null &&
                (row.PayloadJson.Contains(digest) || row.PayloadJson.Contains(first) || row.PayloadJson.Contains(second)))), token),
            await db.Jobs.CountAsync(row => projects.Any(project => project.Id == row.ProjectId) ||
                (row.PayloadJson != null && (row.PayloadJson.Contains(digest) || row.PayloadJson.Contains(first) ||
                row.PayloadJson.Contains(second))), token),
            await db.InferenceLeases.CountAsync(row => projects.Any(project => project.Id == row.ProjectId), token));
        RequireD9Zero(prior, evidence);
        return evidence;
    }

    private static async Task<D9ZeroEvidence> ReadD9ZeroAsync(D7CommissionBinding prior, CancellationToken token)
    {
        var storage = new SqliteDatabase(Path.Combine(OriginalWorkspace, "host"));
        storage.ValidateFiles();
        PrivateDataDirectory.ValidateFile(Path.Combine(storage.Directory, NativeOwnerLease.FileName));
        using var owner = new FileStream(Path.Combine(storage.Directory, NativeOwnerLease.FileName),
            FileMode.Open, FileAccess.Read, FileShare.None);
        var connectionString = new SqliteConnectionStringBuilder(storage.ConnectionString) { Mode = SqliteOpenMode.ReadOnly };
        await using var connection = new SqliteConnection(connectionString.ToString());
        await connection.OpenAsync(token);
        using var tx = connection.BeginTransaction(deferred: true);
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        await db.Database.UseTransactionAsync(tx, token);
        var evidence = await CaptureD9ZeroAsync(db, prior, token);
        await tx.RollbackAsync(token);
        return evidence;
    }

    private static async Task<D9SuccessorBinding> ReconstructD9Async(string commit, D7CommissionBinding prior,
        string ledgerPath, string failurePath, string validationPath, string previewPath, CancellationToken token)
    {
        var validationHash = BoundedHash(validationPath);
        var previewHash = BoundedHash(previewPath);
        var failureHash = BoundedHash(failurePath);
        var validation = await ReadValidationAsync(validationPath, token);
        RequireModelFreeValidation(validation, D8Commit, "V8_CONTRACT_AWARE_COMMISSIONING_PASS", D7ValidationStages);
        Assert.Equal(Path.GetFullPath(Field(validation, "privateReview")), Path.GetFullPath(previewPath));
        Assert.Equal(prior.Digest(), Field(validation, "bindingSha256"));
        var preview = await ReadBoundedJsonAsync(previewPath, token);
        RequirePrivatePreparation(preview, D8Commit, D7Version, "AwaitingExactD7CommissioningAuthorization");
        Assert.Equal("Prepare", Field(preview, "phase"));
        Assert.Equal(prior.Digest(), Field(preview, "bindingSha256"));
        Assert.Equal(prior.Digest(), CanonicalJson.Hash(preview.GetProperty("binding")).Value);
        Assert.Equal(prior.Confirmation(), Field(preview, "confirmation"));
        RequireD8Failure(await ReadBoundedJsonAsync(failurePath, token), prior);
        var ledgerHash = await ReadD8LedgerAsync(ledgerPath, prior, validationHash, previewHash, token);
        var zero = await ReadD9ZeroAsync(prior, token);
        Assert.Equal(ledgerHash, await ReadD8LedgerAsync(ledgerPath, prior, validationHash, previewHash, token));
        Assert.Equal(validationHash, BoundedHash(validationPath));
        Assert.Equal(previewHash, BoundedHash(previewPath));
        Assert.Equal(failureHash, BoundedHash(failurePath));
        var binding = new D9SuccessorBinding(D9Version, commit, prior, ledgerHash, failureHash, validationHash,
            previewHash, zero, D8ServerVersion, D9ServerVersion, 1, D9ModelPins(prior.Preparation.ModelPins));
        RequireD9Binding(binding, binding.Effective());
        return binding;
    }

    private static async Task RequireD9HistoricalFilesAsync(D9SuccessorBinding binding, string ledgerPath,
        string failurePath, string validationPath, string previewPath, CancellationToken token)
    {
        Assert.Equal(binding.PriorLedgerSha256, await ReadD8LedgerAsync(ledgerPath, binding.Prior,
            binding.D7ValidationSha256, binding.D7PreviewSha256, token));
        Assert.Equal(binding.FailedReportSha256, BoundedHash(failurePath));
        Assert.Equal(binding.D7ValidationSha256, BoundedHash(validationPath));
        Assert.Equal(binding.D7PreviewSha256, BoundedHash(previewPath));
    }
}
