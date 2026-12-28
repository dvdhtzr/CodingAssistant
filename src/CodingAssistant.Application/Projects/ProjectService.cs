using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Application.Projects;

public sealed record CreateProjectRequest(string? RequestId, string? Title, string? Objective);
public sealed record SetProjectLanguageTargetRequest(int ExpectedRevision, ProjectLanguageTarget Target);
public sealed record SetProjectFrameworkTargetRequest(int ExpectedRevision, ProjectFrameworkTarget Target);
public sealed record ResetWorkflowRequest(string? RequestId, string? Scope, string? Confirmation);
public enum WorkflowResetScope { Quality, Engineering, Plan, Architecture, Discovery, All }

/// <summary>Owner of the <c>projects</c> table.</summary>
public interface IProjectStore
{
    Task<Project?> FindAsync(ProjectId id, CancellationToken cancellation);

    Task<Project?> FindByRequestAsync(string requestId, CancellationToken cancellation);

    /// <summary>Adds the project; returns false if another create with the same request ID won.</summary>
    Task<bool> TryAddAsync(Project project, CancellationToken cancellation);
    Task<Project> UpdateAsync(Project project, CancellationToken cancellation);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<Project>> ListAsync(int limit, CancellationToken cancellation);

    /// <summary>
    /// Deletes the project and, by cascade, every row that belongs to it. Throws Busy while any of its
    /// jobs is unfinished; the check and the delete are one transaction.
    /// </summary>
    Task<bool> DeleteAsync(ProjectId id, CancellationToken cancellation);

    /// <summary>
    /// Deletes the records of the scope's stage and every later one, in one transaction. Throws Busy while a job
    /// or model call is unfinished. Repeating a completed request does nothing; the same ID with another scope conflicts.
    /// </summary>
    Task<bool> ResetAsync(ProjectId id, WorkflowResetScope scope, string requestId, DateTimeOffset now, CancellationToken cancellation);
}

/// <summary>Project use cases (v1 TaskStore create/list/get/delete).</summary>
public sealed class ProjectService(IProjectStore projects, TimeProvider clock)
{
    public const int DefaultListLimit = 50;
    public const int MaxListLimit = 100;

    /// <summary>
    /// Creates a project, or returns the existing one when the same request ID is retried with
    /// the same content. A retry with different content is an idempotency conflict.
    /// </summary>
    public async Task<Project> CreateAsync(CreateProjectRequest request, CancellationToken cancellation)
    {
        var requestId = HexId.Require(request.RequestId);
        var existing = await projects.FindByRequestAsync(requestId, cancellation);
        if (existing is null)
        {
            var created = Project.Create(requestId, request.Title, request.Objective, clock.GetUtcNow());
            if (await projects.TryAddAsync(created, cancellation))
            {
                return created;
            }

            existing = await projects.FindByRequestAsync(requestId, cancellation)
                ?? throw new DomainException(ErrorCode.IdempotencyConflict);
        }

        return existing.Matches(request.Title, request.Objective)
            ? existing
            : throw new DomainException(ErrorCode.IdempotencyConflict);
    }

    /// <summary>The project a create request already made, or null.</summary>
    public Task<Project?> FindByRequestAsync(string requestId, CancellationToken cancellation) =>
        projects.FindByRequestAsync(HexId.Require(requestId), cancellation);

    public async Task<Project> GetAsync(ProjectId id, CancellationToken cancellation) =>
        await projects.FindAsync(id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);

    public async Task<Project> SetLanguageTargetAsync(ProjectId id, SetProjectLanguageTargetRequest request,
        CancellationToken cancellation)
    {
        var project = await projects.FindAsync(id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        project.SetLanguageTarget(request.Target, request.ExpectedRevision);
        return await projects.UpdateAsync(project, cancellation);
    }

    public async Task<Project> SetFrameworkTargetAsync(ProjectId id, SetProjectFrameworkTargetRequest request,
        CancellationToken cancellation)
    {
        var project = await projects.FindAsync(id, cancellation) ?? throw new DomainException(ErrorCode.NotFound);
        project.SetFrameworkTarget(request.Target, request.ExpectedRevision);
        return await projects.UpdateAsync(project, cancellation);
    }

    public Task<IReadOnlyList<Project>> ListAsync(int? limit, CancellationToken cancellation)
    {
        var bounded = limit ?? DefaultListLimit;
        if (bounded is < 1 or > MaxListLimit)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return projects.ListAsync(bounded, cancellation);
    }

    /// <summary>Refuses while any of the project's jobs is unfinished; cancel them first.</summary>
    public async Task DeleteAsync(ProjectId id, CancellationToken cancellation)
    {
        if (!await projects.DeleteAsync(id, cancellation))
        {
            throw new DomainException(ErrorCode.NotFound);
        }
    }

    public async Task ResetAsync(ProjectId id, ResetWorkflowRequest request, CancellationToken cancellation)
    {
        var requestId = HexId.Require(request.RequestId);
        var scopeText = request.Scope?.Trim().ToLowerInvariant();
        if (!Enum.TryParse<WorkflowResetScope>(scopeText, true, out var scope) ||
            scopeText is not ("quality" or "engineering" or "plan" or "architecture" or "discovery" or "all"))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (!string.Equals(
                request.Confirmation,
                "RESET " + scopeText!.ToUpperInvariant() + " " + id.Value,
                StringComparison.Ordinal))
        {
            throw new DomainException(ErrorCode.ResetConfirmationRequired);
        }

        if (!await projects.ResetAsync(id, scope, requestId, clock.GetUtcNow(), cancellation))
        {
            throw new DomainException(ErrorCode.NotFound);
        }
    }
}
