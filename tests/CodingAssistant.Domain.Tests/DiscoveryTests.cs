using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed class InterviewTests
{
    private const string Model = "qwen2.5-coder:14b";
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly InterviewReply Question = new("Who will use the product?", false);
    private static readonly string SpecText = "# Spec\n" + new string('x', 200);

    private static Interview New() => new(ProjectId.New(), null, [], []);

    private static Interview Answered(int answers)
    {
        var interview = New();
        interview.CommitTurn(0, null, Model, Question, Now);
        for (var i = 0; i < answers; i++)
        {
            interview.CommitTurn(interview.LastSequence, $"answer {i}", Model,
                new InterviewReply($"Follow-up question number {i}?", false), Now);
        }

        return interview;
    }

    [Fact]
    public void First_turn_has_no_owner_message_and_pins_the_model()
    {
        var interview = New();

        Assert.Equal(Model, interview.PrepareTurn(0, null, null, Model));
        Assert.Equal(ErrorCode.InvalidInput, Assert.Throws<DomainException>(() => interview.PrepareTurn(0, "hi", null, Model)).Error);

        interview.CommitTurn(0, null, Model, Question, Now);
        Assert.Equal(Model, interview.Session!.Model);
        Assert.Equal(ErrorCode.InvalidModel,
            Assert.Throws<DomainException>(() => interview.PrepareTurn(1, "answer", "other:7b", Model)).Error);
    }

    [Fact]
    public void Turns_alternate_and_reject_stale_sequences()
    {
        var interview = Answered(1);

        Assert.Equal(3, interview.LastSequence);
        Assert.Equal([InterviewSpeaker.Assistant, InterviewSpeaker.Owner, InterviewSpeaker.Assistant],
            interview.Messages.Select(m => m.Speaker));
        Assert.Equal(ErrorCode.StaleInterview,
            Assert.Throws<DomainException>(() => interview.PrepareTurn(1, "late", null, Model)).Error);
        Assert.Equal(ErrorCode.InvalidInput,
            Assert.Throws<DomainException>(() => interview.PrepareTurn(3, "   ", null, Model)).Error);
    }

    [Fact]
    public void Twelfth_answer_makes_the_next_turn_final_and_the_cap_holds()
    {
        var interview = Answered(InterviewText.ModelDrivenAnswerLimit);
        Assert.True(interview.NextTurnIsFinalAnswer);

        interview.CommitTurn(interview.LastSequence, "last answer", Model, InterviewText.FinalAnswerAcknowledgement, Now);

        Assert.True(interview.Session!.ReadyForSpecification);
        Assert.Equal(ErrorCode.StaleInterview,
            Assert.Throws<DomainException>(() => interview.PrepareTurn(interview.LastSequence, "more", null, Model)).Error);
    }

    [Fact]
    public void Drafting_needs_an_answer_and_versions_supersede_each_other()
    {
        var empty = New();
        empty.CommitTurn(0, null, Model, Question, Now);
        Assert.Equal(ErrorCode.StaleInterview, Assert.Throws<DomainException>(() => empty.PrepareDraft(1, null)).Error);

        var interview = Answered(1);
        var first = interview.CommitDraft(3, Model, SpecText, Now);
        var second = interview.CommitDraft(3, Model, SpecText + "!", Now);

        Assert.Equal((1, SpecificationStatus.Superseded), (first.Version, first.Status));
        Assert.Equal((2, SpecificationStatus.Draft), (second.Version, second.Status));
        Assert.Equal(ErrorCode.ModelOutputRejected,
            Assert.Throws<DomainException>(() => interview.CommitDraft(3, Model, "too short", Now)).Error);
    }

    [Fact]
    public void Approval_binds_the_exact_latest_version_and_happens_once()
    {
        var interview = Answered(1);
        var draft = interview.CommitDraft(3, Model, SpecText, Now);

        Assert.Equal(ErrorCode.SpecificationConflict,
            Assert.Throws<DomainException>(() => interview.Approve(1, Sha256Hex.Of("other").Value, Now)).Error);
        Assert.True(interview.Approve(1, draft.Sha256, Now));
        Assert.False(interview.Approve(1, draft.Sha256, Now));
        Assert.Equal(draft, interview.ApprovedSpecification);
    }

    [Fact]
    public void A_new_answer_supersedes_the_approved_specification()
    {
        var interview = Answered(1);
        var draft = interview.CommitDraft(3, Model, SpecText, Now);
        interview.Approve(1, draft.Sha256, Now);

        interview.CommitTurn(3, "changed my mind", Model, Question with { Message = "What changed exactly?" }, Now);

        Assert.Equal(SpecificationStatus.Superseded, draft.Status);
        Assert.Null(draft.ApprovedUtc);
        Assert.Null(interview.ApprovedSpecification);
        Assert.Equal(ErrorCode.SpecificationConflict,
            Assert.Throws<DomainException>(() => interview.Approve(1, draft.Sha256, Now)).Error);
    }

    [Fact]
    public void Approving_without_a_draft_is_not_found() =>
        Assert.Equal(ErrorCode.SpecificationNotFound,
            Assert.Throws<DomainException>(() => Answered(1).Approve(1, Sha256Hex.Of("x").Value, Now)).Error);

    [Fact]
    public void Specification_hash_binds_project_version_and_content()
    {
        var project = new ProjectId("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");

        var hash = Specification.ComputeHash(project, 1, "content");

        // Golden value: changing it invalidates every stored specification approval.
        Assert.Equal(Sha256Hex.Of("""{"content":"content","projectId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","schema":"codingassistant-spec-v2","version":1}"""), hash);
        Assert.NotEqual(hash, Specification.ComputeHash(project, 2, "content"));
        Assert.NotEqual(hash, Specification.ComputeHash(ProjectId.New(), 1, "content"));
    }
}

public sealed class InterviewTextTests
{
    public static TheoryData<string[]> UnusableOptions => new()
    {
        new[] { "One option" },
        new[] { "Same", "same" },
        new[] { "A", "Long enough" },
        new[] { "a1", "a2", "a3", "a4", "a5", "a6" },
    };

    [Theory]
    [MemberData(nameof(UnusableOptions))]
    public void Unusable_choices_degrade_to_free_text(string[] options) =>
        Assert.Null(InterviewText.ValidChoice(new InterviewChoice(ChoiceKind.Single, options)));

    [Fact]
    public void Valid_choices_are_trimmed() =>
        Assert.Equal(["Personal use", "Small team"],
            InterviewText.ValidChoice(new InterviewChoice(ChoiceKind.Multiple, [" Personal use ", "Small team"]))!.Options);

    [Fact]
    public void Repeated_question_is_detected_but_a_new_one_is_not()
    {
        List<InterviewMessage> history = [];
        var interview = new Interview(ProjectId.New(), null, [], []);
        interview.CommitTurn(0, null, "m:1b", new InterviewReply("Which devices should the notes app support offline?", false),
            DateTimeOffset.UtcNow);
        history.AddRange(interview.Messages);

        Assert.True(InterviewQuestionQuality.RepeatsResolvedQuestion(
            new InterviewReply("Which devices should the notes app support offline?", false), history));
        Assert.False(InterviewQuestionQuality.RepeatsResolvedQuestion(
            new InterviewReply("How should conflicting edits between users be resolved?", false), history));
    }
}

public sealed class RosterTests
{
    [Fact]
    public void Six_identities_and_none_can_execute_code()
    {
        Assert.Equal(Enum.GetValues<AgentRole>(), AgentRoster.All.Select(a => a.Role));
        Assert.All(AgentRoster.All, a => Assert.False(a.CanExecuteCode));
        Assert.Contains("never writes source", AgentRoster.Get(AgentRole.LeadSoftwareEngineer).WorkingStyle);
    }

    [Fact]
    public void Only_the_software_engineer_may_write_source()
    {
        Assert.Equal([AgentRole.SoftwareEngineer],
            Enum.GetValues<AgentRole>().Where(r => AgentCapabilities.Allows(r, AgentCapability.WriteSource)));
        Assert.All(Enum.GetValues<AgentRole>(), r => Assert.True(AgentCapabilities.Allows(r, AgentCapability.SendMessage)));
        Assert.Equal(ErrorCode.AgentCapabilityDenied, Assert.Throws<DomainException>(() =>
            AgentCapabilities.Require(AgentRole.LeadSoftwareEngineer, AgentCapability.WriteSource)).Error);
    }
}
