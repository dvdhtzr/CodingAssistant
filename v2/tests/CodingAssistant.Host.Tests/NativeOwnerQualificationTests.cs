using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Storage;

namespace CodingAssistant.Host.Tests;

/// <summary>Explicit owner-only read-only compatibility test against the real existing
/// historical evidence and archived journal. No container creation/removal, model, production
/// database, new receipt, authorization or generated-source execution.</summary>
public sealed class NativeOwnerQualificationTests
{
    [Fact]
    public async Task Actual_pinned_historical_inspector_and_native_cleanup_observer_agree_on_archived_control()
    {
        if (Environment.GetEnvironmentVariable("CA_V2_OWNER_QUALIFY") != "1")
        {
            Assert.Skip("Explicit owner-local compatibility run only.");
        }

        Assert.True(OperatingSystem.IsWindows());
        var root = Required("CA_V2_OWNER_REPO");
        var node = Required("CA_V2_NATIVE_TEST_NODE");
        var nodeHash = Required("CA_V2_NATIVE_TEST_NODE_SHA256");
        var docker = Required("CA_V2_OWNER_DOCKER");
        var dockerHash = Required("CA_V2_OWNER_DOCKER_SHA256");
        var names = Required("CODINGASSISTANT_TEST_PILOT_RECEIPTS").Split(';');
        var cancellation = TestContext.Current.CancellationToken;

        // Hash the exact checked-out files for this explicit test only. This is not
        // production enrollment; the historical validator still checks the original pins.
        string Hash(string relative)
        {
            using var stream = File.OpenRead(Path.Combine(root, relative));
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        var modules = EvaluationBinderPins.PilotFiles.ToDictionary(name => name, Hash, StringComparer.Ordinal);
        var binding = PilotInspectorBinding.Prepare(new PilotInspectorPins(root, node, nodeHash, docker, dockerHash,
            Hash(PilotInspectorBinding.InspectorPath), Hash(PilotInspectorBinding.BridgePath), modules), names);
        var inspection = await PilotHistoricalInspector.InspectAsync(binding, cancellation);
        Assert.False(inspection.ExecutionEnabled);
        Assert.False(inspection.RuntimeQualified);
        var historicalIds = PilotHistoricalAttempts.ReadIds(inspection.Summary);
        Assert.Equal(23, historicalIds.Count);

        // Select the exact fixed working control from the validated ten-receipt chain.
        // Never choose an arbitrary live container or an active journal.
        var attemptId = inspection.Summary.GetProperty("jobIoQualification").GetProperty("attempts")
            .GetProperty("build-working").GetProperty("attemptId").GetString()!;
        Assert.Contains(attemptId, historicalIds);
        var journal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodingAssistant", "pilot-attempts");
        Assert.True(Directory.Exists(journal));
        PrivateDataDirectory.Ensure(journal);
        Assert.False(Directory.Exists(Path.Combine(journal, "active")));
        var archived = Path.Combine(journal, "attempt-" + HexId.Require(attemptId));
        var identityFile = Path.Combine(archived, "identity.json");
        Assert.True(Directory.Exists(archived));
        PrivateDataDirectory.Ensure(archived);
        PrivateDataDirectory.ValidateFile(identityFile);
        Assert.InRange(new FileInfo(identityFile).Length, 2L, 8192L);
        using var header = JsonDocument.Parse(await File.ReadAllTextAsync(identityFile, cancellation));
        var identity = header.RootElement.GetProperty("identity");
        Assert.Equal(attemptId, identity.GetProperty("attemptId").GetString());

        // Historical IDs are intentionally excluded from the real admission ledger.
        // Construct only an in-memory fixture to exercise the unchanged exact request
        // and Job Object transport against the archived historical control. Do not
        // insert a possible-launch obligation or use a confirmation writer.
        var obligation = ArchivedControlFixture(identity);
        var request = NativeCleanupObservationRequest.Create(obligation);
        var observerModules = NativeCleanupObservationPins.RequiredFiles.ToDictionary(name => name, Hash, StringComparer.Ordinal);
        var observer = NativeCleanupObservationPins.Prepare(root, node, nodeHash, docker, dockerHash, observerModules);
        var first = await NativePreviewJob.ObserveCleanupAsync(request, observer, cancellation);
        var second = await NativePreviewJob.ObserveCleanupAsync(request, observer, cancellation);
        Assert.Equal(first, second);
        Assert.False(first.CleanupConfirmed);
        Assert.False(first.ExecutionEnabled);
        Assert.False(Directory.Exists(Path.Combine(journal, "active")));
        observer.VerifyFiles();
        TestContext.Current.SendDiagnosticMessage("V7_OWNER_READ_ONLY_COMPATIBILITY_PASS: 10 receipts, 23 historical attempts, exact archived control, two independent read-only native observations; no promotion.");
    }

    private static string Required(string key) =>
        Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing owner qualification input: " + key);

    private static NativeDispatchObligation ArchivedControlFixture(JsonElement identity)
    {
        // Reflection is restricted to this test assembly. The historical control is not
        // an authorized v2 attempt, and no state is persisted or returned to the host.
        var item = (NativeDispatchObligation)Activator.CreateInstance(typeof(NativeDispatchObligation), nonPublic: true)!;
        void Set(string property, object value) => typeof(NativeDispatchObligation).GetProperty(property)!.SetValue(item, value);
        foreach (var name in new[] { "AttemptId", "EngineId", "PolicySha256", "ImageId", "CandidateSha256", "ArchiveSha256" })
        {
            var wire = char.ToLowerInvariant(name[0]) + name[1..];
            Set(name, identity.GetProperty(wire).GetString()!);
        }

        Set(nameof(item.AdmissionId), HexId.New());
        Set(nameof(item.ProposalId), HexId.New());
        foreach (var name in new[] { "AuthorizationSha256", "ConsentSha256", "DescriptorSha256", "TransportSha256",
            "HistoricalBindingSha256", "HistoricalEvidenceSha256" })
        {
            Set(name, Sha256Hex.Of("read-only-qualification-fixture:" + name).Value);
        }

        Set(nameof(item.JobName), NativeDispatchObligation.JobNameFor(item.AttemptId));
        Set(nameof(item.State), NativeDispatchObligationState.Interrupted);
        Set(nameof(item.CreatedUtc), DateTimeOffset.UtcNow);
        Set(nameof(item.UpdatedUtc), DateTimeOffset.UtcNow);
        // Exercise the real domain integrity check without fabricating a product claim.
        var digest = typeof(NativeDispatchObligation).GetMethod("ComputeIdentity", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(item, null)!;
        Set(nameof(item.IdentitySha256), digest);
        item.RequireIntact();
        return item;
    }
}
