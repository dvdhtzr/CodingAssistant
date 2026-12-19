using System.Collections.Concurrent;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Skills;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Skills;

namespace CodingAssistant.Application.Tests;

internal sealed class FakeSkillStore : ISkillStore
{
    private readonly List<SkillReviewEvent> _reviews = [];
    private readonly List<SkillUse> _uses = [];

    public Task<IReadOnlyList<SkillReviewEvent>> ReviewsAsync(ProjectId projectId, CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<SkillReviewEvent>>([.. _reviews.Where(r => r.ProjectId == projectId)]);

    public Task<bool> TryAddReviewAsync(SkillReviewEvent review, CancellationToken cancellation)
    {
        if (_reviews.Any(r => r.ProjectId == review.ProjectId && r.SkillName == review.SkillName && r.Revision == review.Revision))
        {
            return Task.FromResult(false);
        }

        _reviews.Add(review);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<SkillUse>> UsesAsync(ProjectId projectId, CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<SkillUse>>([.. _uses.Where(u => u.ProjectId == projectId)]);

    public Task<bool> TryAdmitAsync(SkillUse use, CancellationToken cancellation)
    {
        if (_uses.Any(u => u.ProjectId == use.ProjectId && u.RequestId == use.RequestId))
        {
            return Task.FromResult(false);
        }

        _uses.Add(use);
        return Task.FromResult(true);
    }

    public Task FinishAsync(SkillUse use, CancellationToken cancellation) => Task.CompletedTask;
}

/// <summary>In-memory interview store. <see cref="OnLoad"/> lets a test change state between calls.</summary>
internal sealed class FakeInterviewStore : IInterviewStore
{
    private readonly ConcurrentDictionary<ProjectId, List<object>> _rows = new();

    public ConcurrentQueue<ActivityEvent> Activity { get; } = new();

    public Action? BeforeUpdate { get; set; }

    public Task<Interview> LoadAsync(ProjectId projectId, CancellationToken cancellation) =>
        Task.FromResult(Build(projectId));

    public Task<T> UpdateAsync<T>(ProjectId projectId, Func<Interview, (T Result, IReadOnlyList<ActivityEvent> Activity)> change,
        CancellationToken cancellation)
    {
        BeforeUpdate?.Invoke();
        var interview = Build(projectId);
        var (result, activity) = change(interview);
        _rows.GetOrAdd(projectId, _ => []).AddRange(interview.Added);
        foreach (var item in activity)
        {
            Activity.Enqueue(item);
        }

        return Task.FromResult(result);
    }

    private Interview Build(ProjectId projectId)
    {
        var rows = _rows.GetOrAdd(projectId, _ => []);
        return new Interview(projectId, rows.OfType<InterviewSession>().SingleOrDefault(), rows.OfType<InterviewMessage>(),
            rows.OfType<Specification>());
    }
}

/// <summary>A Product Owner that returns scripted answers and records what it was asked.</summary>
internal sealed class ScriptedProductOwner : IProductOwner
{
    public ConcurrentQueue<ProductOwnerRequest> Requests { get; } = new();

    public Func<ProductOwnerRequest, InterviewReply> Reply { get; set; } =
        request => new InterviewReply($"Question number {request.Transcript.Count + 1} about the product?", false);

    public string Draft { get; set; } = "# Product specification\n" + new string('x', 300);

    public Exception? Failure { get; set; }

    public Task<InterviewReply> AskAsync(ProductOwnerRequest request, CancellationToken cancellation)
    {
        Requests.Enqueue(request);
        return Failure is null ? Task.FromResult(Reply(request)) : Task.FromException<InterviewReply>(Failure);
    }

    public Task<string> DraftSpecificationAsync(ProductOwnerRequest request, CancellationToken cancellation)
    {
        Requests.Enqueue(request);
        return Failure is null ? Task.FromResult(Draft) : Task.FromException<string>(Failure);
    }
}
