using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Application.Execution;

/// <summary>
/// Immutable transport inputs captured by the trusted evaluation inspector in a database read transaction.
/// These are not an HTTP DTO, a launch descriptor or proof of host qualification. Raw strings preserve
/// equality across recaptures; the legacy bridge receives only the fixed wire request.
/// </summary>
public sealed record NativeTransportSnapshot(NativeEvaluationIdentity Identity, string ProposalId,
    string AuthorizationSha256, string ScopeJson, string CriteriaJson, string ContractJson, string QualificationJson,
    string ArchiveBase64, int AssetCount)
{
    public bool ExecutionEnabled => false;
}
