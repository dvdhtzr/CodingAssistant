using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Collaboration;

/// <summary>One grounded classified concern, bound to its original proposal and inherited work package.</summary>
public sealed record LineageWorkConcern(LineageConcern Concern, string ProposalId, string WorkItemId);

/// <summary>One serial work package. Other concerns remain outstanding; no write authority is implied.</summary>
public sealed record LineageWorkSelection(string ProposalId, string WorkItemId, IReadOnlyList<string> Paths,
    IReadOnlyList<LineageConcern> AdditionalConcerns)
{
    public static LineageWorkSelection? Select(LineageRepairScope scope, IReadOnlyList<LineageConcern> open,
        IReadOnlyList<LineageWorkConcern> fresh, IReadOnlyList<string> candidatePaths)
    {
        if (open.Count == 0 || fresh.Count == 0 || fresh.Select(f => f.Concern.Id).Distinct(StringComparer.Ordinal).Count() != fresh.Count ||
            fresh.Any(f => !Sha256Hex.IsValid(f.Concern.Id) || !HexId.IsValid(f.ProposalId) ||
                string.IsNullOrWhiteSpace(f.WorkItemId) || !scope.Root.AllowedPaths.Contains(f.Concern.Path, StringComparer.Ordinal)) ||
            open.Any(c => !fresh.Any(f => f.Concern == c)) ||
            !fresh.Select(f => f.Concern.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .SequenceEqual(candidatePaths.Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            return null;
        }

        var additional = fresh.Select(f => f.Concern).Except(open).OrderBy(c => c.Id, StringComparer.Ordinal).ToArray();
        if (additional.Length > 0 && !scope.AllowInScopeAdditionalConcerns)
        {
            return null;
        }

        // Never spend an admission on a newly discovered path alone. First address a still-open concern,
        // then carry all independently classified new concerns into the next recheck's outstanding set.
        var selected = fresh.GroupBy(f => (f.ProposalId, f.WorkItemId))
            .Select(g => new
            {
                g.Key,
                Existing = g.Count(f => open.Contains(f.Concern)),
                Paths = g.Where(f => open.Any(c => c.Path == f.Concern.Path))
                    .Select(f => f.Concern.Path).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
            })
            .Where(g => g.Existing > 0 && g.Paths.Length > 0)
            .OrderByDescending(g => g.Existing).ThenBy(g => g.Key.WorkItemId, StringComparer.Ordinal)
            .ThenBy(g => g.Key.ProposalId, StringComparer.Ordinal).FirstOrDefault();
        return selected is null ? null : new(selected.Key.ProposalId, selected.Key.WorkItemId, selected.Paths, additional);
    }
}
