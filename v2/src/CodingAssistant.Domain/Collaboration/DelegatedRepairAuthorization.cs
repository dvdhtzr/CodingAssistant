using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>Durable owner approval for one exact-parent repair. Revocation is terminal; consumption never refunds.</summary>
public sealed class DelegatedRepairAuthorization
{
    private DelegatedRepairAuthorization()
    {
        Id = SessionId = BindingJson = BindingSha256 = "";
    }

    public string Id { get; private set; }
    public ProjectId ProjectId { get; private set; }
    public string SessionId { get; private set; }
    public int SessionRevision { get; private set; }
    public string BindingJson { get; private set; }
    public string BindingSha256 { get; private set; }
    public int Revision { get; private set; }
    public string? ConsumedJobId { get; private set; }
    public string? AdmissionSha256 { get; private set; }
    public DateTimeOffset ApprovedUtc { get; private set; }
    public DateTimeOffset? ConsumedUtc { get; private set; }
    public DateTimeOffset? RevokedUtc { get; private set; }

    public static DelegatedRepairAuthorization Approve(DelegatedRepairGrantBinding binding, string? hash,
        string? confirmation, DateTimeOffset now)
    {
        binding.RequireApproval(hash, confirmation);
        var json = JsonSerializer.Serialize(binding);
        if (json.Length > 8192)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        return new()
        {
            Id = binding.GrantId,
            ProjectId = binding.Source.ProjectId,
            SessionId = binding.SessionId,
            SessionRevision = binding.SessionRevision,
            BindingJson = json,
            BindingSha256 = hash!,
            Revision = 1,
            ApprovedUtc = now,
        };
    }

    public DelegatedRepairGrantBinding Binding()
    {
        if (BindingJson.Length > 8192)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var binding = JsonSerializer.Deserialize<DelegatedRepairGrantBinding>(BindingJson)
            ?? throw new DomainException(ErrorCode.SourceChanged);
        if (binding.Digest() != BindingSha256 || binding.GrantId != Id || binding.Source.ProjectId != ProjectId ||
            binding.SessionId != SessionId || binding.SessionRevision != SessionRevision ||
            ((ConsumedJobId is null) != (ConsumedUtc is null)) || ((ConsumedJobId is null) != (AdmissionSha256 is null)) ||
            (ConsumedJobId is not null && (!HexId.IsValid(ConsumedJobId) || !Sha256Hex.IsValid(AdmissionSha256))) ||
            Revision != 1 + (ConsumedJobId is null ? 0 : 1) + (RevokedUtc is null ? 0 : 1) ||
            ConsumedUtc < ApprovedUtc || RevokedUtc < ApprovedUtc || (ConsumedUtc is not null && RevokedUtc < ConsumedUtc))
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        return binding;
    }

    public void RequireUnused()
    {
        _ = Binding();
        if (RevokedUtc is not null || ConsumedJobId is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    /// <summary>Called only in the transaction creating the corresponding exact repair child/job.</summary>
    public void Consume(string jobId, string admissionSha256, DateTimeOffset now)
    {
        RequireUnused();
        _ = HexId.Require(jobId);
        _ = Sha256Hex.Parse(admissionSha256);
        if (now < ApprovedUtc)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        ConsumedJobId = jobId;
        AdmissionSha256 = admissionSha256;
        ConsumedUtc = now;
        Revision++;
    }

    public void RequireConsumed(string jobId, string admissionSha256)
    {
        _ = Binding();
        if (RevokedUtc is not null || ConsumedJobId != jobId || AdmissionSha256 != admissionSha256)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }

    public void Revoke(int expectedRevision, string? hash, string? confirmation, DateTimeOffset now)
    {
        _ = Binding();
        if (expectedRevision != Revision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (hash != BindingSha256 || confirmation != "REVOKE REPAIR " + hash)
        {
            throw new DomainException(ErrorCode.ApprovalMismatch);
        }

        if (RevokedUtc is not null)
        {
            return;
        }

        if (now < ApprovedUtc || now < ConsumedUtc)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        RevokedUtc = now;
        Revision++;
    }
}
