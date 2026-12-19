namespace CodingAssistant.Domain.Planning;

/// <summary>
/// One Technical Lead change to the operational work plan. There is deliberately no operation that removes a
/// mandatory dependency or widens a scope, so such a change cannot be expressed.
/// </summary>
public abstract record WorkPlanOperation(string PackageId);

public sealed record SetPriority(string PackageId, int Priority) : WorkPlanOperation(PackageId);

public sealed record AddOptionalDependency(string PackageId, string DependsOnId) : WorkPlanOperation(PackageId);

public sealed record Suspend(string PackageId) : WorkPlanOperation(PackageId);

public sealed record NarrowScope(string PackageId, IReadOnlyList<string> Paths) : WorkPlanOperation(PackageId);
