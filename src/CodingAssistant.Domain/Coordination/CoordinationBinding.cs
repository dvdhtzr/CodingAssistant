using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Coordination;

public enum CoordinationPhase
{
    Planning,
    SourceAndReview,
}

public enum CoordinationOperation
{
    DraftSpecification,
    RecommendTechnologyStack,
    RecommendArchitectureStyle,
    DraftPlan,
    AdmitInitialSource,
    LeadReview,
    QaReview,
    PrepareLeadRepairProposal,
    PrepareQaRepairProposal,
}

public sealed record CoordinationArtifact(int Revision, string Sha256)
{
    internal void Validate()
    {
        if (Revision < 1 || !Sha256Hex.IsValid(Sha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }
}

public sealed record CoordinationChoice(int Revision, string ProposalSha256, string SelectedOptionId)
{
    internal void Validate()
    {
        if (Revision < 1 || !Sha256Hex.IsValid(ProposalSha256) ||
            SelectedOptionId is not { Length: > 0 and <= 80 } ||
            SelectedOptionId.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }
}

public sealed record CoordinationModel(AgentRole Role, string Name, string Digest)
{
    internal void Validate()
    {
        _ = ModelName.Require(Name);
        _ = Sha256Hex.Parse(Digest);
    }
}

/// <summary>Exact baseline; zero revisions mean absent artifacts. No prompt or source content.</summary>
public sealed record CoordinationBaseline(
    int ProjectRevision, string ObjectiveSha256, int InterviewSequence,
    CoordinationArtifact? Specification, int TechnologyRevision, int ArchitectureRevision,
    CoordinationChoice? TechnologyChoice, CoordinationChoice? ArchitectureChoice,
    string? ArchitectureSha256, CoordinationArtifact? Plan, string? RunId,
    string? TechnologyProposalSha256 = null, string? ArchitectureProposalSha256 = null)
{
    internal void Validate(CoordinationPhase phase)
    {
        if (ProjectRevision < 1 || InterviewSequence < 0 ||
            TechnologyRevision < 0 || ArchitectureRevision < 0 ||
            !Sha256Hex.IsValid(ObjectiveSha256) ||
            (TechnologyChoice is { } technology && technology.Revision != TechnologyRevision) ||
            (ArchitectureChoice is { } architecture && architecture.Revision != ArchitectureRevision) ||
            (TechnologyProposalSha256 is not null && (TechnologyRevision < 1 || !Sha256Hex.IsValid(TechnologyProposalSha256))) ||
            (ArchitectureProposalSha256 is not null && (ArchitectureRevision < 1 || !Sha256Hex.IsValid(ArchitectureProposalSha256))) ||
            (TechnologyChoice is { } tc && TechnologyProposalSha256 is not null && tc.ProposalSha256 != TechnologyProposalSha256) ||
            (ArchitectureChoice is { } ac && ArchitectureProposalSha256 is not null && ac.ProposalSha256 != ArchitectureProposalSha256) ||
            (ArchitectureSha256 is not null && !Sha256Hex.IsValid(ArchitectureSha256)) ||
            (RunId is not null && !HexId.IsValid(RunId)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        Specification?.Validate();
        TechnologyChoice?.Validate();
        ArchitectureChoice?.Validate();
        Plan?.Validate();

        if (phase == CoordinationPhase.SourceAndReview &&
            (Specification is null || TechnologyChoice is null || ArchitectureChoice is null ||
             ArchitectureSha256 is null || Plan is null))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }
}

/// <summary>Closed operation vocabulary. Every operation has a one-use budget; no execution,
/// automatic approval, resume, regeneration, or repair writes are in either phase.</summary>
public static class CoordinationOperations
{
    public static IReadOnlyList<CoordinationOperation> For(CoordinationPhase phase) => phase switch
    {
        CoordinationPhase.Planning =>
        [
            CoordinationOperation.DraftSpecification, CoordinationOperation.RecommendTechnologyStack,
            CoordinationOperation.RecommendArchitectureStyle, CoordinationOperation.DraftPlan,
        ],
        CoordinationPhase.SourceAndReview =>
        [
            CoordinationOperation.AdmitInitialSource, CoordinationOperation.LeadReview,
            CoordinationOperation.QaReview, CoordinationOperation.PrepareLeadRepairProposal,
            CoordinationOperation.PrepareQaRepairProposal,
        ],
        _ => throw new DomainException(ErrorCode.InvalidInput),
    };

    public static AgentRole Role(CoordinationOperation operation) => operation switch
    {
        CoordinationOperation.DraftSpecification => AgentRole.ProductOwner,
        CoordinationOperation.RecommendTechnologyStack or CoordinationOperation.RecommendArchitectureStyle =>
            AgentRole.SolutionArchitect,
        CoordinationOperation.DraftPlan or CoordinationOperation.PrepareLeadRepairProposal or
            CoordinationOperation.PrepareQaRepairProposal => AgentRole.TechnicalLead,
        CoordinationOperation.AdmitInitialSource => AgentRole.SoftwareEngineer,
        CoordinationOperation.LeadReview => AgentRole.LeadSoftwareEngineer,
        CoordinationOperation.QaReview => AgentRole.QaEngineer,
        _ => throw new DomainException(ErrorCode.InvalidInput),
    };

    public static IReadOnlyList<AgentRole> ModelRoles(CoordinationPhase phase) => phase switch
    {
        CoordinationPhase.Planning => [AgentRole.ProductOwner, AgentRole.SolutionArchitect, AgentRole.TechnicalLead],
        CoordinationPhase.SourceAndReview => [AgentRole.SoftwareEngineer, AgentRole.LeadSoftwareEngineer, AgentRole.QaEngineer],
        _ => throw new DomainException(ErrorCode.InvalidInput),
    };

    public static bool RequiresInference(CoordinationOperation operation) =>
        operation is not (CoordinationOperation.PrepareLeadRepairProposal or CoordinationOperation.PrepareQaRepairProposal);
}

/// <summary>Versioned, exact opt-in contract. Local model existence and artifact currency must
/// also be validated by the Host in its admission and commit transactions.</summary>
public sealed record CoordinationGrantBinding(
    int SchemaVersion, string ProjectId, string GrantId, int Revision, CoordinationPhase Phase,
    CoordinationBaseline Baseline, CoordinationOperation[] Operations, CoordinationModel[] Models,
    string ContextMode, DateTimeOffset CreatedUtc, DateTimeOffset ExpiresUtc)
{
    public const int CurrentSchemaVersion = 1;
    public const string OrdinaryContext = "OrdinaryNoCapabilityGrant";

    public string Digest() => CanonicalJson.Hash(this).Value;

    public void Validate()
    {
        _ = HexId.Require(ProjectId);
        _ = HexId.Require(GrantId);
        if (SchemaVersion != CurrentSchemaVersion || Revision < 1 ||
            CreatedUtc.Offset != TimeSpan.Zero || ExpiresUtc.Offset != TimeSpan.Zero ||
            ExpiresUtc <= CreatedUtc || ExpiresUtc - CreatedUtc > TimeSpan.FromHours(24) ||
            ContextMode != OrdinaryContext || Baseline is null || Operations is null || Models is null ||
            !Operations.SequenceEqual(CoordinationOperations.For(Phase)) ||
            Models.Any(m => m is null) ||
            !Models.Select(m => m.Role).SequenceEqual(CoordinationOperations.ModelRoles(Phase)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        Baseline.Validate(Phase);
        foreach (var model in Models)
        {
            model.Validate();
        }
    }
}
