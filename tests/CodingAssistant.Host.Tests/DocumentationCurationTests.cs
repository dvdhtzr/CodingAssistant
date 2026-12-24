using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// The owner's documentation curation over the real endpoints. The reader is a fixture in every test
/// but the first, which keeps the real one to show what an owner who has enabled nothing gets.
/// </summary>
public sealed class DocumentationCurationTests
{
    private const string Embedding = "nomic-embed-text:v1.5";
    private const string Csv = "https://docs.python.org/3.13/library/csv.html";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void WithEmbeddingModel(IServiceCollection services) =>
        services.AddSingleton<IModelCatalog>(new FixedCatalog([.. TestHost.InstalledModels, Embedding]));

    [Fact]
    public async Task Reading_is_refused_until_the_owner_has_enabled_it()
    {
        using var host = TestHost.Open(knowledgeEnabled: true);
        var project = await host.SeedProjectAsync();
        using var client = host.CreateAuthenticatedClient();

        var response = await client.PostAsJsonAsync($"/api/projects/{project.Id}/knowledge/documentation/read",
            new { profileId = "python-library-reference", version = "3.13", urls = new[] { Csv } }, Token);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("DOCUMENTATION_FETCH_DISABLED", await response.Content.ReadAsStringAsync(Token),
            StringComparison.Ordinal);

        // And the switch says so plainly, so the page can tell the owner rather than guess.
        var features = await client.GetFromJsonAsync<JsonElement>("/api/features", Token);
        Assert.False(features.GetProperty("documentationFetchEnabled").GetBoolean());
    }

    [Fact]
    public async Task The_profiles_on_offer_are_the_pinned_ones()
    {
        using var host = TestHost.Open(knowledgeEnabled: true, documentationFixture: true);
        var project = await host.SeedProjectAsync();
        using var client = host.CreateAuthenticatedClient();

        var profiles = await client.GetFromJsonAsync<JsonElement>(
            $"/api/projects/{project.Id}/knowledge/documentation/profiles", Token);

        Assert.Equal(DocumentationSourceRegistry.All.Count, profiles.GetArrayLength());
        Assert.All(profiles.EnumerateArray(), profile =>
        {
            Assert.Equal("docs.python.org", profile.GetProperty("host").GetString());
            Assert.Equal("Python", profile.GetProperty("language").GetString());
        });
    }

    [Fact]
    public async Task A_page_is_read_once_into_passages_the_owner_then_approves()
    {
        using var host = TestHost.Open(qualificationServices: WithEmbeddingModel, knowledgeEnabled: true,
            documentationFixture: true);
        host.Documentation.Pages[Csv] = DocumentationFixtures.Page(DocumentationFixtures.CsvLibrary);
        var project = await host.SeedProjectAsync();
        using var client = host.CreateAuthenticatedClient();
        var path = $"/api/projects/{project.Id}/knowledge/documentation";

        var read = await Read(client, path, Csv);
        Assert.True(read.GetProperty("passagesStaged").GetInt32() > 0);
        Assert.Equal(1, read.GetProperty("pagesRead").GetInt32());
        Assert.True(read.GetProperty("readEventSequence").GetInt64() > 0);

        // Reading the same unchanged page again stages nothing new.
        var again = await Read(client, path, Csv);
        Assert.Equal(0, again.GetProperty("passagesStaged").GetInt32());
        Assert.Equal(read.GetProperty("passagesStaged").GetInt32(), again.GetProperty("alreadyStaged").GetInt32());

        var list = await client.GetFromJsonAsync<JsonElement>(path + "/staged", Token);
        var staged = list.GetProperty("staged");
        Assert.Equal(read.GetProperty("passagesStaged").GetInt32(), staged.GetArrayLength());
        Assert.Equal(staged.GetArrayLength(), list.GetProperty("held").GetInt32());

        // Documentation draws on its own allowance, which the owner sees before they approve anything.
        var allowance = list.GetProperty("allowance");
        Assert.Equal("AuthoritativeDocumentation", allowance.GetProperty("origin").GetString());
        Assert.Equal(0, allowance.GetProperty("authorized").GetInt32());
        Assert.Equal(48, allowance.GetProperty("maximumAuthorized").GetInt32());
        Assert.Equal(256, allowance.GetProperty("maximumVersions").GetInt32());
        var passage = staged.EnumerateArray().First();
        Assert.Equal(Csv, passage.GetProperty("canonicalUrl").GetString());
        Assert.Equal("NormativeReference", passage.GetProperty("authority").GetString());
        Assert.Equal("3.13", passage.GetProperty("documentVersion").GetString());
        Assert.NotEmpty(passage.GetProperty("text").GetString()!);
        Assert.True(passage.GetProperty("bytes").GetInt32() <= KnowledgeSourceApproval.MaximumSourceBytes);

        var id = passage.GetProperty("id").GetString();
        var request = new
        {
            purposes = new[] { "Implementation" },
            model = Embedding,
            modelDigest = (string?)null,
            confirmation = (string?)null,
        };
        var preview = await client.PostAsJsonAsync($"{path}/staged/{id}/preview", request, Token);
        Assert.True(preview.IsSuccessStatusCode, await preview.Content.ReadAsStringAsync(Token));
        var previewed = await preview.Content.ReadFromJsonAsync<JsonElement>(Token);
        var confirmation = previewed.GetProperty("preview").GetProperty("confirmation").GetString();
        var digest = previewed.GetProperty("modelDigest").GetString();
        Assert.StartsWith("APPROVE KNOWLEDGE ", confirmation, StringComparison.Ordinal);

        // The owner's exact phrase, and nothing else, approves it.
        var wrong = await client.PostAsJsonAsync($"{path}/staged/{id}/approve",
            new { request.purposes, request.model, modelDigest = digest, confirmation = "APPROVE KNOWLEDGE nope" }, Token);
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);

        var approved = await client.PostAsJsonAsync($"{path}/staged/{id}/approve",
            new { request.purposes, request.model, modelDigest = digest, confirmation }, Token);
        approved.EnsureSuccessStatusCode();

        // It is now an ordinary approved source, with the address it came from recorded against it.
        var sources = await client.GetFromJsonAsync<JsonElement>($"/api/projects/{project.Id}/knowledge/sources", Token);
        var source = Assert.Single(sources.EnumerateArray(),
            entry => entry.GetProperty("title").GetString() == passage.GetProperty("title").GetString());
        Assert.Equal(1, source.GetProperty("version").GetInt32());

        // It names the host read that produced it, and that pointer was checked against the activity
        // row as it came back from the database, not against the event object that was staged. The
        // sequence is the first read's, not the second's, so the pointer binds the read it came from.
        var provenance = JsonDocument.Parse(source.GetProperty("provenanceJson").GetString()!).RootElement;
        var pointer = Assert.Single(provenance.GetProperty("evidence").EnumerateArray());
        Assert.Equal(read.GetProperty("readEventSequence").GetInt64(), pointer.GetProperty("sequence").GetInt64());
        Assert.NotEqual(again.GetProperty("readEventSequence").GetInt64(), pointer.GetProperty("sequence").GetInt64());

        // And the documentation allowance has moved by one, while the owner's own sixteen has not.
        var after = (await client.GetFromJsonAsync<JsonElement>(path + "/staged", Token))
            .GetProperty("allowance");
        Assert.Equal(1, after.GetProperty("authorized").GetInt32());
        Assert.Equal(48, after.GetProperty("maximumAuthorized").GetInt32());
    }

    [Fact]
    public async Task An_address_the_profile_does_not_cover_is_refused_and_nothing_is_staged()
    {
        using var host = TestHost.Open(knowledgeEnabled: true, documentationFixture: true);
        host.Documentation.Pages[Csv] = DocumentationFixtures.Page(DocumentationFixtures.CsvLibrary);
        var project = await host.SeedProjectAsync();
        using var client = host.CreateAuthenticatedClient();
        var path = $"/api/projects/{project.Id}/knowledge/documentation";

        foreach (var url in new[]
        {
            "https://example.com/3.13/library/csv.html",
            "https://docs.python.org/3.13/tutorial/inputoutput.html",
            "https://docs.python.org/3.13/library/csv.html?v=1",
        })
        {
            var refused = await client.PostAsJsonAsync(path + "/read",
                new { profileId = "python-library-reference", version = "3.13", urls = new[] { url } }, Token);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        Assert.DoesNotContain(host.Documentation.Requested,
            requested => !requested.Contains("/library/", StringComparison.Ordinal));
        var staged = await client.GetFromJsonAsync<JsonElement>(path + "/staged", Token);
        Assert.Equal(0, staged.GetProperty("staged").GetArrayLength());
    }

    [Fact]
    public async Task A_discarded_passage_leaves_staging_and_can_be_read_again()
    {
        using var host = TestHost.Open(knowledgeEnabled: true, documentationFixture: true);
        host.Documentation.Pages[Csv] = DocumentationFixtures.Page(DocumentationFixtures.CsvLibrary);
        var project = await host.SeedProjectAsync();
        using var client = host.CreateAuthenticatedClient();
        var path = $"/api/projects/{project.Id}/knowledge/documentation";

        await Read(client, path, Csv);
        var staged = (await client.GetFromJsonAsync<JsonElement>(path + "/staged", Token)).GetProperty("staged");
        var id = staged.EnumerateArray().First().GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{path}/staged/{id}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"{path}/staged/{id}", Token)).StatusCode);

        var left = (await client.GetFromJsonAsync<JsonElement>(path + "/staged", Token)).GetProperty("staged");
        Assert.Equal(staged.GetArrayLength() - 1, left.GetArrayLength());

        // What was discarded can be read again, because nothing pretends it is still held.
        var again = await Read(client, path, Csv);
        Assert.Equal(1, again.GetProperty("passagesStaged").GetInt32());
    }

    private static async Task<JsonElement> Read(HttpClient client, string path, params string[] urls)
    {
        var response = await client.PostAsJsonAsync(path + "/read",
            new { profileId = "python-library-reference", version = "3.13", urls }, Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(Token);
    }
}
