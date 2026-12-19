using System.Text.Json;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private const string BoundedSpecificationPrefix = BoundedSourceDiagnostic.SpecificationPrefix;
    private const string BoundedDraftHash = "9ee711be1e5880367efde5ff3f258f69770bfadb1e4819e03e2547cbd009f031";
    private static readonly string[] BoundedScenarios = ["positive", "negative-history-persistence"];

    private sealed record BoundedCommissionBinding(string Version, string Commit, string DraftSha256,
        string DraftFileSha256, string RepairReportSha256, string HistoricalEvidenceSha256,
        string DiagnosticSha256, string PreflightSha256, string NodeSha256, string FrozenBuildSha256,
        JsonElement ModelPins, string PositiveRequestId, string NegativeRequestId)
    {
        public string Digest() => CanonicalJson.Hash(this).Value;

        public string Confirmation() => "AUTHORIZE V8 BOUNDED COHORT " + Digest();

        public string RequestId(string scenario) => scenario switch
        {
            "positive" => PositiveRequestId,
            "negative-history-persistence" => NegativeRequestId,
            _ => throw new InvalidOperationException("Unknown cohort scenario."),
        };
    }

    // Fixed draft-keyed private directory; never key the budget by commit, report path or random run ID.
    // CreateNew plus disk flush is a conservative one-way claim. A torn/empty file consumes the
    // opportunity as well. Recovery is readback only: no refund, reschedule, retry or delete operation.
    private sealed class BoundedCommissionLedger(string directory)
    {
        internal string DirectoryPath { get; } = directory;

        internal bool Consumed => Directory.Exists(DirectoryPath) && Directory.EnumerateFileSystemEntries(DirectoryPath).Any();

        internal void Claim(BoundedCommissionBinding binding, string confirmation)
        {
            if (confirmation != binding.Confirmation())
            {
                throw new InvalidOperationException("Exact cohort confirmation required.");
            }

            PrivateDataDirectory.Ensure(DirectoryPath);
            if (Consumed)
            {
                throw new IOException("Cohort authority already consumed.");
            }

            WriteOnce("commission.claim", new { Binding = binding, Confirmation = confirmation });
        }

        internal void Reserve(BoundedCommissionBinding binding, string scenario, string project, string plan)
        {
            var claim = Path.Combine(DirectoryPath, "commission.claim");
            PrivateDataDirectory.ValidateFile(claim);
            using var document = JsonDocument.Parse(File.ReadAllBytes(claim));
            if (CanonicalJson.Hash(document.RootElement.GetProperty("binding")).Value != binding.Digest() ||
                document.RootElement.GetProperty("confirmation").GetString() != binding.Confirmation() ||
                !HexId.IsValid(project) || !Sha256Hex.IsValid(plan))
            {
                throw new InvalidOperationException("Cohort claim mismatch.");
            }

            var request = binding.RequestId(scenario);
            if (scenario == "negative-history-persistence")
            {
                var positive = Path.Combine(DirectoryPath, "positive.admission");
                PrivateDataDirectory.ValidateFile(positive);
                using var admitted = JsonDocument.Parse(File.ReadAllBytes(positive));
                if (admitted.RootElement.GetProperty("bindingSha256").GetString() != binding.Digest() ||
                    admitted.RootElement.GetProperty("projectId").GetString() == project)
                {
                    throw new InvalidOperationException("Distinct sequential scenario identities required.");
                }
            }

            WriteOnce(scenario + ".admission", new
            {
                BindingSha256 = binding.Digest(),
                Scenario = scenario,
                RequestId = request,
                ProjectId = project,
                PlanSha256 = plan,
                Generation = 1,
            });
        }

        internal void WriteOnce<T>(string name, T value)
        {
            PrivateDataDirectory.Ensure(DirectoryPath);
            var file = Path.Combine(DirectoryPath, name);
            PrivateDataDirectory.ValidateFile(file);
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough,
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(file, options))
            {
                var bytes = CanonicalJson.Serialize(value);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            PrivateDataDirectory.ValidateFile(file);
        }
    }

    [Fact]
    public void Bounded_cohort_claim_and_generation_slots_never_replay_or_refund()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ca-bounded-" + HexId.New());
        PrivateDataDirectory.Ensure(directory);
        try
        {
            var binding = new BoundedCommissionBinding("test", new string('a', 40), new string('b', 64),
                new string('c', 64), new string('d', 64), new string('e', 64), new string('f', 64),
                new string('1', 64), new string('2', 64), new string('3', 64),
                JsonSerializer.SerializeToElement(new { Coder = "test" }), HexId.New(), HexId.New());
            var ledger = new BoundedCommissionLedger(directory);
            Assert.Throws<InvalidOperationException>(() => ledger.Claim(binding, "wrong"));
            Assert.False(ledger.Consumed);
            ledger.Claim(binding, binding.Confirmation());
            var reopened = new BoundedCommissionLedger(directory);
            Assert.True(reopened.Consumed);
            Assert.Throws<IOException>(() => reopened.Claim(binding, binding.Confirmation()));
            var project = HexId.New();
            var plan = new string('4', 64);
            reopened.Reserve(binding, "positive", project, plan);
            Assert.Throws<IOException>(() => new BoundedCommissionLedger(directory).Reserve(binding, "positive", project, plan));
            Assert.Throws<InvalidOperationException>(() => reopened.Reserve(binding with { Commit = new string('0', 40) },
                "negative-history-persistence", HexId.New(), plan));
            Assert.Throws<InvalidOperationException>(() => reopened.Reserve(binding, "other", project, plan));
            Assert.Throws<InvalidOperationException>(() => reopened.Reserve(binding, "negative-history-persistence", project, plan));
            reopened.Reserve(binding, "negative-history-persistence", HexId.New(), plan);
            Assert.Throws<IOException>(() => reopened.Reserve(binding, "negative-history-persistence", HexId.New(), plan));
            // A crash after file creation but before writing a valid claim is still terminal.
            var tornDirectory = Path.Combine(directory, "torn");
            PrivateDataDirectory.Ensure(tornDirectory);
            File.WriteAllBytes(Path.Combine(tornDirectory, "commission.claim"), []);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(Path.Combine(tornDirectory, "commission.claim"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            var torn = new BoundedCommissionLedger(tornDirectory);
            Assert.True(torn.Consumed);
            Assert.Throws<IOException>(() => torn.Claim(binding, binding.Confirmation()));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
