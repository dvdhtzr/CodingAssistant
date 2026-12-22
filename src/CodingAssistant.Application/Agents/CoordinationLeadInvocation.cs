using System.Text.Json;
using CodingAssistant.Application.Coordination;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.Application.Agents;

/// <summary>The exact approved inputs a QA review file is checked against.</summary>
public sealed record ReviewedSource(ProjectId ProjectId, ImplementationPlan Plan, ArchitectureBinding Architecture,
    EngineeringSourceFile File, IReadOnlyList<EngineeringSourceFile> Files);

/// <summary>Checks and records one coordinated review file against the current durable grant.</summary>
public interface ICoordinationLeadRounds
{
    Task RequireRoundAsync(CoordinationLeadRound round, CancellationToken cancellation);

    Task<CoordinationLeadFileEvidence> RecordValidatedAsync(CoordinationLeadRound round, AcceptedAgentReply receipt,
        CancellationToken cancellation);
}

/// <summary>Mandatory receipt for a validated candidate, independent of optional observations.</summary>
public sealed class CoordinationLeadInvocation(CoordinationLeadRound round, EngineeringSourceFile file,
    ICoordinationLeadRounds authority, ReviewedSource? qaSnapshot = null)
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
        var role = Round.Role;
        var purpose = role == AgentRole.QaEngineer ? AgentPurpose.QaEngineer : AgentPurpose.LeadSoftwareEngineer;
        if (Round.Job.Attempt != 1 || Round.Job.BindingSha256 != Round.Binding.Digest(role) ||
            Round.Binding.CoordinationOrigin is not { } origin || !origin.MatchesRole(role) ||
            call.ProjectId != Round.Job.ProjectId || call.Role != role ||
            call.Purpose != purpose || call.ReferenceId != Round.ReferenceId ||
            (role == AgentRole.QaEngineer && (qaSnapshot is null || qaSnapshot.File != file ||
                qaSnapshot.ProjectId != Round.Job.ProjectId || qaSnapshot.Plan.PlanSha256 != Round.Binding.PlanSha256 ||
                qaSnapshot.Architecture.Sha256 != Round.Binding.ArchitectureSha256 ||
                SourceFingerprints.Of(qaSnapshot.Files) != Round.Binding.SourceSha256)) ||
            (role == AgentRole.LeadSoftwareEngineer && qaSnapshot is not null) ||
            call.Model != Round.Binding.Model || call.SourceSha256 != Round.Binding.SourceSha256 ||
            call.ExpectedModelDigest != Round.Binding.ModelDigest || call.LeadCoordination != this ||
            call.Coordination is not null || call.SourceCoordination is not null || call.KnowledgeContextSha256 is not null ||
            file.Path != Round.Path || file.Sha256 != Round.FileSha256 ||
            Sha256Hex.Of(file.Content).Value != Round.FileSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    public async Task AcceptAsync(AcceptedAgentReply receipt, CancellationToken cancellation)
    {
        if (_accepted is not null || !HexId.IsValid(receipt.LeaseId) ||
            receipt.ModelDigest != Round.Binding.ModelDigest || !Sha256Hex.IsValid(receipt.ResponseSha256) ||
            Sha256Hex.Of(receipt.Text).Value != receipt.ResponseSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        var assessmentSha256 = Round.Role == AgentRole.QaEngineer
            ? QaAssessmentHash(receipt.Text)
            : CanonicalJson.Hash(LeadReviewContract.Parse(receipt.Text, file)).Value;
        var expected = new CoordinationLeadFileEvidence(Round, receipt.LeaseId, receipt.ResponseSha256, assessmentSha256);
        var retained = await authority.RecordValidatedAsync(Round, receipt, cancellation);
        if (retained != expected)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        _accepted = retained;
    }

    private string QaAssessmentHash(string text)
    {
        var snapshot = qaSnapshot ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        return CanonicalJson.Hash(QaReviewContract.Parse(text, snapshot.Plan, file,
            QaReviewContract.Companions(snapshot.Architecture, file, snapshot.Files))).Value;
    }

    public CoordinationLeadFileEvidence RequireAccepted(AgentRole role, string responseSha256, string assessmentSha256)
    {
        var evidence = _accepted ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        if (Round.Role != role || evidence.ResponseSha256 != responseSha256 ||
            evidence.AssessmentSha256 != assessmentSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return evidence;
    }
}
