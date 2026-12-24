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
        // Python and JavaScript. C# and Rust are added as entries, with no new retrieval code; see
        // docs/DOCUMENTATION_KNOWLEDGE_PLAN.md.
        DocumentationProfile[] profiles =
        [
            Mdn("mdn-javascript-reference", ["/en-US/docs/Web/JavaScript/"]),
            Mdn("mdn-web-api", ["/en-US/docs/Web/API/"]),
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

    /// <summary>
    /// One family of pages on <c>developer.mozilla.org</c>, the reference the generated static-web
    /// source is actually written against. Three things about it differ from the Python profiles and
    /// are deliberate.
    ///
    /// Its authority is <see cref="DocumentationAuthority.ApprovedThirdParty"/>, not normative. The
    /// normative reference for the language is ECMA-262, and Mozilla is not the standards body; MDN is
    /// a third-party source the owner approved by name, and a packet shows that rank beside the
    /// citation rather than letting it pass for a specification.
    ///
    /// It puts no version in its path, because MDN documents the web platform as it stands rather than
    /// one edition. So the version fencing here bounds which projects may use the profile at all, and
    /// not which edition a page describes: a passage from MDN never claims an edition, and an agent
    /// that needs that has to read what the passage itself says about availability.
    ///
    /// Only <c>/en-US/</c> pages are allowed, so a translation of unknown currency is refused by the
    /// path rules rather than by a judgement about its quality.
    /// </summary>
    private static DocumentationProfile Mdn(string profileId, IReadOnlyList<string> pathPrefixes) => new(
        profileId,
        ProfileVersion: 1,
        DocumentationLanguage.JavaScript,
        MinimumVersion: "ES2015",
        MaximumVersion: null,
        DocumentationAuthority.ApprovedThirdParty,
        DocumentationStability.Stable,
        Host: "developer.mozilla.org",
        VersionInPath: false,
        VersionPathComponents: 0,
        pathPrefixes,
        ContentType: "text/html",
        License: "CC-BY-SA 2.5 for text, CC0 1.0 for code samples",
        ParserVersion,
        ChunkerVersion,
        MaximumFetchBytes: 524_288,
        MaximumPagesPerFetch: 8);
}
