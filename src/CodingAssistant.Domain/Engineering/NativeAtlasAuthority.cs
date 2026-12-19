using System.Text.Json;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

/// <summary>Host-owned initial-generation binding. This is not itself a permission or a model message.</summary>
public sealed record NativeEngineerScope(ProjectId ProjectId, string RunId, JobId JobId, string WorkItemId,
    string Model, string ModelDigest, int PlanRevision, string PlanSha256, int SpecificationVersion,
    string SpecificationSha256, string ArchitectureSha256, string SourceSha256, string InvocationId)
{
    public required EngineerProtocolQualification Qualification { get; init; }

    public string ReferenceId => EngineeringRunState.ReferenceFor(RunId, WorkItemId);

    public void Validate()
    {
        Qualification.Validate();
        if (Qualification.Model != Model || Qualification.ModelDigest != ModelDigest ||
            !HexId.IsValid(ProjectId.Value) || !HexId.IsValid(RunId) || !HexId.IsValid(JobId.Value) ||
            !ImplementationOutline.IsTaskId(WorkItemId) || !HexId.IsValid(InvocationId) ||
            !ModelName.IsValidLocal(Model) || !Sha256Hex.IsValid(ModelDigest) ||
            PlanRevision < 1 || SpecificationVersion < 1 || !Sha256Hex.IsValid(PlanSha256) ||
            !Sha256Hex.IsValid(SpecificationSha256) || !Sha256Hex.IsValid(ArchitectureSha256) ||
            !Sha256Hex.IsValid(SourceSha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }
}

/// <summary>One call per completed native provider turn. LeaseId is also the stable host call ID.
/// Arguments are deliberately absent from durable authority receipts.</summary>
public sealed record NativeAtlasTurn(string LeaseId, int Round, int Ordinal, string Operation)
{
    public static bool IsOperation(string name) =>
        name is "atlas.find_symbols" or "atlas.get_relationships" or "atlas.source_excerpt";

    public void Validate()
    {
        if (!HexId.IsValid(LeaseId) || Round is < 1 or > 4 || Ordinal is < 1 or > 2 ||
            Ordinal > Round || !IsOperation(Operation))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    /// <summary>Exact safe native completion binding; compare this in the inference owner's query.
    /// Never contains the argument, result, answer or provider body.</summary>
    public string CompletionPayload(NativeEngineerScope scope)
    {
        scope.Validate();
        Validate();
        if (!scope.Qualification.NativeAtlas)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            scope.RunId,
            jobId = scope.JobId.Value,
            scope.WorkItemId,
            scope.InvocationId,
            Round,
            Ordinal,
            Operation,
            scope.PlanRevision,
            scope.PlanSha256,
            scope.SpecificationVersion,
            scope.SpecificationSha256,
            scope.ArchitectureSha256,
            scope.ModelDigest,
            scope.Qualification,
        });
    }

    internal string Receipt(NativeEngineerScope scope)
    {
        Validate();
        return FormattableString.Invariant($"{scope.WorkItemId}:{scope.InvocationId}:{Round}:{LeaseId}:{Ordinal}:{Operation}");
    }
}
