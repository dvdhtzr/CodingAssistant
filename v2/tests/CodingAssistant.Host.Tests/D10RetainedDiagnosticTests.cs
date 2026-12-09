using System.Text.Json;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    [Fact]
    public void D10_retained_diagnostic_comparison_preserves_all_values_and_array_order()
    {
        using var retained = JsonDocument.Parse("""{"findings":["a","b"],"nested":{"passed":false,"detail":"a"}}""");
        using var reordered = JsonDocument.Parse("""{"nested":{"detail":"\u0061","passed":false},"findings":["a","b"]}""");
        using var changed = JsonDocument.Parse("""{"findings":["a","b"],"nested":{"passed":true,"detail":"a"}}""");
        using var reversed = JsonDocument.Parse("""{"findings":["b","a"],"nested":{"passed":false,"detail":"a"}}""");
        using var missing = JsonDocument.Parse("""{"findings":["a","b"],"nested":{"passed":false}}""");
        using var duplicate = JsonDocument.Parse("""{"passed":false,"passed":true}""");
        Assert.Equal(CanonicalJson.Hash(retained.RootElement), CanonicalJson.Hash(reordered.RootElement));
        Assert.NotEqual(CanonicalJson.Hash(retained.RootElement), CanonicalJson.Hash(changed.RootElement));
        Assert.NotEqual(CanonicalJson.Hash(retained.RootElement), CanonicalJson.Hash(reversed.RootElement));
        Assert.NotEqual(CanonicalJson.Hash(retained.RootElement), CanonicalJson.Hash(missing.RootElement));
        Assert.Throws<CodingAssistant.Domain.DomainException>(() => CanonicalJson.Hash(duplicate.RootElement));
    }

    [Fact]
    public async Task D10_retained_diagnostic_reproduces_with_original_pins_and_canonical_json()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_D10_RETAINED_READBACK") != "1")
        {
            Assert.Skip("Explicit owner-local D10 static diagnostic readback only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing D10 readback input: " + key);
        var ledger = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-V8-ContractAwareCohort", ContractAwareDraftId + "-d9-successor");
        var claimPath = Path.Combine(ledger, "commission.claim");
        var sourcePath = Path.Combine(ledger, "positive.source.json");
        var diagnosticPath = Path.Combine(ledger, "positive.diagnostic.json");
        var output = Path.GetFullPath(Required("CA_V8_D10_REPRODUCED"));
        var validationRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant-V8-SourceQualityConvergence");
        Assert.Equal(validationRoot, Path.GetDirectoryName(Path.GetDirectoryName(output)));
        Assert.Equal("retained-diagnostic-reproduced.json", Path.GetFileName(output));
        var claim = await ReadBoundedJsonAsync(claimPath, Token);
        const string authority = "bd0d527a1eda66a79709eaeb888e4effc65b2f454dedb23f812a963ad5f6cd41";
        var binding = claim.GetProperty("binding");
        Assert.Equal(authority, CanonicalJson.Hash(binding).Value);
        Assert.Equal("AUTHORIZE V8 D9 ENVIRONMENTAL SUCCESSOR " + authority, Field(claim, "confirmation"));
        var preparation = binding.GetProperty("prior").GetProperty("preparation");
        var original = (await ReadBoundedJsonAsync(Path.Combine(OriginalWorkspace, "positive.review.json"), Token))
            .Deserialize<ActualCandidateReviewPackage>(CandidatePreparationJson)!;
        var pins = original.BinderPins;
        Assert.Equal(Path.GetFullPath(Required("CA_V8_REPO")), pins.RepositoryRoot);
        void RequirePins()
        {
            var binderHash = CanonicalJson.Hash(new
            {
                Pins = pins,
                original.AdditionalPins,
                CurrentLaunchBridgeSha256 = BoundedHash(Path.Combine(pins.RepositoryRoot, NativeQualificationLaunchPins.ScriptPath)),
                Receipts = original.HistoricalReceiptNames,
            }).Value;
            Assert.Equal(Field(preparation, "binderPinsSha256"), binderHash);
            EvaluationBinderPins.RequireFile(pins.NodeExecutable, pins.NodeSha256);
            EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedDiagnosticScript), Field(preparation, "diagnosticSha256"));
            EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedPreflightScript), Field(preparation, "preflightSha256"));
            EvaluationBinderPins.RequireFile(Path.Combine(pins.RepositoryRoot, BoundedFrozenBuild), pins.ModulePins[BoundedFrozenBuild]);
        }

        RequirePins();
        PrivateDataDirectory.ValidateFile(diagnosticPath);
        var retainedHash = BoundedHash(diagnosticPath);
        var claimHash = BoundedHash(claimPath);
        var packageHash = BoundedHash(sourcePath);
        var retained = await ReadBoundedJsonAsync(diagnosticPath, Token);
        Assert.Equal("SOURCE_CONTRACT_VIOLATIONS", Field(retained, "disposition"));
        Assert.Equal(packageHash, Field(retained, "packageSha256"));
        var (reproduced, exit) = await RunBoundedDiagnosticAsync(pins, "diagnose", sourcePath, Field(retained, "sourceSha256"), Token);
        // Write a new diagnostic artifact outside the historical ledger, even when comparison fails.
        Assert.False(Path.Exists(output));
        await using (var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await stream.WriteAsync(CanonicalJson.Canonicalize(reproduced), Token);
        }

        RequirePins();
        Assert.Equal(claimHash, BoundedHash(claimPath));
        Assert.Equal(packageHash, BoundedHash(sourcePath));
        Assert.Equal(retainedHash, BoundedHash(diagnosticPath));
        Assert.Equal(2, exit);
        Assert.Equal(CanonicalJson.Hash(retained).Value, CanonicalJson.Hash(reproduced).Value);
    }
}
