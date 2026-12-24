using System.Text;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Knowledge;

public sealed record KnowledgeSourceDraft(ProjectId ProjectId, string SourceId, int ExpectedVersion,
    string? PreviousApprovalSha256, string Title, string Text, string Model, string ModelDigest, KnowledgeProvenance? Provenance = null);

public sealed record KnowledgeSourcePreview(string SourceSha256, string ApprovalSha256, string Confirmation,
    int Version, int ChunkCount);

/// <summary>Exact owner approval of one immutable source version for Solution Architect knowledge.</summary>
public static class KnowledgeSourceApproval
{
    public const int MaximumSourceBytes = 8_192;
    public const int MaximumTitleCharacters = 120;

    public static KnowledgeSourcePreview Preview(KnowledgeSourceDraft draft)
    {
        _ = ProjectId.Parse(draft.ProjectId.Value);
        _ = HexId.Require(draft.SourceId);
        _ = ModelName.Require(draft.Model);
        _ = Sha256Hex.Parse(draft.ModelDigest);
        if (draft.ExpectedVersion is < 0 or >= int.MaxValue ||
            (draft.ExpectedVersion == 0 ? draft.PreviousApprovalSha256 is not null :
                !Sha256Hex.IsValid(draft.PreviousApprovalSha256)) ||
            string.IsNullOrWhiteSpace(draft.Text) || string.IsNullOrWhiteSpace(draft.Title) ||
            draft.Title.Length > MaximumTitleCharacters ||
            draft.Title.Any(char.IsControl))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        try
        {
            var utf8 = new UTF8Encoding(false, true);
            _ = utf8.GetByteCount(draft.Title);
            if (utf8.GetByteCount(draft.Text) > MaximumSourceBytes)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }
        catch (EncoderFallbackException)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var chunks = KnowledgeChunker.Split(draft.ProjectId, draft.SourceId, draft.Text);
        var sourceSha256 = chunks[0].SourceSha256;
        var version = draft.ExpectedVersion + 1;
        var legacyApproval = CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-source-v1",
            projectId = draft.ProjectId.Value,
            draft.SourceId,
            version,
            draft.PreviousApprovalSha256,
            draft.Title,
            sourceSha256,
            draft.Model,
            draft.ModelDigest,
            purpose = "SolutionArchitect.Architecture",
        }).Value;
        // Legacy approvals keep their original exact hash and Solution Architect-only scope.
        var approval = draft.Provenance is null ? legacyApproval : CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-curation-v2",
            legacyApproval,
            provenanceSha256 = Sha256Hex.Of(KnowledgeCuration.Serialize(draft.Provenance)).Value,
        }).Value;
        return new(sourceSha256, approval, "APPROVE KNOWLEDGE " + approval, version, chunks.Count);
    }

    public static KnowledgeSourcePreview Require(KnowledgeSourceDraft draft, string? confirmation)
    {
        var preview = Preview(draft);
        if (confirmation != preview.Confirmation)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        return preview;
    }

    public static string RevocationConfirmation(ProjectId projectId, string sourceId, int version, string approvalSha256)
    {
        _ = ProjectId.Parse(projectId.Value);
        _ = HexId.Require(sourceId);
        _ = Sha256Hex.Parse(approvalSha256);
        if (version < 1)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var binding = CanonicalJson.Hash(new
        {
            protocol = "codingassistant-knowledge-revoke-v1",
            projectId = projectId.Value,
            sourceId,
            version,
            approvalSha256,
        }).Value;
        return "REVOKE KNOWLEDGE " + binding;
    }
}

/// <summary>Durable source authority; content and approval identity are immutable after admission.</summary>
public sealed class KnowledgeSourceVersion
{
    private KnowledgeSourceVersion()
    {
        SourceId = "";
        Title = "";
        Text = "";
        SourceSha256 = "";
        ApprovalSha256 = "";
        Model = "";
        ModelDigest = "";
    }

    public ProjectId ProjectId { get; private set; }
    public string SourceId { get; private set; }
    public int Version { get; private set; }
    public string? PreviousApprovalSha256 { get; private set; }
    public string Title { get; private set; }
    public string Text { get; private set; }
    public string SourceSha256 { get; private set; }
    public string ApprovalSha256 { get; private set; }
    public string Model { get; private set; }
    public string ModelDigest { get; private set; }
    public DateTimeOffset ApprovedUtc { get; private set; }
    public DateTimeOffset? SupersededUtc { get; private set; }
    public DateTimeOffset? RevokedUtc { get; private set; }
    public int Revision { get; private set; }
    public string? IndexRequestId { get; private set; }
    public KnowledgeIndexState IndexState { get; private set; }
    public DateTimeOffset? IndexStartedUtc { get; private set; }
    public DateTimeOffset? IndexFinishedUtc { get; private set; }
    public string? IndexJson { get; private set; }
    public string? IndexSha256 { get; private set; }
    public string? ProvenanceJson { get; private set; }

    /// <summary>
    /// The origin its provenance states, kept as its own column so that an allowance can be counted
    /// per origin without reading JSON. It is derived from <see cref="ProvenanceJson"/> and never from a
    /// caller, so it cannot say one thing while the curation record says another.
    /// </summary>
    public KnowledgeOrigin? Origin { get; private set; }

    public bool IsAuthorized => SupersededUtc is null && RevokedUtc is null;

    public static KnowledgeSourceVersion Approve(KnowledgeSourceDraft draft, string? confirmation,
        DateTimeOffset now)
    {
        var preview = KnowledgeSourceApproval.Require(draft, confirmation);
        return new()
        {
            ProjectId = draft.ProjectId,
            SourceId = draft.SourceId,
            Version = preview.Version,
            PreviousApprovalSha256 = draft.PreviousApprovalSha256,
            Title = draft.Title,
            Text = draft.Text,
            SourceSha256 = preview.SourceSha256,
            ApprovalSha256 = preview.ApprovalSha256,
            Model = draft.Model,
            ModelDigest = draft.ModelDigest,
            ApprovedUtc = now,
            ProvenanceJson = draft.Provenance is null ? null : KnowledgeCuration.Serialize(draft.Provenance),
            Origin = draft.Provenance?.Origin,
        };
    }

    public void RequireCurrent(string approvalSha256)
    {
        if (!IsAuthorized || ApprovalSha256 != approvalSha256)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        var draft = new KnowledgeSourceDraft(ProjectId, SourceId, Version - 1, PreviousApprovalSha256,
            Title, Text, Model, ModelDigest, ProvenanceJson is null ? null : KnowledgeCuration.Read(ProvenanceJson));
        var preview = KnowledgeSourceApproval.Preview(draft);
        if (preview.ApprovalSha256 != ApprovalSha256 || preview.SourceSha256 != SourceSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }
    }

    public void BeginIndex(string requestId, string? confirmation, DateTimeOffset now)
    {
        RequireCurrent(ApprovalSha256);
        if (IndexState != KnowledgeIndexState.None)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (confirmation != KnowledgeIndexProtocol.Confirmation(this, requestId))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        IndexRequestId = requestId;
        IndexState = KnowledgeIndexState.Indexing;
        IndexStartedUtc = now;
        Revision++;
    }

    public void RequireIndexing(string requestId)
    {
        RequireCurrent(ApprovalSha256);
        if (IndexState != KnowledgeIndexState.Indexing || IndexRequestId != requestId)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }
    }

    public void PublishIndex(string requestId, IReadOnlyList<KnowledgeIndexEntry> entries, DateTimeOffset now)
    {
        RequireIndexing(requestId);
        var validated = KnowledgeIndexProtocol.Validate(this, entries);
        IndexJson = validated.Json;
        IndexSha256 = validated.Sha256;
        IndexState = KnowledgeIndexState.Published;
        IndexFinishedUtc = now;
        Revision++;
    }

    public void StopIndex(string requestId, bool interrupted, DateTimeOffset now)
    {
        if (IndexState != KnowledgeIndexState.Indexing || IndexRequestId != requestId)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        IndexState = interrupted ? KnowledgeIndexState.Interrupted : KnowledgeIndexState.Failed;
        IndexFinishedUtc = now;
        Revision++;
    }

    public IReadOnlyList<KnowledgeIndexEntry> ReadIndex()
    {
        RequireCurrent(ApprovalSha256);
        if (IndexState != KnowledgeIndexState.Published || IndexJson is null || IndexSha256 is null)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return KnowledgeIndexProtocol.Read(this, IndexJson, IndexSha256);
    }

    public void Supersede(KnowledgeSourceVersion successor, DateTimeOffset now)
    {
        if (SupersededUtc is not null || successor.ProjectId != ProjectId || successor.SourceId != SourceId ||
            successor.Version != Version + 1 || successor.PreviousApprovalSha256 != ApprovalSha256)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (IndexState == KnowledgeIndexState.Indexing)
        {
            StopIndex(IndexRequestId!, interrupted: true, now);
        }

        SupersededUtc = now;
        Revision++;
    }

    public void Revoke(string? confirmation, DateTimeOffset now)
    {
        RequireCurrent(ApprovalSha256);
        if (confirmation != KnowledgeSourceApproval.RevocationConfirmation(ProjectId, SourceId, Version, ApprovalSha256))
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (IndexState == KnowledgeIndexState.Indexing)
        {
            StopIndex(IndexRequestId!, interrupted: true, now);
        }

        RevokedUtc = now;
        Revision++;
    }
}
