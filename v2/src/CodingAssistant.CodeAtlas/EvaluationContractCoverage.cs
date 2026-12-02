using System.Text.Json;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.CodeAtlas;

/// <summary>
/// The only currently known evaluator contract. Structural coverage is necessary, never semantic approval.
/// </summary>
internal static class EvaluationContractCoverage
{
    internal const string ContractId = "calculation-journal-v1";
    internal static IReadOnlyList<string> Cases { get; } = Array.AsReadOnly(new[]
    {
        "mouse_2_plus_3_equals_5", "keyboard_12_5_divided_by_2", "decimal_0_1_plus_0_2",
        "backspace_and_divide_by_zero", "back_and_history_recall", "history_survives_page_reload",
        "history_survives_browser_restart",
    });

    internal static string ValidateContract(EvaluationPlanningInput input, JsonElement contract)
    {
        if (!Exact(contract, "contractId", "planSha256", "specificationSha256", "architectureSha256", "mappings") ||
            contract.GetRawText().Length > 160000 || !IsString(contract, "contractId", ContractId) ||
            !IsString(contract, "planSha256", input.Scope.PlanSha256) ||
            !IsString(contract, "specificationSha256", input.Scope.SpecificationSha256) ||
            !IsString(contract, "architectureSha256", input.Scope.ArchitectureSha256))
        {
            throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
        }

        return ValidateMappings(input, contract.GetProperty("mappings"));
    }

    internal static string ValidateMappings(EvaluationPlanningInput input, JsonElement mappings)
    {
        if (mappings.ValueKind != JsonValueKind.Array || mappings.GetArrayLength() != input.Criteria.Count)
        {
            throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
        }

        var expected = input.Criteria.ToDictionary(c => c.Id, c => c.Text, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var covered = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<Mapping>();
        foreach (var item in mappings.EnumerateArray())
        {
            if (!Exact(item, "criterionId", "criterionText", "cases") ||
                item.GetProperty("criterionId").ValueKind != JsonValueKind.String ||
                item.GetProperty("criterionText").ValueKind != JsonValueKind.String)
            {
                throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
            }

            var id = item.GetProperty("criterionId").GetString()!;
            var text = item.GetProperty("criterionText").GetString()!;
            var cases = item.GetProperty("cases");
            if (!expected.TryGetValue(id, out var expectedText) || text != expectedText || !seen.Add(id) ||
                cases.ValueKind != JsonValueKind.Array || cases.GetArrayLength() < 1 || cases.GetArrayLength() > Cases.Count ||
                cases.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String))
            {
                throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
            }

            var ids = cases.EnumerateArray().Select(c => c.GetString()!).ToArray();
            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length ||
                ids.Any(c => !Cases.Contains(c, StringComparer.Ordinal)))
            {
                throw new DomainException(ErrorCode.EvaluationContractCoverageInvalid);
            }

            covered.UnionWith(ids);
            normalized.Add(new Mapping(id, text, ids.OrderBy(c => c, StringComparer.Ordinal).ToArray()));
        }

        if (!covered.SetEquals(Cases))
        {
            throw new DomainException(ErrorCode.EvaluationMandatoryCaseMissing);
        }

        return CanonicalJson.Hash(normalized.OrderBy(m => m.CriterionId, StringComparer.Ordinal).ToArray()).Value;
    }

    internal static bool Exact(JsonElement value, params string[] names) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == names.Length &&
        value.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(names);

    internal static bool IsString(JsonElement value, string key, string? expected) =>
        value.TryGetProperty(key, out var property) && property.ValueKind == JsonValueKind.String &&
        property.GetString() == expected;

    private sealed record Mapping(string CriterionId, string CriterionText, string[] Cases);
}
