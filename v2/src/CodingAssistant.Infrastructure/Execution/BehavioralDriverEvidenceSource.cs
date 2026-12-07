using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;

namespace CodingAssistant.Infrastructure.Execution;

// Explicit host-only configuration. Never accepts pin sets, receipt bytes or assertions from HTTP.
// Default absence fails closed; this is not native session enrollment or an execution adapter.
internal interface IBehavioralDriverEvidenceSource
{
    Task<BehavioralDriverSnapshot> CaptureAsync(AppDbContext context, string evaluatorSha256, CancellationToken cancellation);
}

internal sealed class BehavioralDriverSnapshot(BehavioralDriverBinding binding, Action<AppDbContext> verify,
    Action release) : IDisposable
{
    internal BehavioralDriverBinding Binding { get; } = binding;

    internal void RequireFor(AppDbContext context) => verify(context);

    public void Dispose() => release();
}

internal sealed class BehavioralDriverEvidenceSource : IBehavioralDriverEvidenceSource
{
    internal const string PinsVariable = "CA_BEHAVIORAL_DRIVER_PINS_JSON";

    public async Task<BehavioralDriverSnapshot> CaptureAsync(AppDbContext context, string evaluatorSha256, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var configuration = Environment.GetEnvironmentVariable(PinsVariable);
        if (configuration is not { Length: > 0 and <= 32768 })
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceRequired);
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new DomainException(ErrorCode.PilotLocalWindowsOnly);
        }

        var pins = ReadPins(configuration);
        var lease = NativeOwnerLease.AcquireFor(context);
        try
        {
            var request = NativeEvaluationBinderRequest.PrepareInspection(pins);
            var evidence = await NativeDriverQualification.InspectUnderLeaseAsync(context, lease, request, pins,
                evaluatorSha256, cancellation);
            var binding = Bind(evidence, pins);
            return new BehavioralDriverSnapshot(binding, db =>
            {
                lease.RequireFor(db);
                if (Environment.GetEnvironmentVariable(PinsVariable) != configuration)
                {
                    throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
                }

                request.VerifyFiles();
            }, lease.Dispose);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    internal static BehavioralDriverBinding Bind(NativeDriverQualificationEvidence evidence, NativeEvaluationBinderPins pins)
    {
        var hash = CanonicalJson.Hash(new
        {
            evidence,
            pins.NodeSha256,
            pins.DockerSha256,
            pins.ModulePins,
        }).Value;
        return new(evidence.Version, evidence.EvaluatorSha256, hash, evidence.HistoricallyQualifiedCapabilities);
    }

    private static NativeEvaluationBinderPins ReadPins(string configuration)
    {
        try
        {
            using var document = JsonDocument.Parse(configuration);
            _ = CanonicalJson.Canonicalize(document.RootElement);
            var pins = document.RootElement.Deserialize<NativeEvaluationBinderPins>(new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            });
            if (pins is null || string.IsNullOrWhiteSpace(pins.RepositoryRoot) ||
                string.IsNullOrWhiteSpace(pins.NodeExecutable) || string.IsNullOrWhiteSpace(pins.DockerExecutable) ||
                string.IsNullOrWhiteSpace(pins.ReceiptName) || pins.ModulePins is null ||
                !Sha256Hex.IsValid(pins.NodeSha256) || !Sha256Hex.IsValid(pins.DockerSha256) || !Sha256Hex.IsValid(pins.ReceiptSha256))
            {
                throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
            }

            return pins;
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }
    }
}
