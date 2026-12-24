using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Application.Knowledge;

/// <summary>
/// One page as it was read from its documentation host. The text is the page's own bytes decoded as
/// UTF-8; nothing has parsed, split or trusted it yet.
/// </summary>
/// <param name="CanonicalUrl">The address that was requested, already canonical for the profile.</param>
/// <param name="Html">The page as served, bounded by the profile's fetch limit.</param>
/// <param name="RetrievedUtc">When the response was read, to the second.</param>
public sealed record DocumentationFetch(string CanonicalUrl, string Html, DateTimeOffset RetrievedUtc);

/// <summary>
/// Reads pages of one approved documentation profile, on the owner's act. Nothing here is reachable
/// from an assignment, a plan, a run or an agent: the Host holds the only caller.
/// </summary>
public interface IDocumentationFetcher
{
    /// <summary>
    /// Reads every address given, in order, and stops at the first that cannot be read under the
    /// profile's rules. The addresses must be canonical for the profile and version, and there must be
    /// no more of them than the profile allows for one act.
    /// </summary>
    Task<IReadOnlyList<DocumentationFetch>> FetchAsync(DocumentationProfile profile, string version,
        IReadOnlyList<string> urls, CancellationToken cancellation);
}
