using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;

namespace CodingAssistant.Application.Tests;

public sealed class ProjectServiceTests
{
    private readonly FakeProjectStore _projects = new();
    private readonly FakeJobStore _jobs = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ProjectService Service() => new(_projects, _jobs, TimeProvider.System);

    [Fact]
    public async Task Retrying_a_create_with_the_same_content_returns_the_same_project()
    {
        var request = new CreateProjectRequest(HexId.New(), "Notes", "Build notes");

        var first = await Service().CreateAsync(request, Token);
        var retry = await Service().CreateAsync(request with { Title = "  Notes " }, Token);

        Assert.Equal(first.Id, retry.Id);
    }

    [Fact]
    public async Task Retrying_a_create_with_different_content_conflicts()
    {
        var request = new CreateProjectRequest(HexId.New(), "Notes", "Build notes");
        await Service().CreateAsync(request, Token);

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            Service().CreateAsync(request with { Objective = "Something else" }, Token));

        Assert.Equal(ErrorCode.IdempotencyConflict, error.Error);
    }

    [Fact]
    public async Task Losing_a_concurrent_create_returns_the_winner()
    {
        var requestId = HexId.New();
        _projects.RaceWinner = Project.Create(requestId, "Notes", "Build notes", DateTimeOffset.UtcNow);

        var result = await Service().CreateAsync(new CreateProjectRequest(requestId, "Notes", "Build notes"), Token);

        Assert.Equal(_projects.RaceWinner.Id, result.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-hex")]
    public async Task Create_requires_a_request_id(string? requestId)
    {
        var error = await Assert.ThrowsAsync<DomainException>(() =>
            Service().CreateAsync(new CreateProjectRequest(requestId, "Notes", "Build notes"), Token));

        Assert.Equal(ErrorCode.InvalidId, error.Error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task List_limit_is_bounded(int limit)
    {
        await Assert.ThrowsAsync<DomainException>(() => Service().ListAsync(limit, Token));
    }

    [Fact]
    public async Task Delete_is_refused_while_a_job_is_unfinished()
    {
        var project = _projects.Add(Project.Create(HexId.New(), "Notes", "Build notes", DateTimeOffset.UtcNow));
        _jobs.Put(Job.Create("k", project.Id, "{}", null, 1, DateTimeOffset.UtcNow));

        var error = await Assert.ThrowsAsync<DomainException>(() => Service().DeleteAsync(project.Id, Token));

        Assert.Equal(ErrorCode.Busy, error.Error);
        Assert.NotNull(await _projects.FindAsync(project.Id, Token));
    }

    [Fact]
    public async Task Deleting_a_missing_project_is_not_found()
    {
        var error = await Assert.ThrowsAsync<DomainException>(() => Service().DeleteAsync(ProjectId.New(), Token));

        Assert.Equal(ErrorCode.NotFound, error.Error);
    }

    [Fact]
    public async Task Reset_requires_exact_scope_confirmation_and_retains_project()
    {
        var project = _projects.Add(Project.Create(HexId.New(), "Notes", "Build notes", DateTimeOffset.UtcNow));
        var error = await Assert.ThrowsAsync<DomainException>(() => Service().ResetAsync(project.Id,
            new ResetWorkflowRequest(HexId.New(), "engineering", "RESET ENGINEERING wrong"), Token));

        Assert.Equal(ErrorCode.ResetConfirmationRequired, error.Error);
        Assert.NotNull(await _projects.FindAsync(project.Id, Token));
    }

    [Fact]
    public async Task Reset_is_refused_while_a_job_is_unfinished()
    {
        var project = _projects.Add(Project.Create(HexId.New(), "Notes", "Build notes", DateTimeOffset.UtcNow));
        _jobs.Put(Job.Create("k", project.Id, "{}", null, 1, DateTimeOffset.UtcNow));

        var error = await Assert.ThrowsAsync<DomainException>(() => Service().ResetAsync(project.Id,
            new ResetWorkflowRequest(HexId.New(), "quality", "RESET QUALITY " + project.Id.Value), Token));

        Assert.Equal(ErrorCode.Busy, error.Error);
    }
}

public sealed class RoleModelServiceTests
{
    private readonly FakeProjectStore _projects = new();
    private readonly FakeRoleModelStore _choices = new();
    private readonly ModelDefaults _defaults = new() { Interview = "qwen2.5-coder:14b", Coder = "coder:7b", Reviewer = "reviewer:30b", AllowFixtureProjectChoices = true };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RoleModelService Service(IInheritedModelSource? inheritance = null, params string[] installed) =>
        new(_projects, _choices, new FakeCatalog(installed), inheritance ?? new FakeInheritance(null, null), _defaults,
            TimeProvider.System);

    private Project NewProject() => _projects.Add(Project.Create(HexId.New(), "Notes", "Build notes", DateTimeOffset.UtcNow));

    [Fact]
    public async Task Defaults_follow_v1_rules()
    {
        var project = NewProject();

        var selections = (await Service().ReadAsync(project.Id, Token)).ToDictionary(s => s.Role);

        Assert.Equal(("qwen2.5-coder:14b", "Choose in Product Discovery"),
            (selections[AgentRole.ProductOwner].Model, selections[AgentRole.ProductOwner].Source));
        Assert.Equal("qwen2.5-coder:14b", selections[AgentRole.SolutionArchitect].Model);
        Assert.Equal("qwen2.5-coder:14b", selections[AgentRole.TechnicalLead].Model);
        Assert.Equal("coder:7b", selections[AgentRole.SoftwareEngineer].Model);
        Assert.Equal("coder:7b", selections[AgentRole.QaEngineer].Model);
        Assert.Equal("reviewer:30b", selections[AgentRole.LeadSoftwareEngineer].Model);
        Assert.All(selections.Values, s => Assert.False(s.Overridden));
    }

    [Fact]
    public async Task Inherited_specification_model_flows_to_planning_roles()
    {
        var project = NewProject();

        var selections = (await Service(new FakeInheritance("interview:7b", "spec:14b")).ReadAsync(project.Id, Token))
            .ToDictionary(s => s.Role);

        Assert.Equal(("interview:7b", "Pinned interview model"),
            (selections[AgentRole.ProductOwner].Model, selections[AgentRole.ProductOwner].Source));
        Assert.Equal("spec:14b", selections[AgentRole.TechnicalLead].Model);
    }

    [Fact]
    public async Task Owner_choice_requires_an_installed_model_and_can_be_cleared()
    {
        var project = NewProject();
        var service = Service(null, "installed:7b");

        var missing = await Assert.ThrowsAsync<DomainException>(() =>
            service.SetAsync(project.Id, "TechnicalLead", "absent:7b", Token));
        var chosen = await service.SetAsync(project.Id, "TechnicalLead", "installed:7b", Token);
        var cleared = await service.SetAsync(project.Id, "TechnicalLead", null, Token);

        Assert.Equal(ErrorCode.ModelNotInstalled, missing.Error);
        Assert.Equal(("installed:7b", true, "Owner choice"), (chosen.Model, chosen.Overridden, chosen.Source));
        Assert.False(cleared.Overridden);
        Assert.Equal("qwen2.5-coder:14b", await service.ResolveAsync(project.Id, AgentRole.TechnicalLead, Token));
    }

    [Theory]
    [InlineData("ProductOwner")]
    [InlineData("technicallead")]
    [InlineData("Janitor")]
    [InlineData("1")]
    public async Task Only_the_five_configurable_roles_can_be_set(string role)
    {
        var project = NewProject();

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            Service(null, "installed:7b").SetAsync(project.Id, role, "installed:7b", Token));

        Assert.Equal(ErrorCode.InvalidAgentRole, error.Error);
    }

    [Fact]
    public async Task Unknown_project_is_not_found()
    {
        var error = await Assert.ThrowsAsync<DomainException>(() => Service().ReadAsync(ProjectId.New(), Token));

        Assert.Equal(ErrorCode.NotFound, error.Error);
    }
}
