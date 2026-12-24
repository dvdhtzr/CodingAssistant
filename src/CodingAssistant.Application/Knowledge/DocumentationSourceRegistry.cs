using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Application.Knowledge;

/// <summary>
/// The fixed, repository-owned list of documentation source profiles, in the pattern of
/// <see cref="Skills.SkillCatalog"/>: embedded in the application, reviewed like code, read-only at
/// runtime. There is no import, no file lookup, no owner edit path and no way for a caller, a model or
/// a fetched page to add a profile or change one. Reading the registry grants nothing: no page is
/// fetched, no source is approved and no agent gains a capability.
/// </summary>
public static class DocumentationSourceRegistry
{
    /// <summary>
    /// The reader and chunker these profiles require, taken from the ones that exist rather than
    /// repeated as text, so that a profile can never ask for a reader the application does not have.
    /// </summary>
    public const string ParserVersion = DocumentationHtml.ParserVersion;

    public const string ChunkerVersion = DocumentationPage.ChunkerVersion;

    private static readonly Lazy<IReadOnlyList<DocumentationProfile>> Profiles = new(Build);

    /// <summary>Every profile, ordered by id.</summary>
    public static IReadOnlyList<DocumentationProfile> All => Profiles.Value;

    public static DocumentationProfile Find(string? profileId) =>
        All.SingleOrDefault(profile => profile.ProfileId == profileId)
        ?? throw new DomainException(ErrorCode.NotFound);

    /// <summary>The profiles that serve one exact language version, strongest authority first.</summary>
    public static IReadOnlyList<DocumentationProfile> For(DocumentationLanguage language, string? version) =>
        [.. All.Where(profile => profile.Serves(language, version))
            .OrderBy(profile => DocumentationTrust.Rank(profile.Authority))
            .ThenBy(profile => profile.ProfileId, StringComparer.Ordinal)];

    /// <summary>Every language the registry can serve at all.</summary>
    public static IReadOnlyList<DocumentationLanguage> Languages() =>
        [.. All.Select(profile => profile.Language).Distinct().Order()];

    private static IReadOnlyList<DocumentationProfile> Build()
    {
        // Python only. C#, JavaScript and Rust are added as entries, with no new retrieval code,
        // once the Python path has been measured; see docs/DOCUMENTATION_KNOWLEDGE_PLAN.md.
        DocumentationProfile[] profiles =
        [
            Python("python-howto", DocumentationAuthority.OfficialGuide, ["/howto/"]),
            Python("python-library-reference", DocumentationAuthority.NormativeReference, ["/library/"]),
            Python("python-language-reference", DocumentationAuthority.NormativeReference, ["/reference/"]),
            Python("python-tutorial", DocumentationAuthority.OfficialGuide, ["/tutorial/"]),
            Python("python-using", DocumentationAuthority.OfficialEcosystem, ["/installing/", "/using/"]),
            Python("python-whatsnew", DocumentationAuthority.OfficialGuide, ["/whatsnew/"]),
        ];
        var ordered = profiles.OrderBy(profile => profile.ProfileId, StringComparer.Ordinal).ToArray();
        if (ordered.Select(profile => profile.ProfileId).Distinct(StringComparer.Ordinal).Count() != ordered.Length)
        {
            throw new DomainException(ErrorCode.InvalidProfile);
        }

        return [.. ordered.Select(profile => profile.Require())];
    }

    /// <summary>
    /// One family of pages on <c>docs.python.org</c>, which puts the documentation version in the first
    /// path segment, as in <c>/3.13/library/csv.html</c>. The floor is 3.9 because earlier versions are
    /// out of support; there is no ceiling, and no version is ever chosen on the caller's behalf.
    /// </summary>
    private static DocumentationProfile Python(string profileId, DocumentationAuthority authority,
        IReadOnlyList<string> pathPrefixes) => new(
            profileId,
            ProfileVersion: 1,
            DocumentationLanguage.Python,
            MinimumVersion: "3.9",
            MaximumVersion: null,
            authority,
            DocumentationStability.Stable,
            Host: "docs.python.org",
            VersionInPath: true,
            VersionPathComponents: 2,
            pathPrefixes,
            ContentType: "text/html",
            License: "Python Software Foundation License v2",
            ParserVersion,
            ChunkerVersion,
            MaximumFetchBytes: 524_288,
            MaximumPagesPerFetch: 8);
}
