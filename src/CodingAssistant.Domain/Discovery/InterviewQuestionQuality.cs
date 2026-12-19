using System.Text.RegularExpressions;

namespace CodingAssistant.Domain.Discovery;

/// <summary>
/// Model-independent guard against saving the same resolved question again (ported unchanged from
/// v1). Deliberately conservative: related follow-ups that ask about new decisions are allowed, and
/// uncertain semantic matches are left to the model.
/// </summary>
public static partial class InterviewQuestionQuality
{
    public const string Correction =
        "The previous response either repeated a previously answered question " +
        "or failed validation. Review EVERY recorded owner answer. Do not ask an " +
        "already resolved question again. Ask ONE materially different, high-value " +
        "unresolved PRODUCT question, or if the information is sufficient, " +
        "provide a concise readiness summary with readyForSpecification=true " +
        "and no choice. Return only valid JSON per the output contract.";

    private static readonly HashSet<string> CommonWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "can", "could",
        "do", "does", "for", "from", "how", "i", "in", "is", "it", "like",
        "of", "on", "or", "our", "should", "that", "the", "their", "them",
        "there", "these", "this", "those", "through", "to", "we", "what",
        "when", "where", "which", "who", "will", "with", "would", "you", "your",
    };

    public static InterviewReply RepetitionFallback { get; } = new(
        "We've covered that question already. Rather than repeat it, you can " +
        "draft a first product specification now and review any remaining " +
        "assumptions or open questions before approving it.",
        true);

    public static bool RepeatsResolvedQuestion(InterviewReply candidate, IReadOnlyList<InterviewMessage> history)
    {
        if (!candidate.Message.Contains('?'))
        {
            return false;
        }

        var current = Terms(candidate.Message);
        if (current.Count < 3)
        {
            return false;
        }

        foreach (var prior in history)
        {
            if (prior.Speaker != InterviewSpeaker.Assistant || !prior.Content.Contains('?'))
            {
                continue;
            }

            var old = Terms(prior.Content);
            if (old.Count < 3)
            {
                continue;
            }

            var shared = current.Count(old.Contains);
            var smaller = Math.Min(current.Count, old.Count);
            var larger = Math.Max(current.Count, old.Count);
            if (shared >= 3 && ((shared == smaller && shared == larger) ||
                (shared >= 4 && (shared / (double)larger >= 0.72 ||
                    (shared / (double)smaller >= 0.85 && shared / (double)larger >= 0.50)))))
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<string> Terms(string value)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Word().Matches(value.ToLowerInvariant()))
        {
            var term = match.Value;
            if (term == "publicly")
            {
                term = "public";
            }

            if (term.Length > 6 && term.EndsWith('s') && !term.EndsWith("ss", StringComparison.Ordinal))
            {
                term = term[..^1];
            }

            if (term.Length > 2 && !CommonWords.Contains(term))
            {
                terms.Add(term);
            }
        }

        return terms;
    }

    [GeneratedRegex("[a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}
