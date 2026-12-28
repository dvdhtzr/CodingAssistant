using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Tests.Shared;

namespace CodingAssistant.Application.Tests;

/// <summary>
/// Selection reads records the owner approved earlier, under whatever rules were in force then. One
/// record it can no longer read must not stop the rest of a project's documentation from grounding
/// anything: it is skipped by name, and the run goes on.
/// </summary>
public sealed class DocumentationSelectionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private const string Model = "nomic-embed-text:v1.5";

    private readonly FakeProjectStore _projects = new();
    private readonly FakeActivityWriter _activity = new();
    private readonly Project _project;

    public DocumentationSelectionServiceTests() =>
        _project = _projects.Add(Project.Create(HexId.New(), "Notes", "Build offline notes", Now));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_record_selection_can_no_longer_read_is_skipped_and_the_rest_still_ground_the_run()
    {
        var readable = Approved("https://docs.python.org/3.13/library/csv.html", DocumentationFixtures.CsvLibrary);

        // A record written under a rule the owner has since narrowed: documentation with no pointer to
        // the read that produced it, which the evidence amendment now refuses. Nothing writes this
        // today; what matters is that reading it back is survivable.
        var stale = Approved("https://docs.python.org/3.13/library/pathlib.html",
            DocumentationFixtures.InstructionBearing) with
        {
            SourceId = "stale-source",
        };
        var without = Regex.Replace(stale.ProvenanceJson!, "\"evidence\":\\[[^\\]]*\\]", "\"evidence\":[]");
        Assert.NotEqual(stale.ProvenanceJson, without);
        stale = stale with { ProvenanceJson = without };
        Assert.Throws<DomainException>(() => KnowledgeCuration.Read(without));

        var view = await Service(stale, readable).SelectAsync(_project.Id, DocumentationLanguage.Python, "3.13",
            KnowledgePurpose.Implementation, 4, Token);

        // The readable one still grounds the run, and the other is named as skipped rather than
        // taking the whole selection down with it.
        Assert.Equal(readable.SourceId, Assert.Single(view.Chosen).SourceId);
        var skipped = Assert.Single(view.Skipped);
        Assert.Equal("stale-source", skipped.SourceId);
        Assert.Equal(DocumentationSelectionService.Unreadable, skipped.Reason);
        Assert.False(view.Empty);
        Assert.Single(_activity.Activity);

        var payload = JsonDocument.Parse(Assert.Single(_activity.Activity).PayloadJson).RootElement;
        var chosen = Assert.Single(payload.GetProperty("chosen").EnumerateArray());
        var provenance = KnowledgeCuration.Read(readable.ProvenanceJson!);
        Assert.Equal(readable.ApprovalSha256, chosen.GetProperty("ApprovalSha256").GetString());
        Assert.Equal(provenance.SnapshotSha256, chosen.GetProperty("SnapshotSha256").GetString());
        Assert.DoesNotContain("Reader objects", payload.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_framework_selection_keeps_only_the_exact_framework_profile()
    {
        var selected = await Service(ReactApproved()).SelectAsync(_project.Id, DocumentationLanguage.JavaScript,
            "ES2022", KnowledgePurpose.Implementation, 4, Token, DocumentationFramework.React, "19.3.1");

        var choice = Assert.Single(selected.Chosen);
        Assert.Equal("https://react.dev/learn/", choice.CanonicalUrl);
        Assert.False(selected.Empty);
        Assert.Equal("React", selected.Framework);
        Assert.Equal("19.3.1", selected.FrameworkVersion);
        var payload = JsonDocument.Parse(Assert.Single(_activity.Activity).PayloadJson).RootElement;
        Assert.Equal("React", payload.GetProperty("framework").GetString());
        Assert.Equal("19.3.1", payload.GetProperty("frameworkVersion").GetString());
    }

    [Fact]
    public async Task A_typescript_selection_accepts_the_exact_handbook_version_and_refuses_an_older_target()
    {
        var approved = TypeScriptApproved();
        var exact = await Service(approved).SelectAsync(_project.Id, DocumentationLanguage.TypeScript, "5.9",
            KnowledgePurpose.Implementation, 4, Token);

        var choice = Assert.Single(exact.Chosen);
        Assert.True(choice.ExactVersion);
        Assert.Equal("typescript-handbook", choice.ProfileId);
        Assert.Equal("5.9", choice.DocumentVersion);

        var older = await Service(approved).SelectAsync(_project.Id, DocumentationLanguage.TypeScript, "5.8",
            KnowledgePurpose.Implementation, 4, Token);
        Assert.Empty(older.Chosen);
        Assert.Equal(DocumentationSelection.NewerThanTarget, Assert.Single(older.Skipped).Reason);
    }

    [Fact]
    public async Task Unity_selection_keeps_the_CSharp_language_layer_and_exact_editor_profile()
    {
        var selected = await Service(UnityApproved()).SelectAsync(_project.Id, DocumentationLanguage.CSharp,
            "12", KnowledgePurpose.Implementation, 4, Token, DocumentationFramework.Unity, "6000.7.1f1");

        var choice = Assert.Single(selected.Chosen);
        Assert.Equal("https://docs.unity3d.com/6000.7/Documentation/Manual/", choice.CanonicalUrl);
        Assert.Equal("Unity", selected.Framework);
        Assert.Equal("6000.7.1f1", selected.FrameworkVersion);
        var payload = JsonDocument.Parse(Assert.Single(_activity.Activity).PayloadJson).RootElement;
        Assert.Equal("Unity", payload.GetProperty("framework").GetString());
        Assert.Equal("6000.7.1f1", payload.GetProperty("frameworkVersion").GetString());
    }

    private DocumentationSelectionService Service(params KnowledgeSourceSummary[] approved) =>
        new(new ListingSourceStore(approved), _activity,
            new ProjectService(_projects, TimeProvider.System), TimeProvider.System);

    /// <summary>A source as it stands after the owner approved one passage of a real page.</summary>
    private KnowledgeSourceSummary Approved(string url, string html)
    {
        var profile = DocumentationSourceRegistry.Find("python-library-reference");
        var excerpt = DocumentationPage.Excerpts(DocumentationFixtures.Page(html))[0];
        var snapshot = DocumentationPage.Snapshots(profile, "3.13", url, "3.13", [excerpt], Now,
            DocumentationCacheStatus.Fetched, Now)[0];
        var staged = StagedDocumentation.Stage(HexId.New(), _project.Id, profile, snapshot, excerpt, 7,
            Sha256Hex.Of("read event").Value, Now);
        var draft = DocumentationApproval.Draft(staged, profile, [KnowledgePurpose.Implementation], Model,
            Sha256Hex.Of("model").Value, Now);
        return new KnowledgeSourceSummary(DocumentationApproval.SourceId(staged), 1, draft.Title,
            Sha256Hex.Of(draft.Text).Value, Sha256Hex.Of("approval").Value, Model,
            Sha256Hex.Of("model").Value, Now, Authorized: true, KnowledgeIndexState.Published.ToString(),
            Sha256Hex.Of("index").Value, KnowledgeCuration.Serialize(draft.Provenance!));
    }

    private KnowledgeSourceSummary ReactApproved()
    {
        var profile = DocumentationSourceRegistry.Find("react-best-practices");
        const string url = "https://react.dev/learn/";
        var excerpt = DocumentationPage.Excerpts(DocumentationFixtures.Page(DocumentationFixtures.ArrayAt))[0];
        var snapshot = DocumentationPage.Snapshots(profile, "ES2022", url, "19.3.1", [excerpt], Now,
            DocumentationCacheStatus.Fetched, Now)[0];
        var staged = StagedDocumentation.Stage(HexId.New(), _project.Id, profile, snapshot, excerpt, 7,
            Sha256Hex.Of("read event").Value, Now);
        var draft = DocumentationApproval.Draft(staged, profile, [KnowledgePurpose.Implementation], Model,
            Sha256Hex.Of("model").Value, Now);
        return new KnowledgeSourceSummary(DocumentationApproval.SourceId(staged), 1, draft.Title,
            Sha256Hex.Of(draft.Text).Value, Sha256Hex.Of("approval").Value, Model,
            Sha256Hex.Of("model").Value, Now, Authorized: true, KnowledgeIndexState.Published.ToString(),
            Sha256Hex.Of("index").Value, KnowledgeCuration.Serialize(draft.Provenance!));
    }

    private KnowledgeSourceSummary TypeScriptApproved()
    {
        var profile = DocumentationSourceRegistry.Find("typescript-handbook");
        const string url = "https://www.typescriptlang.org/docs/handbook/2/mapped-types.html";
        var excerpt = DocumentationPage.Excerpts(DocumentationFixtures.Page(DocumentationFixtures.TypeScriptMappedTypes))[0];
        var snapshot = DocumentationPage.Snapshots(profile, "5.9", url, "5.9", [excerpt], Now,
            DocumentationCacheStatus.Fetched, Now)[0];
        var staged = StagedDocumentation.Stage(HexId.New(), _project.Id, profile, snapshot, excerpt, 7,
            Sha256Hex.Of("read event").Value, Now);
        var draft = DocumentationApproval.Draft(staged, profile, [KnowledgePurpose.Implementation], Model,
            Sha256Hex.Of("model").Value, Now);
        return new KnowledgeSourceSummary(DocumentationApproval.SourceId(staged), 1, draft.Title,
            Sha256Hex.Of(draft.Text).Value, Sha256Hex.Of("approval").Value, Model,
            Sha256Hex.Of("model").Value, Now, Authorized: true, KnowledgeIndexState.Published.ToString(),
            Sha256Hex.Of("index").Value, KnowledgeCuration.Serialize(draft.Provenance!));
    }

    private KnowledgeSourceSummary UnityApproved()
    {
        var profile = DocumentationSourceRegistry.Find("unity-manual");
        const string url = "https://docs.unity3d.com/6000.7/Documentation/Manual/";
        var excerpt = DocumentationPage.Excerpts(DocumentationFixtures.Page(DocumentationFixtures.ArrayAt))[0];
        var snapshot = DocumentationPage.Snapshots(profile, "12", url, "6000.7.1f1", [excerpt], Now,
            DocumentationCacheStatus.Fetched, Now)[0];
        var staged = StagedDocumentation.Stage(HexId.New(), _project.Id, profile, snapshot, excerpt, 7,
            Sha256Hex.Of("read event").Value, Now);
        var draft = DocumentationApproval.Draft(staged, profile, [KnowledgePurpose.Implementation], Model,
            Sha256Hex.Of("model").Value, Now);
        return new KnowledgeSourceSummary(DocumentationApproval.SourceId(staged), 1, draft.Title,
            Sha256Hex.Of(draft.Text).Value, Sha256Hex.Of("approval").Value, Model,
            Sha256Hex.Of("model").Value, Now, Authorized: true, KnowledgeIndexState.Published.ToString(),
            Sha256Hex.Of("index").Value, KnowledgeCuration.Serialize(draft.Provenance!));
    }

    /// <summary>Only listing is used by selection; the rest of the store is not its business.</summary>
    private sealed class ListingSourceStore(IReadOnlyList<KnowledgeSourceSummary> approved) : IKnowledgeSourceStore
    {
        public Task<IReadOnlyList<KnowledgeSourceSummary>> ListAsync(ProjectId projectId,
            CancellationToken cancellation) => Task.FromResult(approved);

        public Task<KnowledgeSourceSummary> ApproveAsync(KnowledgeSourceDraft draft, string? confirmation,
            CancellationToken cancellation) => throw new NotSupportedException();

        public Task<KnowledgeSourceAllowance> AllowanceAsync(ProjectId projectId, KnowledgeOrigin origin,
            CancellationToken cancellation) => throw new NotSupportedException();

        public Task<KnowledgeSourceVersion> RequireCurrentAsync(ProjectId projectId, string sourceId, int version,
            string approvalSha256, CancellationToken cancellation) => throw new NotSupportedException();

        public Task RevokeAsync(ProjectId projectId, string sourceId, int version, string approvalSha256,
            string? confirmation, CancellationToken cancellation) => throw new NotSupportedException();
    }
}
