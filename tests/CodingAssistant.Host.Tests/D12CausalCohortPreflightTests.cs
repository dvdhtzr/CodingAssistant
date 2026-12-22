using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private sealed record D12CausalCohortSlot(string CriterionId, string BindingSha256, string InitialPromptSha256);

    private sealed record D12CausalCohortBinding(string Commit, string HistoricalLiveSha256,
        string DispatchValidationSha256, string PreparationSha256, string PromptManifestSha256,
        string DatabaseSha256, string Model, string ModelDigest, string ServerVersion,
        D12CausalCohortSlot[] Slots, int MaximumRounds)
    {
        internal string Digest() => CanonicalJson.Hash(this).Value;
        internal string Confirmation() => "AUTHORIZE D12.3 CAUSAL COHORT " + Digest();

        internal void Validate()
        {
            if (Commit.Length != 40 || Commit.Any(c => !Uri.IsHexDigit(c) || char.IsUpper(c)) ||
                new[] { HistoricalLiveSha256, DispatchValidationSha256, PreparationSha256, PromptManifestSha256,
                    DatabaseSha256, ModelDigest }.Any(hash => !Sha256Hex.IsValid(hash)) ||
                !ModelName.IsValidLocal(Model) || string.IsNullOrWhiteSpace(ServerVersion) ||
                Slots.Length is < 1 or > 128 || MaximumRounds != Slots.Length * 3 ||
                Slots.Any(slot => string.IsNullOrWhiteSpace(slot.CriterionId) ||
                    !Sha256Hex.IsValid(slot.BindingSha256) || !Sha256Hex.IsValid(slot.InitialPromptSha256)) ||
                Slots.Select(slot => slot.CriterionId).Distinct(StringComparer.Ordinal).Count() != Slots.Length ||
                Slots.Select(slot => slot.BindingSha256).Distinct(StringComparer.Ordinal).Count() != Slots.Length ||
                !Slots.Select(slot => slot.CriterionId).SequenceEqual(
                    Slots.Select(slot => slot.CriterionId).Order(StringComparer.Ordinal)))
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }
    }

    // A fixed-root one-way cohort claim. This increment exercises claims
    // only in disposable fixture directories; no live entry point calls it.
    private sealed class D12CausalCohortClaim(string localData, D12CausalCohortBinding binding)
    {
        private readonly string root = D12CausalFixedDirectory(localData, binding.HistoricalLiveSha256);
        private string? claimHash;

        internal void Claim(string confirmation)
        {
            binding.Validate();
            if (confirmation != binding.Confirmation() || claimHash is not null)
            {
                throw new DomainException(ErrorCode.ApprovalMismatch);
            }

            if (Path.Exists(root))
            {
                throw new IOException("Existing causal cohort root; no replay.");
            }

            var parent = Path.GetDirectoryName(root)!;
            PrivateDataDirectory.Ensure(parent);
            var ledger = new BoundedCommissionLedger(root);
            ledger.WriteOnce("cohort.claim", binding);
            claimHash = BoundedHash(Path.Combine(root, "cohort.claim"));
        }

        internal string RequireSlot(string criterionId, string bindingSha256, string promptSha256)
        {
            var claim = Path.Combine(root, "cohort.claim");
            if (claimHash is null || !File.Exists(claim))
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            PrivateDataDirectory.Ensure(root);
            PrivateDataDirectory.ValidateFile(claim);
            if (BoundedHash(claim) != claimHash ||
                claimHash != Sha256Hex.Of(CanonicalJson.Serialize(binding)).Value)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            var slot = binding.Slots.SingleOrDefault(item => item.CriterionId == criterionId);
            if (slot is null || slot.BindingSha256 != bindingSha256 || slot.InitialPromptSha256 != promptSha256)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            return Path.Combine(root, Sha256Hex.Of(criterionId).Value);
        }
    }

    [Fact]
    public void D12_3_causal_cohort_claim_controls()
    {
        var local = Path.Combine(Path.GetTempPath(), "ca-d12-cohort-" + HexId.New());
        var hash = Sha256Hex.Of("fixture").Value;
        var slot = new D12CausalCohortSlot("workflow:1", hash, Sha256Hex.Of("prompt").Value);
        var binding = new D12CausalCohortBinding(new string('a', 40), hash, hash, hash, hash, hash,
            "fixture:latest", hash, "0.40.21", [slot], 3);
        var root = D12CausalFixedDirectory(local, hash);
        try
        {
            PrivateDataDirectory.Ensure(local);
            var claim = new D12CausalCohortClaim(local, binding);
            Assert.Throws<DomainException>(() => claim.RequireSlot(slot.CriterionId, slot.BindingSha256, slot.InitialPromptSha256));
            Assert.Throws<DomainException>(() => claim.Claim("wrong"));
            Assert.False(Path.Exists(root));
            claim.Claim(binding.Confirmation());
            Assert.Equal(Path.Combine(root, Sha256Hex.Of(slot.CriterionId).Value),
                claim.RequireSlot(slot.CriterionId, slot.BindingSha256, slot.InitialPromptSha256));
            Assert.Throws<DomainException>(() => claim.RequireSlot(slot.CriterionId, slot.BindingSha256, hash));
            Assert.Throws<DomainException>(() => claim.RequireSlot("other", slot.BindingSha256, slot.InitialPromptSha256));
            var reopened = new D12CausalCohortClaim(local, binding);
            Assert.Throws<IOException>(() => reopened.Claim(binding.Confirmation()));
            Assert.Throws<DomainException>(() => reopened.RequireSlot(slot.CriterionId, slot.BindingSha256, slot.InitialPromptSha256));
            var changed = binding with { Commit = new string('b', 40) };
            Assert.Throws<IOException>(() => new D12CausalCohortClaim(local, changed).Claim(changed.Confirmation()));
            var torn = binding with { HistoricalLiveSha256 = Sha256Hex.Of("torn").Value };
            PrivateDataDirectory.Ensure(D12CausalFixedDirectory(local, torn.HistoricalLiveSha256));
            Assert.Throws<IOException>(() => new D12CausalCohortClaim(local, torn).Claim(torn.Confirmation()));
            // Simulate a changed claim in disposable data only.
            File.AppendAllText(Path.Combine(root, "cohort.claim"), " ");
            Assert.Throws<DomainException>(() => claim.RequireSlot(slot.CriterionId, slot.BindingSha256, slot.InitialPromptSha256));
        }
        finally
        {
            if (Directory.Exists(local))
            {
                Directory.Delete(local, recursive: true);
            }
        }
    }

    [Fact]
    public async Task D12_3_owner_causal_cohort_preflight()
    {
        var output = Environment.GetEnvironmentVariable("CA_V8_D12_3_COHORT_OUTPUT");
        if (string.IsNullOrEmpty(output))
        {
            Assert.Skip("Explicit owner-local evidence only.");
            return;
        }

        var dispatchPath = D11Required("CA_V8_D12_3_COHORT_DISPATCH");
        var preparationPath = D11Required("CA_V8_D12_3_COHORT_PREPARATION");
        var promptPath = D11Required("CA_V8_D12_3_COHORT_PROMPTS");
        var commit = D11Required("CA_V8_D12_3_COHORT_COMMIT");
        var files = new[] { dispatchPath, preparationPath, promptPath };
        var hashes = files.ToDictionary(path => path, BoundedHash, StringComparer.Ordinal);
        var dispatch = await ReadValidationAsync(dispatchPath, Token);
        Assert.Equal("8aa95d6791966fabf86aa6918f4c4f552e4b3065", Field(dispatch, "commit"));
        Assert.Equal("Passed", Field(dispatch, "status"));
        Assert.Equal("V8_D12_CAUSAL_DISPATCH_PASS", Field(dispatch, "marker"));
        Assert.All(dispatch.GetProperty("stages").EnumerateArray(), stage =>
            Assert.Equal(0, stage.GetProperty("exitCode").GetInt32()));
        Assert.Equal(hashes[preparationPath], Field(dispatch, "preparationSha256"));
        Assert.Equal(hashes[promptPath], Field(dispatch, "promptManifestSha256"));
        var prepared = await ReadBoundedJsonAsync(preparationPath, Token);
        var prompts = await ReadBoundedJsonAsync(promptPath, Token);
        Assert.Equal("ModelFreeCausalPreparation", Field(prepared, "stage"));
        Assert.Equal("ModelFreeCausalPromptManifest", Field(prompts, "stage"));
        Assert.Equal(hashes[preparationPath], Field(prompts, "preparationSha256"));
        Assert.Equal(Field(prepared, "schemaSha256"), Field(prompts, "schemaSha256"));
        var root = D12CausalFixedDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Field(prepared, "historicalLiveSha256"));
        Assert.Equal(root, Field(prepared, "fixedDirectory"));
        Assert.False(Path.Exists(root), "Existing causal cohort root; no replay.");
        foreach (var flag in new[] { "actualInferenceRequested", "generatedSourceExecuted", "repairAuthorized", "executionEnabled" })
        {
            Assert.False(dispatch.GetProperty(flag).GetBoolean());
            Assert.False(prepared.GetProperty(flag).GetBoolean());
            Assert.False(prompts.GetProperty(flag).GetBoolean());
        }

        var slots = prepared.GetProperty("plans").EnumerateArray().Select(plan =>
        {
            var criterion = Field(plan.GetProperty("binding"), "criterionId");
            var hash = Field(plan, "bindingSha256");
            Assert.Equal(hash, CanonicalJson.Hash(plan.GetProperty("binding")).Value);
            var prompt = Assert.Single(prompts.GetProperty("plans").EnumerateArray(), item => Field(item, "criterionId") == criterion);
            Assert.Equal(hash, Field(prompt, "bindingSha256"));
            var initial = prompt.GetProperty("rounds")[0];
            Assert.Equal("ExactInitialPrompt", Field(initial, "scenario"));
            Assert.Equal(Field(plan, "initialAssignmentSha256"), Field(initial, "assignmentSha256"));
            return new D12CausalCohortSlot(criterion, hash, Field(initial, "promptSha256"));
        }).OrderBy(slot => slot.CriterionId, StringComparer.Ordinal).ToArray();
        Assert.Equal(7, slots.Length);
        var binding = new D12CausalCohortBinding(commit, Field(prepared, "historicalLiveSha256"),
            hashes[dispatchPath], hashes[preparationPath], hashes[promptPath], Field(prepared, "actualDatabaseSha256"),
            Field(prepared, "model"), Field(prepared, "modelDigest"), Field(prepared, "serverVersion"), slots,
            prepared.GetProperty("maximumRounds").GetInt32());
        binding.Validate();
        // Metadata GETs only. No /api/chat, model load, install or substitution.
        var catalog = new OllamaModelCatalog();
        var version = await catalog.ReadAsync(Token);
        var digest = await catalog.DigestAsync(binding.Model, Token);
        Assert.Equal(binding.ServerVersion, version);
        Assert.Equal(binding.ModelDigest, digest);
        Assert.All(files, path => Assert.Equal(hashes[path], BoundedHash(path)));
        Assert.False(Path.Exists(root));
        new BoundedCommissionLedger(Path.GetDirectoryName(output)!).WriteOnce(Path.GetFileName(output), new
        {
            stage = "ModelFreeCausalCohortPreflight",
            binding,
            bindingSha256 = binding.Digest(),
            observedServerVersion = version,
            observedModelDigest = digest,
            fixedDirectory = root,
            authorizationReady = false,
            authorizationConsumed = false,
            actualInferenceRequested = false,
            generatedSourceExecuted = false,
            repairAuthorized = false,
            executionEnabled = false,
            runtimeQualified = false,
            productAccepted = false,
        });
    }
}
