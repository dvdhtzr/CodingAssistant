using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;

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
            .Where(profile => profile.Framework is null)
            .OrderBy(profile => DocumentationTrust.Rank(profile.Authority))
            .ThenBy(profile => profile.ProfileId, StringComparer.Ordinal)];

    /// <summary>Base language profiles plus the exact owner-reviewed framework layer.</summary>
    public static IReadOnlyList<DocumentationProfile> For(DocumentationLanguage language, string? version,
        DocumentationFramework framework, string frameworkVersion) =>
        [.. All.Where(profile => profile.Serves(language, version) &&
            (profile.Framework is null || (profile.Framework == framework &&
                profile.FrameworkVersion == frameworkVersion)))
            .OrderBy(profile => DocumentationTrust.Rank(profile.Authority))
            .ThenBy(profile => profile.ProfileId, StringComparer.Ordinal)];

    /// <summary>Every language the registry can serve at all.</summary>
    public static IReadOnlyList<DocumentationLanguage> Languages() =>
        [.. All.Select(profile => profile.Language).Distinct().Order()];

    /// <summary>
    /// Digest of the complete reviewed registry. Consumers that freeze evaluation or retrieval
    /// evidence must bind to this value so a profile change cannot silently change the policy being
    /// measured.
    /// </summary>
    public static string Digest() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-documentation-source-registry-v1",
        profiles = All.Select(profile => new { profile.ProfileId, digest = profile.Digest() }),
    }).Value;

    private static IReadOnlyList<DocumentationProfile> Build()
    {
        // Repository-owned profiles only. Adding an entry changes the reviewed registry digest and
        // therefore requires the same code review as changing retrieval policy.
        DocumentationProfile[] profiles =
        [
            CSharp("csharp-language-reference", DocumentationAuthority.NormativeReference, ["/dotnet/csharp/"]),
            Ecma("ecma-262", ["/262/", "/publications/standards/"]),
            Mdn("mdn-javascript-reference", ["/en-US/docs/Web/JavaScript/"]),
            Mdn("mdn-web-api", ["/en-US/docs/Web/API/"]),
            Python("python-howto", DocumentationAuthority.OfficialGuide, ["/howto/"]),
            Python("python-library-reference", DocumentationAuthority.NormativeReference, ["/library/"]),
            Python("python-language-reference", DocumentationAuthority.NormativeReference, ["/reference/"]),
            Python("python-tutorial", DocumentationAuthority.OfficialGuide, ["/tutorial/"]),
            Python("python-using", DocumentationAuthority.OfficialEcosystem, ["/installing/", "/using/"]),
            Python("python-whatsnew", DocumentationAuthority.OfficialGuide, ["/whatsnew/"]),
            React("react-best-practices", "19.3.1", ["/blog/", "/learn/", "/reference/"]),
            Rust("rust-reference", DocumentationAuthority.NormativeReference, ["/reference/"]),
            Rust("rust-book", DocumentationAuthority.OfficialGuide, ["/book/"]),
            TypeScript("typescript-handbook", ["/docs/"]),
            Unity("unity-manual", "/6000.7/Documentation/Manual/"),
            Unity("unity-scripting-api", "/6000.7/Documentation/ScriptReference/"),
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

    private static DocumentationProfile CSharp(string profileId, DocumentationAuthority authority,
        IReadOnlyList<string> pathPrefixes) => new(
            profileId, 1, DocumentationLanguage.CSharp, "12", null, authority, DocumentationStability.Stable,
            "learn.microsoft.com", false, 0, pathPrefixes, "text/html", "Microsoft Learn Terms of Use",
            ParserVersion, ChunkerVersion, 524_288, 8);

    private static DocumentationProfile Ecma(string profileId, IReadOnlyList<string> pathPrefixes) => new(
        profileId, 1, DocumentationLanguage.JavaScript, "ES2015", null,
        DocumentationAuthority.NormativeReference, DocumentationStability.Stable, "ecma-international.org",
        false, 0, pathPrefixes, "text/html", "Ecma International copyright and licensing terms",
        ParserVersion, ChunkerVersion, 524_288, 8);

    private static DocumentationProfile React(string profileId, string frameworkVersion,
        IReadOnlyList<string> pathPrefixes) => new(
        profileId, 1, DocumentationLanguage.JavaScript, "ES2015", null,
        DocumentationAuthority.OfficialEcosystem, DocumentationStability.Stable, "react.dev",
        false, 0, pathPrefixes, "text/html", "React license terms", ParserVersion, ChunkerVersion,
        524_288, 8, DocumentationFramework.React, frameworkVersion);

    private static DocumentationProfile Rust(string profileId, DocumentationAuthority authority,
        IReadOnlyList<string> pathPrefixes) => new(
            profileId, 1, DocumentationLanguage.Rust, "1.70", null, authority, DocumentationStability.Stable,
            "doc.rust-lang.org", false, 0, pathPrefixes, "text/html", "Apache License 2.0 or MIT",
            ParserVersion, ChunkerVersion, 524_288, 8);

    /// <summary>
    /// The official TypeScript handbook is not versioned in its URL. The target version therefore
    /// fences which project may use this profile, but a passage never claims that the unversioned
    /// page describes a different release. A versioned snapshot remains required before retrieval.
    /// </summary>
    private static DocumentationProfile TypeScript(string profileId, IReadOnlyList<string> pathPrefixes) => new(
        profileId, 1, DocumentationLanguage.TypeScript, "4.0", null,
        DocumentationAuthority.OfficialGuide, DocumentationStability.Stable, "www.typescriptlang.org",
        false, 0, pathPrefixes, "text/html", "Apache License 2.0",
        ParserVersion, ChunkerVersion, 524_288, 8);

    /// <summary>
    /// The first approved Unity documentation stream is the English Unity 6.7 Manual and Scripting
    /// API. The stream is explicit in the path, while the framework target binds the exact stable
    /// editor version used by the project. Package micro-sites are deliberately not included here.
    /// </summary>
    private static DocumentationProfile Unity(string profileId, string pathPrefix) => new(
        profileId, 1, DocumentationLanguage.CSharp, "12", null,
        DocumentationAuthority.OfficialGuide, DocumentationStability.Stable, "docs.unity3d.com",
        false, 0, [pathPrefix], "text/html", "Unity Documentation Terms of Use",
        ParserVersion, ChunkerVersion, 524_288, 8, DocumentationFramework.Unity, "6000.7.1f1");
}
