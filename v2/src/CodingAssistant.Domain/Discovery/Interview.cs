using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Discovery;

/// <summary>
/// A project's product-discovery interview and its specification versions, with the v1 rules
/// (v1 <c>InterviewStore</c> and the interview endpoints) in one place:
/// <list type="bullet">
/// <item>every change names the sequence it expects, so a stale client is rejected;</item>
/// <item>the first turn has no owner message; later turns alternate owner answer and assistant reply;</item>
/// <item>the model is pinned on the first turn;</item>
/// <item>at most 12 model-driven answers, then one final answer that is acknowledged without a model call;</item>
/// <item>any new answer or new draft supersedes the active specification;</item>
/// <item>approval binds the exact latest version and hash.</item>
/// </list>
/// The store loads an <see cref="Interview"/>, a use case changes it, and the store saves it with
/// <see cref="Added"/> in one transaction.
/// </summary>
public sealed class Interview
{
    private readonly List<InterviewMessage> _messages;
    private readonly List<Specification> _specifications;
    private readonly List<object> _added = [];

    public Interview(ProjectId projectId, InterviewSession? session, IEnumerable<InterviewMessage> messages,
        IEnumerable<Specification> specifications)
    {
        ProjectId = projectId;
        Session = session;
        _messages = [.. messages.OrderBy(m => m.Sequence)];
        _specifications = [.. specifications.OrderBy(s => s.Version)];
    }

    public ProjectId ProjectId { get; }

    public InterviewSession? Session { get; private set; }

    public IReadOnlyList<InterviewMessage> Messages => _messages;

    public Specification? LatestSpecification => _specifications.LastOrDefault();

    /// <summary>The approved specification, if the latest version is approved.</summary>
    public Specification? ApprovedSpecification =>
        LatestSpecification is { Status: SpecificationStatus.Approved } approved ? approved : null;

    public int LastSequence => _messages.Count == 0 ? 0 : _messages[^1].Sequence;

    public int OwnerAnswers => _messages.Count(m => m.Speaker == InterviewSpeaker.Owner);

    /// <summary>The next turn only records the owner's final answer; no model is asked.</summary>
    public bool NextTurnIsFinalAnswer => OwnerAnswers == InterviewText.ModelDrivenAnswerLimit;

    /// <summary>New entities created by the last change, for the store to insert.</summary>
    public IReadOnlyList<object> Added => _added;

    /// <summary>Checks a turn request and returns the model to use. Throws on stale or invalid requests.</summary>
    public string PrepareTurn(int expectedSequence, string? ownerMessage, string? requestedModel, string defaultModel)
    {
        if (expectedSequence != LastSequence || OwnerAnswers >= InterviewText.MaxOwnerAnswers)
        {
            throw new DomainException(ErrorCode.StaleInterview);
        }

        if (LastSequence == 0 && ownerMessage is not null)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (LastSequence > 0)
        {
            _ = InterviewText.ValidOwnerMessage(ownerMessage);
            if (_messages[^1].Speaker != InterviewSpeaker.Assistant)
            {
                throw new DomainException(ErrorCode.StaleInterview);
            }
        }

        if (Session is not null && requestedModel is not null && Session.Model != requestedModel)
        {
            throw new DomainException(ErrorCode.InvalidModel);
        }

        return ModelName.Require(Session?.Model ?? requestedModel ?? defaultModel);
    }

    /// <summary>The transcript the agent sees for a turn: saved messages plus the pending owner answer.</summary>
    public IReadOnlyList<InterviewMessage> TurnContext(string? ownerMessage, DateTimeOffset now) =>
        LastSequence == 0
            ? _messages
            : [.. _messages, InterviewMessage.Create(ProjectId, LastSequence + 1, InterviewSpeaker.Owner,
                InterviewText.ValidOwnerMessage(ownerMessage), null, now)];

    /// <summary>Saves an owner answer (if any) and the assistant reply. Re-checks the request first.</summary>
    public void CommitTurn(int expectedSequence, string? ownerMessage, string model, InterviewReply reply,
        DateTimeOffset now)
    {
        model = PrepareTurn(expectedSequence, ownerMessage, model, model);
        var assistantText = InterviewText.ValidAssistantMessage(reply.Message);
        if (Session is null)
        {
            Session = InterviewSession.Start(ProjectId, model);
            _added.Add(Session);
        }

        var sequence = LastSequence;
        if (sequence > 0)
        {
            Append(InterviewMessage.Create(ProjectId, ++sequence, InterviewSpeaker.Owner,
                InterviewText.ValidOwnerMessage(ownerMessage), null, now));
            SupersedeActive();
        }

        Append(InterviewMessage.Create(ProjectId, ++sequence, InterviewSpeaker.Assistant, assistantText,
            InterviewText.ValidChoice(reply.Choice), now));
        Session.ReadyForSpecification = reply.ReadyForSpecification || OwnerAnswers >= InterviewText.MaxOwnerAnswers;
    }

    /// <summary>Checks a draft request and returns the drafting model (default: the interview's).</summary>
    public string PrepareDraft(int expectedSequence, string? requestedModel)
    {
        if (expectedSequence != LastSequence || Session is null || OwnerAnswers == 0)
        {
            throw new DomainException(ErrorCode.StaleInterview);
        }

        return ModelName.Require(requestedModel ?? Session.Model);
    }

    /// <summary>Saves a new draft version and supersedes the previous active one.</summary>
    public Specification CommitDraft(int expectedSequence, string model, string content, DateTimeOffset now)
    {
        model = PrepareDraft(expectedSequence, model);
        var draft = Specification.Draft(ProjectId, (LatestSpecification?.Version ?? 0) + 1, model,
            InterviewText.ValidSpecification(content), now);
        SupersedeActive();
        _specifications.Add(draft);
        _added.Add(draft);
        return draft;
    }

    /// <summary>
    /// Approves the exact latest version. Returns true only when this call changed it from Draft,
    /// so the handoff is recorded once; approving an already approved version is a no-op.
    /// </summary>
    public bool Approve(int version, string? sha256, DateTimeOffset now)
    {
        if (version < 1 || !Sha256Hex.IsValid(sha256))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var latest = LatestSpecification ?? throw new DomainException(ErrorCode.SpecificationNotFound);
        if (latest.Version != version || latest.Sha256 != sha256 || !latest.IsActive)
        {
            throw new DomainException(ErrorCode.SpecificationConflict);
        }

        if (latest.Status == SpecificationStatus.Approved)
        {
            return false;
        }

        latest.Approve(now);
        return true;
    }

    private void Append(InterviewMessage message)
    {
        _messages.Add(message);
        _added.Add(message);
    }

    private void SupersedeActive()
    {
        foreach (var specification in _specifications.Where(s => s.IsActive))
        {
            specification.Supersede();
        }
    }
}
