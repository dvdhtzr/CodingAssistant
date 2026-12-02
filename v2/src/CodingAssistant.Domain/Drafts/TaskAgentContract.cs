using System.Text;
using System.Text.Json;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Domain.Drafts;

public sealed record TaskAgentContractPreview(string ContractSha256, JsonElement Contract, bool ExecutionEnabled);

/// <summary>The exact legacy M1 task wire contract. Preview confers no execution authority.</summary>
public static class TaskAgentContract
{
    public const string Schema = "codingassistant-task-contract-v1";

    // The historical M1.12 qualification envelope, not a model selection or fallback.
    public const string QualifiedModel = "qwen3.5:4b";

    public const int MaxBytes = 24576;

    public static TaskAgentContractPreview Preview(Project project, ProjectDraftState? draft)
    {
        var spec = draft?.Planning.Specification;
        if (spec is null || spec.Status != SpecificationStatus.Approved || draft is null ||
            draft.Draft.Status != ProjectDraftStatus.Generated || draft.Draft.ProjectId != project.Id ||
            draft.Draft.SpecificationVersion != spec.Version || draft.Draft.SpecificationSha256 != spec.Sha256 ||
            draft.Files.Count is < 1 or > DraftRules.MaxFiles)
        {
            throw new DomainException(ErrorCode.SpecificationConflict);
        }

        if (spec.Model != QualifiedModel || draft.Draft.Model != QualifiedModel)
        {
            throw new DomainException(ErrorCode.ModelNotQualified);
        }

        var files = draft.Files.Select(file => SourceRules.SafePath(file.Path)).OrderBy(path => path, StringComparer.Ordinal).ToArray();
        if (files.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length)
        {
            throw new DomainException(ErrorCode.InvalidProjectPlan);
        }

        // This is an external protocol digest, not an internal canonical-JSON binding:
        // preserve v1 property order and hash the exact bytes sent to the M1 pilot.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = Schema,
            taskId = project.Id.Value,
            specificationVersion = spec.Version,
            approvedSpecificationSha256 = spec.Sha256,
            specificationSha256 = Sha256Hex.Of(spec.Content).Value,
            objective = project.Objective,
            specification = spec.Content,
            model = spec.Model,
            files,
        });
        if (bytes.Length > MaxBytes)
        {
            throw new DomainException(ErrorCode.ProjectSizeLimit);
        }

        using var document = JsonDocument.Parse(bytes);
        return new TaskAgentContractPreview(Sha256Hex.Of(bytes).Value, document.RootElement.Clone(), false);
    }

    public static byte[] Export(TaskAgentContractPreview preview)
    {
        var bytes = Encoding.UTF8.GetBytes(preview.Contract.GetRawText());
        if (preview.ExecutionEnabled || bytes.Length > MaxBytes || Sha256Hex.Of(bytes).Value != preview.ContractSha256)
        {
            throw new DomainException(ErrorCode.InvalidExecutionPlan);
        }

        return bytes;
    }

    public static void RequireProfile(TaskAgentContractPreview preview, ProjectId projectId)
    {
        if (preview.Contract.ValueKind != JsonValueKind.Object)
        {
            throw new DomainException(ErrorCode.InvalidExecutionPlan);
        }

        _ = Export(preview);
        var contract = preview.Contract;
        if (contract.GetProperty("schema").GetString() != Schema || contract.GetProperty("taskId").GetString() != projectId.Value ||
            contract.GetProperty("model").GetString() != QualifiedModel)
        {
            throw new DomainException(ErrorCode.InvalidExecutionPlan);
        }

        var files = contract.GetProperty("files").EnumerateArray().Select(file => SourceRules.SafePath(file.GetString())).ToArray();
        if (files.Length is < 1 or > DraftRules.MaxFiles ||
            files.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length ||
            !files.Any(path => path.EndsWith(".csproj", StringComparison.Ordinal)) ||
            files.Any(path => !(path.EndsWith(".csproj", StringComparison.Ordinal) || path.EndsWith(".cs", StringComparison.Ordinal))))
        {
            throw new DomainException(ErrorCode.TaskProfileUnsupported);
        }
    }
}
