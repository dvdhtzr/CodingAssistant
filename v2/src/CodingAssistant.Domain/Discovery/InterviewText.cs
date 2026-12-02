namespace CodingAssistant.Domain.Discovery;

/// <summary>Validation of interview text, ported unchanged from v1 <c>InterviewStore</c>.</summary>
public static class InterviewText
{
    /// <summary>The model may ask one last question after the twelfth owner answer.</summary>
    public const int ModelDrivenAnswerLimit = 12;
    public const int MaxOwnerAnswers = ModelDrivenAnswerLimit + 1;
    public const int MaxTranscriptMessages = (MaxOwnerAnswers * 2) + 1;

    public static readonly InterviewReply FinalAnswerAcknowledgement = new(
        "Your final answer has been saved. Product discovery is complete. " +
        "You can now draft a first specification and review all requirements, " +
        "assumptions, and remaining open questions before approving anything.",
        true);

    public static string ValidOwnerMessage(string? message) =>
        Clean(message, 1, 2400) ?? throw new DomainException(ErrorCode.InvalidInput);

    public static string ValidAssistantMessage(string? message) =>
        Clean(message, 10, 3000) ?? throw new DomainException(ErrorCode.ModelOutputRejected);

    public static string ValidSpecification(string? content) =>
        content is not null && !content.Contains('\0') && Clean(content, 180, 16000) is { } clean
            ? clean
            : throw new DomainException(ErrorCode.ModelOutputRejected);

    /// <summary>Malformed suggestions degrade to free text; they never invalidate a useful question.</summary>
    public static InterviewChoice? ValidChoice(InterviewChoice? choice)
    {
        if (choice is null || !Enum.IsDefined(choice.Kind) || choice.Options is null ||
            choice.Options.Count is < 2 or > 5)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = new List<string>();
        foreach (var raw in choice.Options)
        {
            var value = raw?.Trim();
            if (value is null || value.Length is < 2 or > 120 || value.Any(char.IsControl) || !seen.Add(value))
            {
                return null;
            }

            normalized.Add(value);
        }

        return new InterviewChoice(choice.Kind, normalized);
    }

    private static string? Clean(string? text, int min, int max)
    {
        var trimmed = text?.Trim();
        return trimmed is not null && trimmed.Length >= min && trimmed.Length <= max &&
            !trimmed.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))
            ? trimmed
            : null;
    }
}
