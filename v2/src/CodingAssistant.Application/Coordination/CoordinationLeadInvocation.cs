using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Coordination;

/// <summary>Host-only per-file authority; the source and original review reference never change.</summary>
public sealed record CoordinationLeadRound(JobContext Job, LeadReviewBinding Binding, string Path, string FileSha256)
{
    public string ReferenceId => LeadReviewHandler.ReferenceFor(Job.Id, Path);

    public string AdmissionPayload() => JsonSerializer.Serialize(new
    {
        schemaVersion = 1,
        kind = "CoordinatedLeadReviewFile",
        jobId = Job.Id.Value,
        reviewBindingSha256 = Binding.Digest(),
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
        kind = "CoordinatedLeadReviewResponse",
        admissionSha256 = Sha256Hex.Of(AdmissionPayload()).Value,
        responseSha256,
    });
}

public sealed record CoordinationLeadFileEvidence(CoordinationLeadRound Round, string LeaseId,
    string ResponseSha256, string AssessmentSha256);

/// <summary>Mandatory receipt for a validated candidate, independent of optional observations.</summary>
public sealed class CoordinationLeadInvocation(CoordinationLeadRound round, EngineeringSourceFile file,
    CoordinationLeadAdmissionService authority)
{
    private CoordinationLeadFileEvidence? _accepted;

    public CoordinationLeadRound Round { get; } = round;

    public Task RequireCurrentAsync(CancellationToken cancellation) => authority.RequireRoundAsync(Round, cancellation);

    public AgentCall Bind(AgentCall call)
    {
        if (call.Coordination is not null || call.SourceCoordination is not null || call.LeadCoordination is not null ||
            call.KnowledgeContextSha256 is not null || call.RequireCurrentAsync is not null || call.ExpectedModelDigest is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var bound = call with
        {
            LeadCoordination = this,
            ExpectedModelDigest = Round.Binding.ModelDigest,
            RequireCurrentAsync = RequireCurrentAsync,
        };
        RequireCall(bound);
        return bound;
    }

    public void RequireCall(AgentCall call)
    {
        if (Round.Job.Attempt != 1 || Round.Job.Kind != LeadReviewService.JobKind ||
            Round.Job.BindingSha256 != Round.Binding.Digest() || Round.Binding.CoordinationOrigin is null ||
            call.ProjectId != Round.Job.ProjectId || call.Role != AgentRole.LeadSoftwareEngineer ||
            call.Purpose != AgentPurpose.LeadSoftwareEngineer || call.ReferenceId != Round.ReferenceId ||
            call.Model != Round.Binding.Model || call.SourceSha256 != Round.Binding.SourceSha256 ||
            call.ExpectedModelDigest != Round.Binding.ModelDigest || call.LeadCoordination != this ||
            call.Coordination is not null || call.SourceCoordination is not null || call.KnowledgeContextSha256 is not null ||
            file.Path != Round.Path || file.Sha256 != Round.FileSha256 ||
            Sha256Hex.Of(file.Content).Value != Round.FileSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    public void Accept(AcceptedAgentReply receipt)
    {
        if (_accepted is not null || !HexId.IsValid(receipt.LeaseId) ||
            receipt.ModelDigest != Round.Binding.ModelDigest || !Sha256Hex.IsValid(receipt.ResponseSha256) ||
            Sha256Hex.Of(receipt.Text).Value != receipt.ResponseSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var assessment = LeadReviewContract.Parse(receipt.Text, file);
        _accepted = new(Round, receipt.LeaseId, receipt.ResponseSha256, CanonicalJson.Hash(assessment).Value);
    }

    public CoordinationLeadFileEvidence RequireAccepted(LeadReviewResult result)
    {
        var evidence = _accepted ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        if (evidence.ResponseSha256 != result.ResponseSha256 ||
            evidence.AssessmentSha256 != CanonicalJson.Hash(result.Assessment).Value)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return evidence;
    }
}
