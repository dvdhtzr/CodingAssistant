using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.Domain.Planning;

/// <summary>One package of the operational graph. Mandatory dependencies come from the approved plan and never change.</summary>
public sealed record WorkPlanPackage(string Id, int Priority, IReadOnlyList<string> MandatoryDependencies,
    IReadOnlyList<string> OptionalDependencies, IReadOnlyList<string>? Scope, bool Suspended, bool Completed)
{
    public IEnumerable<string> Dependencies => MandatoryDependencies.Concat(OptionalDependencies);
}

/// <summary>
/// The revisioned operational work graph (AET-5 semantics). The approved <see cref="ImplementationOutline"/> is never
/// changed. A reorganization is validated in full and then appended as one new revision, or refused with no change.
/// </summary>
public sealed class WorkPlanGraph
{
    /// <summary>The approved outline bound: at most seven dependencies per package, mandatory and optional together.</summary>
    public const int MaxDependenciesPerPackage = 7;

    private readonly WorkPlanPackage[] _packages;

    private WorkPlanGraph(int revision, IReadOnlyList<WorkPlanPackage> packages)
    {
        Revision = revision;
        _packages = [.. packages];
    }

    public int Revision { get; }

    public IReadOnlyList<WorkPlanPackage> Packages => _packages;

    public static WorkPlanGraph Initial(ImplementationOutline approved) =>
        new(0, [.. approved.Tasks.Select((task, index) =>
            new WorkPlanPackage(task.Id, index, task.DependsOn, [], null, false, false))]);

    /// <summary>Rebuilds a stored revision. The packages are trusted only because they were appended through <see cref="Reorganize"/>.</summary>
    public static WorkPlanGraph Restore(int revision, IReadOnlyList<WorkPlanPackage> packages) => new(revision, packages);

    public WorkPlanPackage Package(string id) =>
        _packages.SingleOrDefault(p => p.Id == id) ?? throw new DomainException(ErrorCode.NotFound);

    public WorkPlanGraph MarkCompleted(string packageId)
    {
        var package = Package(packageId);
        if (package.Completed)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        return Replace(revision: Revision + 1, [.. _packages.Select(p => p.Id == packageId ? p with { Completed = true } : p)]);
    }

    public WorkPlanGraph Reorganize(IReadOnlyList<WorkPlanOperation> operations, int baseRevision)
    {
        if (baseRevision != Revision)
        {
            throw new DomainException(ErrorCode.StaleRevision);
        }

        if (operations.Count == 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var working = _packages.ToList();
        foreach (var operation in operations)
        {
            Apply(working, operation);
        }

        return Replace(Revision + 1, working);
    }

    private static void Apply(List<WorkPlanPackage> packages, WorkPlanOperation operation)
    {
        var index = packages.FindIndex(p => p.Id == operation.PackageId);
        if (index < 0)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var package = packages[index];
        if (package.Completed)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        packages[index] = operation switch
        {
            SetPriority priority when priority.Priority >= 0 => package with { Priority = priority.Priority },
            AddOptionalDependency dependency => AddDependency(packages, package, dependency.DependsOnId),
            Suspend => package with { Suspended = true },
            NarrowScope scope => Narrow(package, scope.Paths),
            _ => throw new DomainException(ErrorCode.InvalidInput),
        };
    }

    private static WorkPlanPackage AddDependency(List<WorkPlanPackage> packages, WorkPlanPackage package, string dependsOnId)
    {
        if (package.Dependencies.Count() >= MaxDependenciesPerPackage)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (dependsOnId == package.Id || package.Dependencies.Contains(dependsOnId, StringComparer.Ordinal) ||
            packages.All(p => p.Id != dependsOnId))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        // Adding package -> dependency closes a cycle exactly when the dependency already reaches the package.
        if (Reaches(dependsOnId, package.Id, packages))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return package with { OptionalDependencies = [.. package.OptionalDependencies, dependsOnId] };
    }

    private static WorkPlanPackage Narrow(WorkPlanPackage package, IReadOnlyList<string> paths)
    {
        var distinct = paths.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length == 0 || distinct.Any(p => !SourceRules.IsSafePath(p)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        // A scope can only shrink: the new paths must lie inside the current scope when one exists.
        if (package.Scope is { } current && distinct.Any(path => !current.Contains(path, StringComparer.Ordinal)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return package with { Scope = distinct };
    }

    private static bool Reaches(string from, string target, IReadOnlyList<WorkPlanPackage> packages)
    {
        var pending = new Stack<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        pending.Push(from);
        while (pending.Count > 0)
        {
            var id = pending.Pop();
            if (id == target)
            {
                return true;
            }

            if (!seen.Add(id))
            {
                continue;
            }

            foreach (var dependency in packages.Single(p => p.Id == id).Dependencies)
            {
                pending.Push(dependency);
            }
        }

        return false;
    }

    private WorkPlanGraph Replace(int revision, IReadOnlyList<WorkPlanPackage> packages) => new(revision, packages);
}
