using System.Text.Json;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Coordination;

/// <summary>Host-only per-file authority; the source and original review reference never change.</summary>
public sealed record CoordinationLeadRound(JobContext Job, LeadReviewBinding Binding, string Path, string FileSha256)
{
    public AgentRole Role => SourceReviewRoles.FromJobKind(Job.Kind);

    public string ReferenceId => SourceReviewRoles.ReferenceFor(Job.Id, Path, Role);

    public string AdmissionPayload() => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        kind = "Coordinated" + SourceReviewRoles.Prefix(Role) + "ReviewFile",
        jobId = Job.Id.Value,
        reviewBindingSha256 = Binding.Digest(Role),
        origin = Binding.CoordinationOrigin,
        Binding.RunId,
        Binding.SourceSha256,
        Binding.LineageSha256,
        Binding.ModelDigest,
        Path,
        FileSha256,
    });

    public string CompletionPayload(string responseSha256) => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        kind = "Coordinated" + SourceReviewRoles.Prefix(Role) + "ReviewResponse",
        admissionSha256 = Sha256Hex.Of(AdmissionPayload()).Value,
        responseSha256,
    });
}

public sealed record CoordinationLeadFileEvidence(CoordinationLeadRound Round, string LeaseId,
    string ResponseSha256, string AssessmentSha256);
