using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Coordination;

public enum CoordinationIntentState
{
    Reserved,
    Succeeded,
    Failed,
    Interrupted,
    Cancelled,
}

/// <summary>Host-selected transition identity, not an owner approval. The predecessor and input
/// digests must be derived from authoritative persisted state inside the target transaction.</summary>
public sealed record CoordinationIntentBinding(
    int SchemaVersion, string ProjectId, string GrantId, int GrantRevision, string GrantSha256,
    CoordinationOperation Operation, string PredecessorSha256, string InputSha256, string JobId,
    AgentRole Role, string? Model, string? ModelDigest, string? SourceAdmissionSha256)
{
    public string Digest() => CanonicalJson.Hash(this).Value;

    public string RequestId() => Digest()[..HexId.Length];

    internal void Require(CoordinationGrantBinding grant)
    {
        _ = HexId.Require(JobId);
        _ = Sha256Hex.Parse(PredecessorSha256);
        _ = Sha256Hex.Parse(InputSha256);
        if (SchemaVersion != CoordinationGrantBinding.CurrentSchemaVersion ||
            ProjectId != grant.ProjectId || GrantId != grant.GrantId ||
            GrantRevision != grant.Revision || GrantSha256 != grant.Digest() ||
            !grant.Operations.Contains(Operation) || Role != CoordinationOperations.Role(Operation))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        if (CoordinationOperations.RequiresInference(Operation))
        {
            var pin = grant.Models.Single(m => m.Role == Role);
            if (Model != pin.Name || ModelDigest != pin.Digest)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }
        }
        else if (Model is not null || ModelDigest is not null)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        // Only a separately persisted explicit initial source admission can be bound.
        // The storage adapter must verify this receipt; a hash alone grants nothing.
        if (Operation == CoordinationOperation.AdmitInitialSource
            ? !Sha256Hex.IsValid(SourceAdmissionSha256)
            : SourceAdmissionSha256 is not null)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
    }
}

/// <summary>One reserved transition and its exact durable outcome. Storage must atomically
/// reserve the unique operation and target job; no second attempt or retry is authorized here.</summary>
public sealed class CoordinationIntent
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private CoordinationIntent()
    {
        Id = GrantId = JobId = BindingJson = BindingSha256 = PredecessorSha256 = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    public string GrantId { get; private set; }

    public string JobId { get; private set; }

    public CoordinationOperation Operation { get; private set; }

    public string PredecessorSha256 { get; private set; }

    public string BindingJson { get; private set; }

    public string BindingSha256 { get; private set; }

    public int RowVersion { get; private set; }

    public CoordinationIntentState State { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset? FinishedUtc { get; private set; }

    public string? ResultSha256 { get; private set; }

    public CoordinationStopReason? StopReason { get; private set; }

    public static CoordinationIntent Reserve(CoordinationGrant grant, CoordinationIntentBinding binding, DateTimeOffset now)
    {
        var approved = grant.RequireApproved(binding.GrantRevision, binding.GrantSha256, now);
        binding.Require(approved);
        return new CoordinationIntent
        {
            Id = binding.RequestId(),
            ProjectId = grant.ProjectId,
            GrantId = grant.Id,
            JobId = binding.JobId,
            Operation = binding.Operation,
            PredecessorSha256 = binding.PredecessorSha256,
            BindingJson = Encoding.UTF8.GetString(CanonicalJson.Serialize(binding)),
            BindingSha256 = binding.Digest(),
            RowVersion = 1,
            State = CoordinationIntentState.Reserved,
            CreatedUtc = now,
        };
    }

    public CoordinationIntentBinding Binding(CoordinationGrant grant)
    {
        CoordinationIntentBinding value;
        try
        {
            value = JsonSerializer.Deserialize<CoordinationIntentBinding>(BindingJson, Json)
                ?? throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }
        catch (JsonException)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        value.Require(grant.Binding());
        if (value.Digest() != BindingSha256 || value.RequestId() != Id ||
            value.ProjectId != ProjectId.Value || value.GrantId != GrantId || value.JobId != JobId ||
            value.Operation != Operation || value.PredecessorSha256 != PredecessorSha256 ||
            RowVersion < 1 || !Enum.IsDefined(State) ||
            (StopReason is { } reason && !Enum.IsDefined(reason)) ||
            grant.ApprovedUtc is not { } approved || CreatedUtc < approved || CreatedUtc >= grant.ExpiresUtc ||
            ((State == CoordinationIntentState.Reserved) != (FinishedUtc is null)) ||
            (FinishedUtc is { } finished && finished < CreatedUtc) ||
            (State == CoordinationIntentState.Succeeded && FinishedUtc >= grant.ExpiresUtc) ||
            (State == CoordinationIntentState.Succeeded ? !Sha256Hex.IsValid(ResultSha256) : ResultSha256 is not null) ||
            ((State is CoordinationIntentState.Reserved or CoordinationIntentState.Succeeded) != (StopReason is null)))
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return value;
    }

    public CoordinationIntentBinding RequireReserved(CoordinationGrant grant, string jobId, int attempt, DateTimeOffset now)
    {
        var value = Binding(grant);
        _ = grant.RequireApproved(value.GrantRevision, value.GrantSha256, now);
        if (State != CoordinationIntentState.Reserved || JobId != jobId || attempt != 1 || now < CreatedUtc)
        {
            throw new DomainException(ErrorCode.DelegationNotAuthorized);
        }

        return value;
    }

    public void Succeed(CoordinationGrant grant, string jobId, int attempt, string resultSha256, DateTimeOffset now)
    {
        _ = RequireReserved(grant, jobId, attempt, now);
        ResultSha256 = Sha256Hex.Parse(resultSha256).Value;
        State = CoordinationIntentState.Succeeded;
        FinishedUtc = now;
        RowVersion++;
    }

    public void Stop(CoordinationGrant grant, CoordinationIntentState terminal, CoordinationStopReason reason, DateTimeOffset now)
    {
        _ = Binding(grant);
        if (State != CoordinationIntentState.Reserved ||
            terminal is not (CoordinationIntentState.Failed or CoordinationIntentState.Interrupted or CoordinationIntentState.Cancelled) ||
            reason == CoordinationStopReason.Completed || !Enum.IsDefined(reason) || now < CreatedUtc)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        State = terminal;
        StopReason = reason;
        FinishedUtc = now;
        RowVersion++;
    }
}
