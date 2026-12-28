using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

public enum KnowledgeOrigin
{
    AuthoritativeDocumentation,
    ProjectReference,
    InstitutionalLearning,
}

public enum KnowledgeClaim
{
    Reference,
    Observation,
    Hypothesis,
    AcceptedDecision,
}

/// <summary>Closed host vocabulary. These are context permissions, not tool or work permissions.</summary>
public enum KnowledgePurpose
{
    Requirements,
    Architecture,
    Planning,
    Implementation,
    IndependentLeadReview,
    IndependentQaReview,
}

public sealed record KnowledgeEvidencePointer(long Sequence, string EventSha256);

/// <summary>Owner-attested import metadata. The locator is inert for every origin but
/// <see cref="KnowledgeOrigin.AuthoritativeDocumentation"/>, where the Host read it once on the owner's
/// own act and the evidence names that read; it is never read again, never given to an agent, and an
/// approved passage is text and not an address to follow. Evidence is checked against durable project
/// activity by persistence, not merely asserted by the importer.</summary>
public sealed record KnowledgeProvenance(KnowledgeOrigin Origin, KnowledgeClaim Claim, string Locator,
    string Revision, string License, DateOnly ReviewedOn, DateOnly ReviewBy, string Limitations,
    IReadOnlyList<KnowledgePurpose> Purposes, IReadOnlyList<KnowledgeEvidencePointer> Evidence,
    string? SnapshotSha256 = null);

public static class KnowledgeCuration
{
    public const int MaximumMetadataBytes = 4096;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static AgentRole Role(KnowledgePurpose purpose) => purpose switch
    {
        KnowledgePurpose.Requirements => AgentRole.ProductOwner,
        KnowledgePurpose.Architecture => AgentRole.SolutionArchitect,
        KnowledgePurpose.Planning => AgentRole.TechnicalLead,
        KnowledgePurpose.Implementation => AgentRole.SoftwareEngineer,
        KnowledgePurpose.IndependentLeadReview => AgentRole.LeadSoftwareEngineer,
        KnowledgePurpose.IndependentQaReview => AgentRole.QaEngineer,
        _ => throw new DomainException(ErrorCode.InvalidInput),
    };

    public static string Serialize(KnowledgeProvenance value)
    {
        if (!Enum.IsDefined(value.Origin) || !Enum.IsDefined(value.Claim) ||
            !Bounded(value.Locator, 512) || !Bounded(value.Revision, 160) || !Bounded(value.License, 120) ||
            !Bounded(value.Limitations, 512) || value.ReviewedOn == default ||
            value.ReviewBy < value.ReviewedOn || value.ReviewBy.DayNumber - value.ReviewedOn.DayNumber > 366 ||
            value.Purposes is null || value.Purposes.Count is < 1 or > 6 ||
            value.Purposes.Any(p => !Enum.IsDefined(p)) ||
            !value.Purposes.SequenceEqual(value.Purposes.Distinct().Order()) ||
            value.Evidence is null || value.Evidence.Count > 8 ||
            value.Evidence.Any(e => e is null || e.Sequence <= 0 || !Sha256Hex.IsValid(e.EventSha256)) ||
            !value.Evidence.Select(e => e.Sequence).SequenceEqual(value.Evidence.Select(e => e.Sequence).Distinct().Order()))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        switch (value.Origin)
        {
            case KnowledgeOrigin.AuthoritativeDocumentation:
                // Exactly one pointer: the host read that produced this passage. A passage cannot claim
                // a documentation origin without it, so hand-written text belongs to another origin.
                if (value.Claim != KnowledgeClaim.Reference || value.Evidence.Count != 1 ||
                    !Sha256Hex.IsValid(value.SnapshotSha256) ||
                    !Uri.TryCreate(value.Locator, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                    !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
                    uri.IsLoopback || uri.HostNameType != UriHostNameType.Dns)
                {
                    throw new DomainException(ErrorCode.InvalidInput);
                }

                break;
            case KnowledgeOrigin.ProjectReference:
                if (value.Claim != KnowledgeClaim.Reference || value.Evidence.Count != 0 ||
                    !Sha256Hex.IsValid(value.Revision))
                {
                    throw new DomainException(ErrorCode.InvalidInput);
                }

                break;
            case KnowledgeOrigin.InstitutionalLearning:
                if (value.Claim == KnowledgeClaim.Reference || value.Evidence.Count < 1 ||
                    !Sha256Hex.IsValid(value.Revision) ||
                    value.Purposes.Any(p => p is KnowledgePurpose.IndependentLeadReview or KnowledgePurpose.IndependentQaReview))
                {
                    // Prior team conclusions are not independent review evidence.
                    throw new DomainException(ErrorCode.InvalidInput);
                }

                break;
        }

        var bytes = CanonicalJson.Serialize(value);
        if (bytes.Length > MaximumMetadataBytes)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    public static KnowledgeProvenance Read(string json)
    {
        try
        {
            var value = JsonSerializer.Deserialize<KnowledgeProvenance>(json, Options)
                ?? throw new DomainException(ErrorCode.InvalidInput);
            if (Serialize(value) != json)
            {
                throw new DomainException(ErrorCode.SourceChanged);
            }

            return value;
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    public static void RequireFresh(KnowledgeProvenance value, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        if (value.ReviewedOn > today || value.ReviewBy < today)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }

    public static void RequireUse(string? provenanceJson, AgentRole role, KnowledgePurpose purpose, DateTimeOffset now)
    {
        if (Role(purpose) != role)
        {
            throw new DomainException(ErrorCode.AgentCapabilityDenied);
        }

        if (provenanceJson is null)
        {
            if (purpose != KnowledgePurpose.Architecture)
            {
                throw new DomainException(ErrorCode.AgentCapabilityDenied);
            }

            return;
        }

        var value = Read(provenanceJson);
        RequireFresh(value, now);
        if (!value.Purposes.Contains(purpose))
        {
            throw new DomainException(ErrorCode.AgentCapabilityDenied);
        }
    }

    public static string EvidenceDigest(ActivityEvent evidence) => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-knowledge-evidence-v1",
        projectId = evidence.ProjectId.Value,
        evidence.Sequence,
        evidence.Kind,
        evidence.Actor,
        evidence.Origin,
        evidence.ReferenceType,
        evidence.ReferenceId,
        evidence.ReferenceSequence,
        evidence.SourceSha256,
        evidence.Model,
        evidence.CreatedUtc,
        payloadSha256 = Sha256Hex.Of(evidence.PayloadJson).Value,
    }).Value;

    public static void RequireEvidence(ProjectId projectId, KnowledgeProvenance value, IReadOnlyList<ActivityEvent> rows)
    {
        if (rows.Count != value.Evidence.Count || rows.Any(row => row.ProjectId != projectId ||
            row.Origin != ActivityOrigin.HostObservation || !value.Evidence.Any(e =>
                e.Sequence == row.Sequence && e.EventSha256 == EvidenceDigest(row))))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        if (value.Origin == KnowledgeOrigin.AuthoritativeDocumentation)
        {
            // The one row it names must be the owner's own documentation read. The check above has
            // already bound it to this project, to a host observation, and to its exact digest.
            if (rows.Count != 1 ||
                !rows.All(row => row.Kind == "DocumentationPagesRead" && row.Actor == ActivityActor.HumanOwner))
            {
                throw new DomainException(ErrorCode.InvalidState);
            }

            return;
        }

        if (value.Origin != KnowledgeOrigin.InstitutionalLearning)
        {
            return;
        }

        // A reviewed historical observation is not runtime verification, even after owner curation.
        var reviewed = rows.Any(row => row.SourceSha256 == value.Revision && ((row.Actor == ActivityActor.LeadSoftwareEngineer &&
            row.Kind is "LeadReviewCompleted" or "RootCauseReviewRecorded" or "RootCauseRefinementReviewed") ||
            (row.Actor == ActivityActor.QaEngineer &&
            row.Kind is "QaReviewCompleted" or "BehavioralCriterionReviewed" or "IssueStaticRecheckRecorded")));
        var ownerDecision = rows.Any(row => row.SourceSha256 == value.Revision && row.Actor == ActivityActor.HumanOwner &&
            row.Kind is "RepairFindingClassified" or "BehavioralDiscrepancyResolved");
        if (!reviewed || (value.Claim == KnowledgeClaim.AcceptedDecision && !ownerDecision))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }
    }

    private static bool Bounded(string? text, int length) => !string.IsNullOrWhiteSpace(text) &&
        text.Length <= length && !text.Any(char.IsControl);
}
