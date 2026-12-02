using System.Net;
using CodingAssistant.Application.Activity;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Infrastructure.Ollama;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class UpgradeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task V0_database_upgrades_with_its_data_made_valid()
    {
        var directory = Path.Combine(Path.GetTempPath(), "ca-v2-upgrade-" + Guid.NewGuid().ToString("N"));
        await using var services = new ServiceCollection().AddInfrastructure(directory).BuildServiceProvider();
        try
        {
            services.GetRequiredService<SqliteDatabase>().EnsurePrivateStorage();
            var contexts = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
            await using (var context = await contexts.CreateDbContextAsync(Token))
            {
                await context.GetService<IMigrator>().MigrateAsync("InitialV0", Token);
                // Two V0 projects: both would get the same empty request ID without the data fix.
                await context.Database.ExecuteSqlRawAsync("""
                    INSERT INTO projects (id, title, objective, created_utc, revision) VALUES
                        ('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'One', 'Objective', '2026-12-01T00:00:00.0000000Z', 1),
                        ('bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb', 'Two', 'Objective', '2026-12-01T00:00:01.0000000Z', 1);
                    INSERT INTO activity_events (project_id, kind, payload_json, created_utc) VALUES
                        ('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'job.queued', '{{}}', '2026-12-01T00:00:02.0000000Z'),
                        ('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'job.succeeded', '{{}}', '2026-12-01T00:00:03.0000000Z');
                    """, Token);
            }

            await using (var context = await contexts.CreateDbContextAsync(Token))
            {
                await SqliteDatabase.MigrateAsync(context, Token);
            }

            var project = await services.GetRequiredService<IProjectStore>()
                .FindAsync(new ProjectId("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"), Token);
            var activity = await services.GetRequiredService<IActivityReader>()
                .ReadAfterAsync(project!.Id, 0, 10, null, Token);

            Assert.Equal(project.Id.Value, project.RequestId);
            Assert.Equal(["JobQueued", "JobSucceeded"], activity.Select(a => a.Kind));
            Assert.All(activity, a => Assert.Equal((ActivityActor.Host, ActivityCategory.System), (a.Actor, a.Category)));
            Assert.Equal("Background job succeeded", activity[1].Label);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }
}

public sealed class V1StoreTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private const string Model = "qwen2.5-coder:14b";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<Project> NewProjectAsync()
    {
        var project = Project.Create(HexId.New(), "Project", "Objective", DateTimeOffset.UtcNow);
        Assert.True(await db.Get<IProjectStore>().TryAddAsync(project, Token));
        return project;
    }

    [Fact]
    public async Task Duplicate_request_id_is_reported_not_thrown()
    {
        var project = await NewProjectAsync();

        var duplicate = Project.Create(project.RequestId, "Other", "Objective", DateTimeOffset.UtcNow);

        Assert.False(await db.Get<IProjectStore>().TryAddAsync(duplicate, Token));
    }

    [Fact]
    public async Task Projects_list_newest_first()
    {
        var older = await NewProjectAsync();
        await Task.Delay(5, Token);
        var newer = await NewProjectAsync();

        var listed = await db.Get<IProjectStore>().ListAsync(100, Token);

        Assert.True(listed.ToList().FindIndex(p => p.Id == newer.Id) < listed.ToList().FindIndex(p => p.Id == older.Id));
    }

    [Fact]
    public async Task Role_model_choice_is_replaced_and_cleared()
    {
        var project = await NewProjectAsync();
        var store = db.Get<IRoleModelStore>();

        await store.SetAsync(AgentRoleModel.Choose(project.Id, AgentRole.QaEngineer, "first:7b", DateTimeOffset.UtcNow), Token);
        await store.SetAsync(AgentRoleModel.Choose(project.Id, AgentRole.QaEngineer, "second:7b", DateTimeOffset.UtcNow), Token);
        var replaced = await store.ListAsync(project.Id, Token);
        await store.ClearAsync(project.Id, AgentRole.QaEngineer, Token);

        Assert.Equal("second:7b", Assert.Single(replaced).Model);
        Assert.Empty(await store.ListAsync(project.Id, Token));
    }

    [Fact]
    public async Task Lease_finishes_once_and_records_activity_atomically()
    {
        var project = await NewProjectAsync();
        var store = db.Get<IInferenceLeaseStore>();
        var lease = InferenceLease.Start(project.Id, AgentRole.TechnicalLead, "job-1", null, Model, DateTimeOffset.UtcNow);
        await store.StartAsync(lease, Event(project.Id, "OllamaRequestStarted"), Token);

        lease.Finish(InferenceLeaseState.ResponseAccepted, DateTimeOffset.UtcNow);
        var first = await store.FinishAsync(lease, Event(project.Id, "OllamaResponseAccepted"), Token);
        var second = await store.FinishAsync(lease, Event(project.Id, "OllamaRequestStopped"), Token);

        var saved = Assert.Single(await store.ListAsync(project.Id, 10, Token));
        var kinds = (await db.Get<IActivityReader>().ReadAfterAsync(project.Id, 0, 10, null, Token)).Select(a => a.Kind);
        Assert.True(first);
        Assert.False(second);
        Assert.Equal(InferenceLeaseState.ResponseAccepted, saved.State);
        Assert.NotNull(saved.FinishedUtc);
        Assert.Equal(["OllamaRequestStarted", "OllamaResponseAccepted"], kinds);
    }

    [Fact]
    public async Task Restart_recovery_interrupts_active_leases_with_an_event()
    {
        var project = await NewProjectAsync();
        var store = db.Get<IInferenceLeaseStore>();
        var lease = InferenceLease.Start(project.Id, AgentRole.SoftwareEngineer, "run-9", null, Model, DateTimeOffset.UtcNow);
        await store.StartAsync(lease, Event(project.Id, "OllamaRequestStarted"), Token);

        await store.InterruptActiveAsync(DateTimeOffset.UtcNow, Token);

        Assert.Equal(InferenceLeaseState.Interrupted, Assert.Single(await store.ListAsync(project.Id, 10, Token)).State);
        var last = (await db.Get<IActivityReader>().ReadAfterAsync(project.Id, 0, 10, null, Token))[^1];
        Assert.Equal(("OllamaRequestInterrupted", ActivityActor.SoftwareEngineer, lease.Id), (last.Kind, last.Actor, last.ReferenceId));
    }

    [Fact]
    public async Task Activity_can_be_filtered_by_category()
    {
        var project = await NewProjectAsync();
        var writer = db.Get<IActivityWriter>();
        await writer.AppendAsync(Event(project.Id, "OllamaRequestStarted"), Token);
        await writer.AppendAsync(Event(project.Id, "OllamaRequestStopped"), Token);

        var diagnostics = await db.Get<IActivityReader>()
            .ReadAfterAsync(project.Id, 0, 10, ActivityCategory.Diagnostics, Token);

        Assert.Equal("OllamaRequestStopped", Assert.Single(diagnostics).Kind);
    }

    private static ActivityEvent Event(ProjectId project, string kind) =>
        ActivityEvent.Create(project, kind, DateTimeOffset.UtcNow, new ActivityDetails(Model: Model));
}

public sealed class OllamaCatalogTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void Only_downloaded_local_models_are_listed()
    {
        var models = OllamaModelCatalog.ParseTags("""
            {"models":[
              {"name":"qwen2.5-coder:14b","size":9000000000},
              {"name":"gpt-oss:120b-cloud","size":1},
              {"name":"no-size:7b"},
              {"name":"zero:7b","size":0},
              {"name":"bad name","size":5},
              {"name":"a-model:1b","size":5}
            ]}
            """);

        Assert.Equal(["a-model:1b", "qwen2.5-coder:14b"], models);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"models":"x"}""")]
    public void Malformed_responses_mean_the_local_model_server_is_unavailable(string json)
    {
        var error = Assert.Throws<DomainException>(() => OllamaModelCatalog.ParseTags(json));

        Assert.Equal(ErrorCode.LocalModelUnavailable, error.Error);
    }

    [Fact]
    public async Task Catalog_calls_only_the_loopback_tags_endpoint()
    {
        var handler = new RecordingHandler(HttpStatusCode.OK, """{"models":[{"name":"m:1b","size":1}]}""");

        var models = await new OllamaModelCatalog(handler).ListAsync(Token);

        Assert.Equal(["m:1b"], models);
        Assert.Equal(new Uri("http://127.0.0.1:11434/api/tags"), handler.Requested);
    }

    [Fact]
    public async Task Non_success_status_is_reported_as_unavailable()
    {
        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new OllamaModelCatalog(new RecordingHandler(HttpStatusCode.InternalServerError, "")).ListAsync(Token));

        Assert.Equal(ErrorCode.LocalModelUnavailable, error.Error);
    }

    private sealed class RecordingHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public Uri? Requested { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }
}
