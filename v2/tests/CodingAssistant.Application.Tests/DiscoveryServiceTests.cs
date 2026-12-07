using CodingAssistant.Application.Discovery;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Projects;
using CodingAssistant.Application.Skills;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Skills;

namespace CodingAssistant.Application.Tests;

public sealed class SkillCatalogTests
{
    [Fact]
    public void Catalog_loads_the_three_pinned_skills()
    {
        Assert.Equal(["requirements-discovery", "architecture-tradeoffs", "static-web-verification"],
            SkillCatalog.All.Select(s => s.Name));
        var qa = SkillCatalog.Find("static-web-verification");
        Assert.Equal(("2", AgentRole.QaEngineer), (qa.Version, qa.Role));
        Assert.Single(qa.References!);
        Assert.Contains("OWNER-REVIEWED ADVISORY REFERENCE", SkillCatalog.InstructionContext(qa));
    }

    [Fact]
    public void Tampered_skill_content_is_rejected()
    {
        var bytes = "---\nname: requirements-discovery\ndescription: x\n---\n\nTampered.\n"u8.ToArray();

        Assert.Equal(ErrorCode.SkillContentInvalid, Assert.Throws<DomainException>(() =>
            SkillCatalog.Validate(bytes, "requirements-discovery", SkillCatalog.All[0].ContentSha256)).Error);
    }

    [Fact]
    public void Only_the_allow_listed_reference_path_is_accepted() =>
        Assert.Equal(ErrorCode.SkillScopeDenied, Assert.Throws<DomainException>(() =>
            SkillCatalog.ValidateReference("x"u8.ToArray(), "../secrets.md", Sha256Hex.Of("x").Value)).Error);
}

public sealed class SkillServiceTests
{
    private readonly FakeProjectStore _projects = new();
    private readonly FakeSkillStore _store = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SkillService Service() => new(_projects, _store, TimeProvider.System);

    private Project NewProject() => _projects.Add(Project.Create(HexId.New(), "Notes", "Build notes", DateTimeOffset.UtcNow));

    internal static async Task<ProjectSkillReview> ApproveAsync(SkillService service, ProjectId project, string name)
    {
        var before = (await service.ReviewsAsync(project, TestContext.Current.CancellationToken)).Single(r => r.Skill.Name == name);
        return await service.ReviewAsync(project, name, new SkillReviewRequest(1, before.Revision, before.ReviewSha256,
            "ApproveLocalUse", "APPROVE LOCAL USE " + before.ReviewSha256, true), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Approval_requires_the_exact_phrase_and_current_revision()
    {
        var project = NewProject();
        var before = (await Service().ReviewsAsync(project.Id, Token))[0];

        var wrongPhrase = await Assert.ThrowsAsync<DomainException>(() => Service().ReviewAsync(project.Id, before.Skill.Name,
            new SkillReviewRequest(1, 0, before.ReviewSha256, "ApproveLocalUse", "APPROVE", true), Token));
        var stale = await Assert.ThrowsAsync<DomainException>(() => Service().ReviewAsync(project.Id, before.Skill.Name,
            new SkillReviewRequest(1, 3, before.ReviewSha256, "ApproveLocalUse", "APPROVE LOCAL USE " + before.ReviewSha256,
                true), Token));
        var approved = await ApproveAsync(Service(), project.Id, before.Skill.Name);

        Assert.Equal(ErrorCode.ApprovalMismatch, wrongPhrase.Error);
        Assert.Equal(ErrorCode.StaleSkillReview, stale.Error);
        Assert.Equal((SkillReviewStatus.ApprovedLocalReviewNotActive, 1), (approved.Status, approved.Revision));
        await Assert.ThrowsAsync<DomainException>(() => ApproveAsync(Service(), project.Id, before.Skill.Name));
    }

    [Fact]
    public async Task Admission_needs_an_approved_review_for_the_same_role_and_a_fresh_request_id()
    {
        var project = NewProject();
        var service = Service();
        var request = new SkillUseRequest("requirements-discovery", 1, null, HexId.New());

        var unreviewed = await Assert.ThrowsAsync<DomainException>(() => service.AdmitAsync(project.Id,
            request with { ReviewSha256 = Sha256Hex.Of("x").Value }, AgentRole.ProductOwner, "interview-turn",
            Sha256Hex.Of("c"), "m:1b", Token));
        var review = await ApproveAsync(service, project.Id, "requirements-discovery");
        var approvedRequest = request with { ReviewSha256 = review.ReviewSha256 };
        var wrongRole = await Assert.ThrowsAsync<DomainException>(() => service.AdmitAsync(project.Id, approvedRequest,
            AgentRole.QaEngineer, "interview-turn", Sha256Hex.Of("c"), "m:1b", Token));
        var admitted = await service.AdmitAsync(project.Id, approvedRequest, AgentRole.ProductOwner, "interview-turn",
            Sha256Hex.Of("c"), "m:1b", Token);
        var replay = await Assert.ThrowsAsync<DomainException>(() => service.AdmitAsync(project.Id, approvedRequest,
            AgentRole.ProductOwner, "interview-turn", Sha256Hex.Of("c"), "m:1b", Token));

        Assert.Equal(ErrorCode.StaleSkillReview, unreviewed.Error);
        Assert.Equal(ErrorCode.SkillScopeDenied, wrongRole.Error);
        Assert.Contains("Identify the user outcome", admitted.Instructions);
        Assert.Equal(ErrorCode.IdempotencyConflict, replay.Error);
    }
}

public sealed class DiscoveryServiceTests
{
    private const string Model = "qwen2.5-coder:14b";

    private readonly FakeProjectStore _projects = new();
    private readonly FakeInterviewStore _interviews = new();
    private readonly ScriptedProductOwner _owner = new();
    private readonly FakeSkillStore _skills = new();
    private readonly RecordingNotifier _notifier = new();
    private readonly Project _project;

    public DiscoveryServiceTests() =>
        _project = _projects.Add(Project.Create(HexId.New(), "Notes", "Build offline notes", DateTimeOffset.UtcNow));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private SkillService Skills() => new(_projects, _skills, TimeProvider.System);

    private DiscoveryService Service(params string[] installed) =>
        new(new ProjectService(_projects, new FakeJobStore(), TimeProvider.System), _interviews, _owner,
            new FakeCatalog(installed.Length == 0 ? [Model] : installed), new ModelDefaults { Interview = Model, AllowFixtureProjectChoices = true }, Skills(),
            _notifier, TimeProvider.System);

    private async Task<Interview> AnsweredAsync(int answers)
    {
        var interview = await Service().TurnAsync(_project.Id, new InterviewTurnRequest(0, null, null), Token);
        for (var i = 0; i < answers; i++)
        {
            interview = await Service().TurnAsync(_project.Id,
                new InterviewTurnRequest(interview.LastSequence, $"answer {i}", null), Token);
        }

        return interview;
    }

    [Fact]
    public async Task First_turn_uses_the_default_model_and_gives_the_agent_the_objective()
    {
        var interview = await AnsweredAsync(0);

        var request = Assert.Single(_owner.Requests);
        Assert.Equal((Model, "Build offline notes", "interview:1"), (request.Model, request.Objective, request.ReferenceId));
        Assert.Equal(Model, interview.Session!.Model);
    }

    [Fact]
    public async Task Uninstalled_model_is_refused_before_any_agent_call()
    {
        var error = await Assert.ThrowsAsync<DomainException>(() =>
            Service("other:1b").TurnAsync(_project.Id, new InterviewTurnRequest(0, null, null), Token));

        Assert.Equal(ErrorCode.ModelNotInstalled, error.Error);
        Assert.Empty(_owner.Requests);
    }

    [Fact]
    public async Task Final_answer_is_saved_without_asking_the_model()
    {
        var interview = await AnsweredAsync(InterviewText.ModelDrivenAnswerLimit);
        var calls = _owner.Requests.Count;

        interview = await Service().TurnAsync(_project.Id, new InterviewTurnRequest(interview.LastSequence, "final", null), Token);

        Assert.Equal(calls, _owner.Requests.Count);
        Assert.Equal(InterviewText.FinalAnswerAcknowledgement.Message, interview.Messages[^1].Content);
        Assert.True(interview.Session!.ReadyForSpecification);
    }

    [Fact]
    public async Task Reply_is_not_saved_if_the_interview_moved_on_during_the_model_call()
    {
        var interview = await AnsweredAsync(0);
        var service = Service();
        _interviews.BeforeUpdate = () =>
        {
            _interviews.BeforeUpdate = null;
            service.TurnAsync(_project.Id, new InterviewTurnRequest(1, "the other tab", null), Token).GetAwaiter().GetResult();
        };

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            service.TurnAsync(_project.Id, new InterviewTurnRequest(interview.LastSequence, "this tab", null), Token));

        Assert.Equal(ErrorCode.StaleInterview, error.Error);
        Assert.Equal("the other tab", (await service.ReadAsync(_project.Id, Token)).Messages[1].Content);
    }

    [Fact]
    public async Task Draft_then_approve_hands_off_to_the_architect_once()
    {
        var interview = await AnsweredAsync(1);
        interview = await Service().DraftAsync(_project.Id, new DraftSpecificationRequest(interview.LastSequence), Token);
        var draft = interview.LatestSpecification!;

        await Service().ApproveAsync(_project.Id, new ApproveSpecificationRequest(draft.Version, draft.Sha256), Token);
        await Service().ApproveAsync(_project.Id, new ApproveSpecificationRequest(draft.Version, draft.Sha256), Token);

        var handoff = Assert.Single(_interviews.Activity);
        Assert.Equal(("SpecificationHandoff", ActivityActor.ProductOwner, ActivityActor.SolutionArchitect, draft.Sha256),
            (handoff.Kind, handoff.Actor, handoff.ToActor!.Value, handoff.ReferenceId));
        Assert.Single(_notifier.Notified);
    }

    [Fact]
    public async Task Approved_skill_is_given_to_the_agent_and_its_use_recorded()
    {
        var interview = await AnsweredAsync(0);
        var review = await SkillServiceTests.ApproveAsync(Skills(), _project.Id, DiscoveryService.SkillName);

        await Service().TurnAsync(_project.Id, new InterviewTurnRequest(interview.LastSequence, "answer", null,
            new SkillUseRequest(DiscoveryService.SkillName, review.Revision, review.ReviewSha256, HexId.New())), Token);

        Assert.Contains("Identify the user outcome", _owner.Requests.Last().SkillInstructions);
        var use = Assert.Single(await Skills().UsesAsync(_project.Id, Token));
        Assert.Equal((SkillUseStatus.ResponseReturned, "interview-turn"), (use.Status, use.Operation));
    }

    [Fact]
    public async Task Failed_agent_call_records_the_skill_use_as_failed_and_saves_nothing()
    {
        var interview = await AnsweredAsync(0);
        var review = await SkillServiceTests.ApproveAsync(Skills(), _project.Id, DiscoveryService.SkillName);
        _owner.Failure = new DomainException(ErrorCode.ModelOutputRejected);

        await Assert.ThrowsAsync<DomainException>(() => Service().TurnAsync(_project.Id,
            new InterviewTurnRequest(interview.LastSequence, "answer", null,
                new SkillUseRequest(DiscoveryService.SkillName, review.Revision, review.ReviewSha256, HexId.New())), Token));

        Assert.Equal(SkillUseStatus.CallFailed, Assert.Single(await Skills().UsesAsync(_project.Id, Token)).Status);
        Assert.Equal(1, (await Service().ReadAsync(_project.Id, Token)).LastSequence);
    }

    [Fact]
    public async Task Inherited_model_follows_the_specification()
    {
        var interview = await AnsweredAsync(1);
        var inherited = new DiscoveryInheritedModels(_interviews);
        Assert.Equal((Model, Model), await inherited.GetAsync(_project.Id, Token));

        await Service(Model, "drafter:7b").DraftAsync(_project.Id,
            new DraftSpecificationRequest(interview.LastSequence, "drafter:7b"), Token);

        Assert.Equal((Model, "drafter:7b"), await inherited.GetAsync(_project.Id, Token));
    }
}
