using System.Text.Json;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>Current database binding reconstructed by the future review/admission store.</summary>
public sealed record PilotConsentBinding(ProjectId ProjectId, string ProposalId, string AuthorizationSha256,
    string PilotBindingSha256, string CompleteHistoricalEvidenceSha256, string LineageSha256,
    string ReviewBindingSha256, string ProfileSha256);

/// <summary>Pure, non-executable consent preview. No durable attempt reservation or runtime authorization yet.</summary>
public sealed class PilotConsentPreview
{
    private PilotConsentPreview(PilotConsentBinding binding, string consentSha256)
    {
        Binding = binding;
        ConsentSha256 = consentSha256;
    }

    public PilotConsentBinding Binding { get; }

    public string ConsentSha256 { get; }

    public bool ExecutionEnabled => false;

    public bool RuntimeQualified => false;

    public static PilotConsentPreview Prepare(PilotConsentBinding binding, PilotTransportSelection selection,
        PilotTransportPreview transport, JsonElement historicalEvidence)
    {
        if (!HexId.IsValid(binding.ProjectId.Value) || !HexId.IsValid(binding.ProposalId) ||
            !new[] { binding.AuthorizationSha256, binding.PilotBindingSha256, binding.CompleteHistoricalEvidenceSha256,
                binding.LineageSha256, binding.ReviewBindingSha256, binding.ProfileSha256 }.All(Sha256Hex.IsValid) ||
            selection != transport.Selection)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        PilotHistoricalAttempts.RequireFresh(historicalEvidence, selection.AttemptId);
        // V2's review binding additionally includes the complete source lineage; hash with the canonical serializer.
        var digest = CanonicalJson.Hash(new
        {
            schemaVersion = 4,
            kind = "single-attempt-pilot-consent-preview-only",
            binding,
            selection.AttemptId,
            transport.DescriptorSha256,
            transport.TransportSha256,
            historicalIdentitySha256 = Sha256Hex.Of(CanonicalJson.Canonicalize(historicalEvidence)).Value,
        }).Value;
        return new PilotConsentPreview(binding, digest);
    }

    public void AuthorizeClosed(PilotConsentBinding current, string? confirmation)
    {
        if (current != Binding)
        {
            throw new DomainException(ErrorCode.PilotAdmissionNotCurrent);
        }

        if (confirmation != "AUTHORIZE PILOT " + ConsentSha256)
        {
            throw new DomainException(ErrorCode.PilotAdmissionConfirmationRequired);
        }

        var profile = RuntimeProfiles.Find("static-web");
        RequireClosedPolicy(profile?.QualificationStatus == "QUALIFIED", profile?.ExecutableViaRegistry == true);
    }

    public static void RequireClosedPolicy(bool registryQualified, bool registryExecutable)
    {
        if (!registryQualified || !registryExecutable)
        {
            throw new DomainException(ErrorCode.EvaluationRuntimeUnqualified);
        }

        // Registry promotion alone must not bypass the separately qualified adapter.
        throw new DomainException(ErrorCode.EvaluationExecutionAdapterNotQualified);
    }
}
