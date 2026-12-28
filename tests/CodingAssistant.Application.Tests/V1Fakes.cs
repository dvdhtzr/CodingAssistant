using System.Collections.Concurrent;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Application.Tests;

internal sealed class FakeProjectStore : IProjectStore
{
    private readonly ConcurrentDictionary<ProjectId, Project> _projects = new();

    /// <summary>Simulates a concurrent create winning the unique request-ID race.</summary>
    public Project? RaceWinner { get; set; }

    public Task<Project?> FindAsync(ProjectId id, CancellationToken cancellation) =>
        Task.FromResult(_projects.GetValueOrDefault(id));

    public Task<Project?> FindByRequestAsync(string requestId, CancellationToken cancellation) =>
        Task.FromResult(_projects.Values.SingleOrDefault(p => p.RequestId == requestId));

    public Task<bool> TryAddAsync(Project project, CancellationToken cancellation)
    {
        if (RaceWinner is { } winner)
        {
            _projects[winner.Id] = winner;
            return Task.FromResult(false);
        }

        return Task.FromResult(_projects.TryAdd(project.Id, project));
    }

    public Task<Project> UpdateAsync(Project project, CancellationToken cancellation) =>
        Task.FromResult(project);

    public Task<IReadOnlyList<Project>> ListAsync(int limit, CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<Project>>([.. _projects.Values.OrderByDescending(p => p.CreatedUtc).Take(limit)]);

    public Task<bool> DeleteAsync(ProjectId id, CancellationToken cancellation) =>
        Task.FromResult(_projects.TryRemove(id, out _));

    public Task<bool> ResetAsync(ProjectId id, WorkflowResetScope scope, string requestId, DateTimeOffset now, CancellationToken cancellation) =>
        Task.FromResult(_projects.ContainsKey(id));

    public Project Add(Project project) => _projects[project.Id] = project;
}

internal sealed class FakeRoleModelStore : IRoleModelStore
{
    private readonly ConcurrentDictionary<(ProjectId, AgentRole), AgentRoleModel> _choices = new();

    public Task<IReadOnlyList<AgentRoleModel>> ListAsync(ProjectId projectId, CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<AgentRoleModel>>([.. _choices.Values.Where(c => c.ProjectId == projectId)]);

    public Task SetAsync(AgentRoleModel choice, CancellationToken cancellation)
    {
        _choices[(choice.ProjectId, choice.Role)] = choice;
        return Task.CompletedTask;
    }

    public Task ClearAsync(ProjectId projectId, AgentRole role, CancellationToken cancellation)
    {
        _choices.TryRemove((projectId, role), out _);
        return Task.CompletedTask;
    }
}

internal sealed class FakeCatalog(params string[] installed) : IModelCatalog
{
    public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<string>>(installed);

    public Task<string?> DigestAsync(string model, CancellationToken cancellation) => Task.FromResult<string?>(null);
}

internal sealed class FakeInheritance(string? interview, string? inherited) : IInheritedModelSource
{
    public Task<(string? Interview, string? Inherited)> GetAsync(ProjectId projectId, CancellationToken cancellation) =>
        Task.FromResult((interview, inherited));
}

internal sealed class FakeLeaseStore : IInferenceLeaseStore
{
    public ConcurrentDictionary<string, InferenceLeaseState> States { get; } = new();

    public ConcurrentQueue<ActivityEvent> Activity { get; } = new();

    public Task StartAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation)
    {
        States[lease.Id] = lease.State;
        Activity.Enqueue(activity);
        return Task.CompletedTask;
    }

    public Task<bool> FinishAsync(InferenceLease lease, ActivityEvent activity, CancellationToken cancellation)
    {
        if (States[lease.Id] != InferenceLeaseState.Active)
        {
            return Task.FromResult(false);
        }

        States[lease.Id] = lease.State;
        Activity.Enqueue(activity);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<InferenceLease>> ListAsync(ProjectId projectId, int limit, CancellationToken cancellation) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<InferenceLease>> InterruptActiveAsync(DateTimeOffset now, CancellationToken cancellation) =>
        throw new NotSupportedException();

    /// <summary>Simulates restart recovery interrupting a lease that is still in use.</summary>
    public void Interrupt(string leaseId) => States[leaseId] = InferenceLeaseState.Interrupted;
}

internal sealed class FakeActivityWriter : IActivityWriter
{
    public ConcurrentQueue<ActivityEvent> Activity { get; } = new();

    public Task AppendAsync(ActivityEvent activity, CancellationToken cancellation)
    {
        Activity.Enqueue(activity);
        return Task.CompletedTask;
    }
}
