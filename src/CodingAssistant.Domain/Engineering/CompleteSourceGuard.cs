using System.Text.RegularExpressions;

namespace CodingAssistant.Domain.Engineering;

/// <summary>Conservative source-only detection of explicit omitted implementation in JavaScript comments.
/// This is not semantic preservation, syntax verification, or proof of functionality.</summary>
public static class CompleteSourceGuard
{
    public const string RejectionCategory = "INCOMPLETE_SOURCE_PLACEHOLDER";
    public const string Correction = RejectionCategory +
        ": Return complete working replacement files. Include all prior required implementation and new work; never substitute comments or ellipses for existing logic.";

    private static readonly Regex Omitted = new(
        @"^\s*(?://|/\*|\*)\s*(?:(?:existing|previous|prior|remaining|rest of)\b[^\r\n]*(?:logic|implementation|handling|code|functionality|functions?|handlers?)\b|(?:\.\.\.|…)\s*(?:existing|previous|remaining|rest of)\b)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    public static bool Accepts(EngineeringChangeSet changes)
    {
        try
        {
            return changes.Files.All(file => !file.Path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                !Omitted.IsMatch(file.Content));
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
