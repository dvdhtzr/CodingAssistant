using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;

namespace CodingAssistant.Application.Tests;

public sealed class DocumentationRegistryTests
{
    [Fact]
    public void Every_profile_in_the_registry_is_valid_and_ordered()
    {
        var all = DocumentationSourceRegistry.All;
        Assert.NotEmpty(all);
        Assert.All(all, profile => Assert.Same(profile, profile.Require()));
        Assert.Equal([.. all.Select(p => p.ProfileId).Order(StringComparer.Ordinal)],
            all.Select(p => p.ProfileId));
        Assert.Equal(all.Count, all.Select(p => p.ProfileId).Distinct(StringComparer.Ordinal).Count());
        Assert.Same(all, DocumentationSourceRegistry.All);
        Assert.Matches("^[0-9a-f]{64}$", DocumentationSourceRegistry.Digest());
    }

    [Fact]
    public void No_profile_admits_general_web_content_or_an_unexpected_host()
    {
        Assert.All(DocumentationSourceRegistry.All, profile =>
        {
            Assert.True(DocumentationTrust.IsAdmissible(profile.Authority));
            Assert.Equal(DocumentationStability.Stable, profile.Stability);
            Assert.Equal("text/html", profile.ContentType);
            Assert.Contains(profile.Host, new[] { "docs.python.org", "developer.mozilla.org", "learn.microsoft.com",
                "ecma-international.org", "doc.rust-lang.org", "react.dev", "www.typescriptlang.org",
                "docs.unity3d.com" });
        });
    }

    [Fact]
    public void The_registry_serves_the_two_languages_it_has_been_given_and_no_other()
    {
        Assert.Equal([DocumentationLanguage.Python, DocumentationLanguage.CSharp, DocumentationLanguage.JavaScript,
            DocumentationLanguage.Rust, DocumentationLanguage.TypeScript],
            DocumentationSourceRegistry.Languages());
        var python = DocumentationSourceRegistry.For(DocumentationLanguage.Python, "3.13");
        var javascript = DocumentationSourceRegistry.For(DocumentationLanguage.JavaScript, "ES2024");
        var react = DocumentationSourceRegistry.For(DocumentationLanguage.JavaScript, "ES2024",
            DocumentationFramework.React, "19.3.1");
        var csharp = DocumentationSourceRegistry.For(DocumentationLanguage.CSharp, "12");
        var rust = DocumentationSourceRegistry.For(DocumentationLanguage.Rust, "1.83.0");
        var typescript = DocumentationSourceRegistry.For(DocumentationLanguage.TypeScript, "5.9");
        var unity = DocumentationSourceRegistry.For(DocumentationLanguage.CSharp, "12",
            DocumentationFramework.Unity, "6000.7.1f1");
        Assert.Equal(DocumentationSourceRegistry.All.Count,
            python.Count + javascript.Count + csharp.Count + rust.Count + typescript.Count +
            unity.Count - csharp.Count + 1);
        Assert.DoesNotContain(javascript, profile => profile.ProfileId == "react-best-practices");
        Assert.Contains(react, profile => profile.ProfileId == "react-best-practices");
        Assert.Equal("react.dev", DocumentationSourceRegistry.Find("react-best-practices").Host);
        Assert.DoesNotContain(DocumentationSourceRegistry.For(DocumentationLanguage.JavaScript, "ES2024",
            DocumentationFramework.React, "19.2.0"), profile => profile.Framework == DocumentationFramework.React);

        // Strongest authority first, so that a packet can keep the order the owner approved.
        foreach (var supported in new[] { python, javascript })
        {
            Assert.Equal([.. supported.Select(p => DocumentationTrust.Rank(p.Authority))],
                [.. supported.Select(p => DocumentationTrust.Rank(p.Authority)).Order()]);
        }

        Assert.Equal(DocumentationAuthority.NormativeReference, python[0].Authority);

        // MDN is not the specification, and the registry says so: ECMA-262 is normative for the
        // language, so every JavaScript profile ranks below one of Python's references.
        Assert.All(javascript.Where(profile => profile.Authority == DocumentationAuthority.ApprovedThirdParty), profile =>
            Assert.Equal(DocumentationAuthority.ApprovedThirdParty, profile.Authority));
        Assert.Equal(DocumentationAuthority.NormativeReference, javascript[0].Authority);
        Assert.True(DocumentationTrust.Rank(javascript.First(p => p.Host == "developer.mozilla.org").Authority) >
            DocumentationTrust.Rank(javascript[0].Authority));

        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.Python, "3.8"));
        Assert.NotEmpty(rust);
        Assert.Contains(typescript, profile => profile.ProfileId == "typescript-handbook");
        Assert.Equal("www.typescriptlang.org", DocumentationSourceRegistry.Find("typescript-handbook").Host);
        Assert.Equal(2, unity.Count - csharp.Count);
        Assert.Contains(unity, profile => profile.ProfileId == "unity-manual");
        Assert.Contains(unity, profile => profile.ProfileId == "unity-scripting-api");
        Assert.Equal("docs.unity3d.com", DocumentationSourceRegistry.Find("unity-manual").Host);
        Assert.DoesNotContain(DocumentationSourceRegistry.For(DocumentationLanguage.CSharp, "12",
            DocumentationFramework.Unity, "6000.0.2f1"), profile => profile.Framework == DocumentationFramework.Unity);
        Assert.DoesNotContain(DocumentationSourceRegistry.For(DocumentationLanguage.CSharp, "12",
            DocumentationFramework.Unity, "6000.0.1f1"), profile => profile.Framework == DocumentationFramework.Unity);
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.Python, "latest"));
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.Python, null));

        // An edition before the first the model accepts is served by nothing, and the Python version
        // form is not a JavaScript version: a language's versions are its own.
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.JavaScript, "ES2014"));
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.JavaScript, "3.13"));
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.Python, "ES2024"));
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.TypeScript, "ES2024"));
        Assert.Empty(DocumentationSourceRegistry.For(DocumentationLanguage.TypeScript, "latest"));
        Assert.DoesNotContain(DocumentationSourceRegistry.For(DocumentationLanguage.CSharp, "12",
            DocumentationFramework.Unity, "latest"), profile => profile.Framework == DocumentationFramework.Unity);
    }

    [Fact]
    public void The_mdn_profiles_read_one_locale_and_claim_no_edition_in_their_paths()
    {
        var reference = DocumentationSourceRegistry.Find("mdn-javascript-reference");
        Assert.Equal("developer.mozilla.org", reference.Host);
        Assert.Equal(["/en-US/docs/Web/JavaScript/"], reference.PathPrefixes);
        Assert.False(reference.VersionInPath);
        Assert.Equal(0, reference.VersionPathComponents);

        // The page address carries no edition, so a canonical address is the page itself, whatever
        // edition the owner says the project targets. The two agree on the address.
        const string at = "https://developer.mozilla.org/en-US/docs/Web/JavaScript/Reference/Global_Objects/Array/at";
        Assert.Equal(at, DocumentationPath.Canonical(reference, "ES2024", at));
        Assert.Equal(at, DocumentationPath.Canonical(reference, "ES2015", at));

        // Another locale is refused by the path rules, not by a judgement about its quality.
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(reference, "ES2024",
            "https://developer.mozilla.org/fr/docs/Web/JavaScript/Reference/Global_Objects/Array/at"));

        // And one MDN profile does not open the other's pages.
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(reference, "ES2024",
            "https://developer.mozilla.org/en-US/docs/Web/API/fetch"));
        Assert.Equal("https://developer.mozilla.org/en-US/docs/Web/API/fetch",
            DocumentationPath.Canonical(DocumentationSourceRegistry.Find("mdn-web-api"), "ES2024",
                "https://developer.mozilla.org/en-US/docs/Web/API/fetch"));
    }

    [Fact]
    public void A_profile_is_found_only_by_the_exact_id_it_was_reviewed_under()
    {
        var profile = DocumentationSourceRegistry.Find("python-library-reference");
        Assert.Equal(DocumentationAuthority.NormativeReference, profile.Authority);
        Assert.Equal(["/library/"], profile.PathPrefixes);
        Assert.Equal(ErrorCode.NotFound,
            Assert.Throws<DomainException>(() => DocumentationSourceRegistry.Find("python-library")).Error);
        Assert.Throws<DomainException>(() => DocumentationSourceRegistry.Find(null));
        Assert.Throws<DomainException>(() => DocumentationSourceRegistry.Find("PYTHON-LIBRARY-REFERENCE"));
    }

    [Fact]
    public void The_tutorial_and_the_reference_do_not_share_an_authority_level()
    {
        Assert.Equal(DocumentationAuthority.OfficialGuide,
            DocumentationSourceRegistry.Find("python-tutorial").Authority);
        Assert.Equal(DocumentationAuthority.NormativeReference,
            DocumentationSourceRegistry.Find("python-language-reference").Authority);
        Assert.Equal(DocumentationAuthority.OfficialEcosystem,
            DocumentationSourceRegistry.Find("python-using").Authority);
        Assert.True(DocumentationTrust.Disagreement(
            DocumentationSourceRegistry.Find("python-tutorial").Authority,
            DocumentationSourceRegistry.Find("python-language-reference").Authority));
    }

    [Fact]
    public void A_registry_profile_canonicalizes_a_real_documentation_address()
    {
        var profile = DocumentationSourceRegistry.Find("python-library-reference");
        const string url = "https://docs.python.org/3.13/library/csv.html";
        Assert.Equal(url, DocumentationPath.Canonical(profile, "3.13.1", url));
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(profile, "3.13.1",
            "https://docs.python.org/3.13/tutorial/inputoutput.html"));
    }

    [Fact]
    public void Unity_profiles_allow_only_the_reviewed_manual_and_scripting_api_paths()
    {
        var manual = DocumentationSourceRegistry.Find("unity-manual");
        var scripting = DocumentationSourceRegistry.Find("unity-scripting-api");
        const string manualUrl = "https://docs.unity3d.com/6000.7/Documentation/Manual/MonoBehaviour.html";
        const string scriptingUrl =
            "https://docs.unity3d.com/6000.7/Documentation/ScriptReference/MonoBehaviour.html";

        Assert.Equal(manualUrl, DocumentationPath.Canonical(manual, "12", manualUrl));
        Assert.Equal(scriptingUrl, DocumentationPath.Canonical(scripting, "12", scriptingUrl));
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(manual, "12", scriptingUrl));
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(manual, "12",
            "https://docs.unity3d.com/ja/6000.7/Documentation/Manual/MonoBehaviour.html"));
        Assert.Throws<DomainException>(() => DocumentationPath.Canonical(manual, "12",
            "https://docs.unity3d.com/6000.7/Documentation/Manual/MonoBehaviour.html?lang=en"));
    }
}
