using System.Text.Json;
using CodingAssistant.Domain;

namespace CodingAssistant.Domain.Planning;

/// <summary>
/// A Technical Lead reorganization proposal, parsed strictly. A model reply that is malformed, names an unknown
/// package or operation, or exceeds a bound is rejected as MODEL_OUTPUT_REJECTED and changes nothing. Applying a
/// valid proposal is still governed by <see cref="WorkPlanGraph.Reorganize"/>.
/// </summary>
public sealed record TechnicalLeadReorganization(int BaseRevision, IReadOnlyList<WorkPlanOperation> Operations, string Rationale)
{
    public const int MaxOperations = 8;
    public const int MaxRationaleLength = 1600;
    private const int MaxPaths = 8;
    private const int MaxPathLength = 260;
    private const int MaxIdLength = 48;

    public WorkPlanGraph Apply(WorkPlanGraph graph) => graph.Reorganize(Operations, BaseRevision);

    public static TechnicalLeadReorganization Parse(WorkPlanGraph graph, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw Rejected();
            }

            var baseRevision = Integer(root, "baseRevision", 0);
            var rationale = Text(root, "rationale", MaxRationaleLength);
            return new TechnicalLeadReorganization(baseRevision, ParseOperations(root, graph), rationale);
        }
        catch (JsonException)
        {
            throw Rejected();
        }
    }

    private static IReadOnlyList<WorkPlanOperation> ParseOperations(JsonElement root, WorkPlanGraph graph)
    {
        if (!root.TryGetProperty("operations", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            throw Rejected();
        }

        var items = array.EnumerateArray().ToArray();
        if (items.Length is < 1 or > MaxOperations)
        {
            throw Rejected();
        }

        return items.Select(item => Operation(item, graph)).ToArray();
    }

    private static WorkPlanOperation Operation(JsonElement element, WorkPlanGraph graph)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Rejected();
        }

        var kind = Text(element, "kind", 32);
        var packageId = KnownPackage(Text(element, "packageId", MaxIdLength), graph);
        return kind switch
        {
            "SetPriority" => new SetPriority(packageId, Integer(element, "priority", 0)),
            "AddOptionalDependency" => new AddOptionalDependency(packageId,
                KnownPackage(Text(element, "dependsOnId", MaxIdLength), graph)),
            "Suspend" => new Suspend(packageId),
            "NarrowScope" => new NarrowScope(packageId, Paths(element)),
            _ => throw Rejected(),
        };
    }

    private static IReadOnlyList<string> Paths(JsonElement element)
    {
        if (!element.TryGetProperty("paths", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            throw Rejected();
        }

        var paths = array.EnumerateArray().Select(path => path.ValueKind == JsonValueKind.String
            ? path.GetString()?.Trim() ?? ""
            : throw Rejected()).ToArray();
        if (paths.Length is < 1 or > MaxPaths || paths.Any(p => p.Length is 0 or > MaxPathLength))
        {
            throw Rejected();
        }

        return paths;
    }

    private static string KnownPackage(string id, WorkPlanGraph graph) =>
        graph.Packages.Any(p => p.Id == id) ? id : throw Rejected();

    private static int Integer(JsonElement element, string name, int minimum)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out var number) || number < minimum)
        {
            throw Rejected();
        }

        return number;
    }

    private static string Text(JsonElement element, string name, int maximum)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw Rejected();
        }

        var text = value.GetString()?.Trim() ?? "";
        return text.Length is 0 || text.Length > maximum ? throw Rejected() : text;
    }

    private static DomainException Rejected() => new(ErrorCode.ModelOutputRejected);
}
