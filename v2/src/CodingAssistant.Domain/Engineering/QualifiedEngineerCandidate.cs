using System.Text.Json;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Engineering;

/// <summary>Exact validated source-only candidate receipt; no response text or proposed file content.</summary>
public sealed record QualifiedEngineerCandidate(NativeEngineerScope Scope, string LeaseId, int Round,
    string ResponseSha256, string ChangesSha256)
{
    public void Validate()
    {
        Scope.Validate();
        if (!HexId.IsValid(LeaseId) || Round is < 1 or > 5 || !Sha256Hex.IsValid(ResponseSha256) ||
            !Sha256Hex.IsValid(ChangesSha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }
    }

    public string CompletionPayload()
    {
        Validate();
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "QualifiedInitialEngineerCandidate",
            Scope.RunId,
            jobId = Scope.JobId.Value,
            Scope.WorkItemId,
            Scope.InvocationId,
            Round,
            Scope.PlanRevision,
            Scope.PlanSha256,
            Scope.SpecificationVersion,
            Scope.SpecificationSha256,
            Scope.ArchitectureSha256,
            Scope.ModelDigest,
            Scope.Qualification,
            ResponseSha256,
            ChangesSha256,
        });
    }
}
