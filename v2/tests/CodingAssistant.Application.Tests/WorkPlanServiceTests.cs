using System.Reflection;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Application.Tests;

public sealed class WorkPlanServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private const string SourceSha = "source-sha-1";
    private const string TechnicalLeadModel = "qwen3-coder:30b";

    private static DelegationPolicy Approve(DelegationState state, params string[] operations)
    {
        var policy = state.Propose(0, state.Planning.LatestPlan!.PlanSha256, operations, Now);
        return state.Approve(policy.Revision, policy.PolicySha256, "APPROVE " + policy.PolicySha256, Now);
    }

    private static DelegationState WithScheduleWork()
    {
        var state = new DelegationState(PlanningScenario.WithApprovedPlan(Now), []);
        Approve(state, "ScheduleWork", "SendMessage");
        return state;
    }

    private static string FirstPackageId(WorkPlanGraph graph) => graph.Packages[0].Id;

    private static string SetPriorityReply(string packageId, int baseRevision = 0) =>
        "{\"baseRevision\":" + baseRevision + ",\"rationale\":\"Run this package first.\",\"operations\":[" +
        "{\"kind\":\"SetPriority\",\"packageId\":\"" + packageId + "\",\"priority\":1}]}";

    private static (WorkPlanService Service, FakeWorkPlanStore Store, List<ActivityEvent> Activity, RecordingNotifier Notifier)
        Build(DelegationState delegations, string? planSha = null, string? sourceSha = null, FakeReorganizer? reorganizer = null)
    {
        var plan = delegations.Planning.LatestPlan!;
        var graph = WorkPlanGraph.Initial(plan.Outline);
        var store = new FakeWorkPlanStore(new WorkPlanSnapshot(graph, plan.PlanSha256, SourceSha, delegations));
        var activity = new RecordingActivityWriter();
        var notifier = new RecordingNotifier();
        var service = new WorkPlanService(store, reorganizer ?? new FakeReorganizer(_ => ""), activity, notifier, TimeProvider.System);
        return (service, store, activity.Events, notifier);
    }

    private static ReorganizeWorkPlanRequest Request(DelegationPolicy policy, string reply, string? sourceSha = null,
        string? planSha = null) =>
        new(reply, policy.Revision, policy.PolicySha256, sourceSha ?? SourceSha, planSha ?? policy.PlanSha256);

    [Fact]
    public async Task Authorized_reorganization_appends_one_revision_and_emits_one_work_plan_revised_event()
    {
        var delegations = WithScheduleWork();
        var policy = delegations.Latest!;
        var (service, store, activity, notifier) = Build(delegations);
        var id = FirstPackageId(store.Snapshot.Graph);

        var graph = await service.ReorganizeAsync(delegations.ProjectId, Request(policy, SetPriorityReply(id)),
            CancellationToken.None);

        Assert.Equal(1, graph.Revision);
        Assert.Equal([graph], store.Appended);
        Assert.Equal(["WorkPlanRevised"], activity.Select(e => e.Kind));
        Assert.Single(notifier.Notified);
    }

    private sealed class FakeReorganizer(Func<WorkPlanGraph, string> reply) : ITechnicalLeadReorganizer
    {
        public List<TechnicalLeadReorganizationRequest> Requests { get; } = [];

        public Task<string> ProposeAsync(TechnicalLeadReorganizationRequest request, CancellationToken cancellation)
        {
            Requests.Add(request);
            return Task.FromResult(reply(request.Graph));
        }
    }

    [Fact]
    public async Task Proposal_without_a_schedule_work_delegation_never_reaches_the_model()
    {
        var delegations = new DelegationState(PlanningScenario.WithApprovedPlan(Now), []);
        var policy = Approve(delegations, "SendMessage");
        var reorganizer = new FakeReorganizer(_ => SetPriorityReply("notes-page"));
        var (service, store, activity, notifier) = Build(delegations, reorganizer: reorganizer);

        await Assert.ThrowsAsync<DomainException>(() => service.ProposeAndApplyAsync(delegations.ProjectId,
            new ProposeWorkPlanRequest(TechnicalLeadModel, policy.Revision, policy.PolicySha256, SourceSha, policy.PlanSha256),
            CancellationToken.None));

        Assert.Empty(reorganizer.Requests);
        Assert.Empty(store.Appended);
        Assert.Empty(activity);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public async Task Proposal_is_applied_as_one_revision_through_the_same_gates()
    {
        var delegations = WithScheduleWork();
        var policy = delegations.Latest!;
        var reorganizer = new FakeReorganizer(graph => SetPriorityReply(FirstPackageId(graph)));
        var (service, store, activity, notifier) = Build(delegations, reorganizer: reorganizer);

        var graph = await service.ProposeAndApplyAsync(delegations.ProjectId,
            new ProposeWorkPlanRequest(TechnicalLeadModel, policy.Revision, policy.PolicySha256, SourceSha, policy.PlanSha256),
            CancellationToken.None);

        Assert.Equal(1, graph.Revision);
        Assert.Single(reorganizer.Requests);
        Assert.Equal([graph], store.Appended);
        Assert.Equal(["WorkPlanRevised"], activity.Select(e => e.Kind));
    }

    [Fact]
    public async Task Applied_proposal_is_recorded_as_the_technical_leads_proposal_with_its_model()
    {
        var delegations = WithScheduleWork();
        var policy = delegations.Latest!;
        var reorganizer = new FakeReorganizer(graph => SetPriorityReply(FirstPackageId(graph)));
        var (service, _, activity, _) = Build(delegations, reorganizer: reorganizer);

        await service.ProposeAndApplyAsync(delegations.ProjectId,
            new ProposeWorkPlanRequest(TechnicalLeadModel, policy.Revision, policy.PolicySha256, SourceSha, policy.PlanSha256),
            CancellationToken.None);

        var revised = Assert.Single(activity);
        Assert.Equal(ActivityActor.TechnicalLead, revised.Actor);
        Assert.Equal(ActivityOrigin.AgentProposal, revised.Origin);
        Assert.Equal(TechnicalLeadModel, revised.Model);
        Assert.Equal(policy.PlanSha256, revised.ReferenceId);
    }

    [Fact]
    public void Only_the_proposal_path_is_public_so_no_caller_can_supply_a_technical_lead_reply()
    {
        var reorganize = typeof(WorkPlanService).GetMethod(nameof(WorkPlanService.ReorganizeAsync),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

        Assert.False(reorganize.IsPublic);
        Assert.False(typeof(ReorganizeWorkPlanRequest).IsPublic);
    }

    [Fact]
    public async Task Reorganization_without_any_schedule_work_delegation_is_refused_and_writes_nothing()
    {
        var delegations = new DelegationState(PlanningScenario.WithApprovedPlan(Now), []);
        var policy = Approve(delegations, "SendMessage");
        var (service, store, activity, notifier) = Build(delegations);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.ReorganizeAsync(delegations.ProjectId,
            Request(policy, SetPriorityReply(FirstPackageId(store.Snapshot.Graph))), CancellationToken.None));

        Assert.Equal(ErrorCode.DelegationNotAuthorized.Code, error.Message);
        Assert.Empty(store.Appended);
        Assert.Empty(activity);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public async Task Revoked_schedule_work_delegation_is_refused_and_writes_nothing()
    {
        var delegations = WithScheduleWork();
        var policy = delegations.Latest!;
        delegations.Revoke(policy.Revision, policy.PolicySha256, "REVOKE " + policy.PolicySha256);
        var (service, store, activity, notifier) = Build(delegations);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.ReorganizeAsync(delegations.ProjectId,
            Request(policy, SetPriorityReply(FirstPackageId(store.Snapshot.Graph))), CancellationToken.None));

        Assert.Equal(ErrorCode.DelegationNotAuthorized.Code, error.Message);
        Assert.Empty(store.Appended);
        Assert.Empty(activity);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public async Task Stale_base_revision_is_refused_and_writes_nothing()
    {
        var delegations = WithScheduleWork();
        var policy = delegations.Latest!;
        var (service, store, activity, notifier) = Build(delegations);
        var id = FirstPackageId(store.Snapshot.Graph);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.ReorganizeAsync(delegations.ProjectId,
            Request(policy, SetPriorityReply(id, baseRevision: 7)), CancellationToken.None));

        Assert.Equal(ErrorCode.StaleRevision.Code, error.Message);
        Assert.Empty(store.Appended);
        Assert.Empty(activity);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public async Task Source_that_changed_since_the_binding_is_refused_and_writes_nothing()
    {
        var delegations = WithScheduleWork();
        var policy = delegations.Latest!;
        var (service, store, activity, notifier) = Build(delegations);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.ReorganizeAsync(delegations.ProjectId,
            Request(policy, SetPriorityReply(FirstPackageId(store.Snapshot.Graph)), sourceSha: "source-sha-changed"),
            CancellationToken.None));

        Assert.Equal(ErrorCode.SourceChanged.Code, error.Message);
        Assert.Empty(store.Appended);
        Assert.Empty(activity);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public async Task Plan_that_changed_since_the_delegation_is_refused_and_writes_nothing()
    {
        var delegations = WithScheduleWork();
        var policy = delegations.Latest!;
        var (service, store, activity, notifier) = Build(delegations);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.ReorganizeAsync(delegations.ProjectId,
            Request(policy, SetPriorityReply(FirstPackageId(store.Snapshot.Graph)), planSha: "plan-sha-changed"),
            CancellationToken.None));

        Assert.Equal(ErrorCode.StaleDelegationPolicy.Code, error.Message);
        Assert.Empty(store.Appended);
        Assert.Empty(activity);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public async Task Malformed_reply_is_rejected_as_model_output_and_writes_nothing()
    {
        var delegations = WithScheduleWork();
        var policy = delegations.Latest!;
        var (service, store, activity, notifier) = Build(delegations);

        var error = await Assert.ThrowsAsync<DomainException>(() => service.ReorganizeAsync(delegations.ProjectId,
            Request(policy, "{\"baseRevision\":0,\"operations\":[{\"kind\":\"Suspend\""), CancellationToken.None));

        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
        Assert.Empty(store.Appended);
        Assert.Empty(activity);
        Assert.Empty(notifier.Notified);
    }

    [Fact]
    public void Work_plan_service_takes_no_model_or_agent_dependency()
    {
        var parameters = typeof(WorkPlanService).GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Single().GetParameters();

        Assert.DoesNotContain(parameters, p =>
            (p.ParameterType.Namespace ?? "").Contains("Inference", StringComparison.Ordinal) ||
            (p.ParameterType.Namespace ?? "").Contains("Agents", StringComparison.Ordinal));
    }

    private sealed class FakeWorkPlanStore(WorkPlanSnapshot snapshot) : IWorkPlanStore
    {
        public WorkPlanSnapshot Snapshot { get; } = snapshot;

        public List<WorkPlanGraph> Appended { get; } = [];

        public Task<WorkPlanSnapshot> CurrentAsync(ProjectId project, CancellationToken cancellation) => Task.FromResult(Snapshot);

        public Task AppendAsync(ProjectId project, string planSha256, WorkPlanGraph graph, CancellationToken cancellation)
        {
            Appended.Add(graph);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingActivityWriter : IActivityWriter
    {
        public List<ActivityEvent> Events { get; } = [];

        public Task AppendAsync(ActivityEvent activity, CancellationToken cancellation)
        {
            Events.Add(activity);
            return Task.CompletedTask;
        }
    }
}
