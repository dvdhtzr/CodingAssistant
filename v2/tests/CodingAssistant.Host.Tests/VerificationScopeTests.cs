using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests(TestHost host) : IClassFixture<TestHost>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Field(JsonElement value, string name) => value.GetProperty(name).GetString()!;

    private async Task<(ProjectId Project, string Run, string Lease)> SeedAsync(bool proven = true, string html = "<!doctype html><html><body><h1>Notes</h1></body></html>",
        IReadOnlyList<EngineeringFileChange>? extraFiles = null, bool separateAssignments = false,
        ImplementationOutline? outline = null, string? sourceModel = null)
    {
        var project = await host.SeedProjectAsync();
        var now = DateTimeOffset.UtcNow;
        var interview = PlanningScenario.ApprovedInterview(project.Id, now);
        var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
        if (outline is null)
        {
            PlanningScenario.ApprovedPlan(planning, now);
        }
        else
        {
            PlanningScenario.Approved(planning, now);
            var spec = planning.Specification!;
            var plan = planning.ProposePlan(0, spec.Version, spec.Sha256, planning.Architecture.Sha256, PlanningScenario.Model, outline, now);
            planning.ApprovePlan(plan.Revision, plan.PlanSha256, "APPROVE " + plan.PlanSha256, now);
        }

        var engineerModel = sourceModel ?? PlanningScenario.Model;
        var factory = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var context = await factory.CreateDbContextAsync(Token))
        {
            context.AddRange(interview.Added);
            context.AddRange(planning.Added);
            await context.SaveChangesAsync(Token);
        }

        var store = host.Services.GetRequiredService<Application.Engineering.IEngineeringStore>();
        var admitted = await store.AdmitAsync(project.Id, a => Task.FromResult(
            EngineeringRunState.Admit(a.Planning, engineerModel, now)), Token);
        string firstLease = "";
        foreach (var (item, ordinal) in planning.LatestPlan!.Outline.Tasks.Select((item, ordinal) => (item, ordinal)))
        {
            var snapshot = await store.LoadAsync(project.Id, admitted.Run.Id, Token);
            var response = Sha256Hex.Of("response:" + item.Id).Value;
            var lease = InferenceLease.Start(project.Id, AgentRole.SoftwareEngineer,
                EngineeringRunState.ReferenceFor(admitted.Run.Id, item.Id), snapshot.SourceFingerprint(), engineerModel, now);
            lease.Observe(new ResponseObservation(Sha256Hex.Of("model").Value, Sha256Hex.Of("model").Value, response));
            lease.Finish(InferenceLeaseState.ResponseAccepted, now);
            await using (var context = await factory.CreateDbContextAsync(Token))
            {
                context.InferenceLeases.Add(lease);
                await context.SaveChangesAsync(Token);
            }

            if (firstLease.Length == 0)
            {
                firstLease = lease.Id;
            }

            var additions = separateAssignments
                ? ordinal == 0 ? Array.Empty<EngineeringFileChange>() : (extraFiles ?? []).ToArray()
                : (extraFiles ?? []).Skip(ordinal * 2).Take(2).ToArray();
            await store.UpdateAsync(project.Id, admitted.Run.Id, (state, _) =>
            {
                state.StartTask(item.Id, now);
                state.CompleteTask(item.Id, new EngineeringChangeSet("Save exact fixture source.",
                    separateAssignments && ordinal > 0 ? additions :
                        [new EngineeringFileChange("index.html", "Browser entry", html), .. additions], []), now, proven ? response : null);
                return (true, (AtlasLedgerEntry?)null);
            }, Token);
        }

        await store.UpdateAsync(project.Id, admitted.Run.Id, (state, _) =>
        {
            state.Finish(true, null, now);
            return (true, (AtlasLedgerEntry?)null);
        }, Token);
        return (project.Id, admitted.Run.Id, firstLease);
    }

    private static string Url(ProjectId project, string run) => $"/api/projects/{project}/engineering-runs/{run}/verification-scope";

    [Fact]
    public async Task Current_complete_source_has_stable_non_executable_scope_and_lineage()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var url = Url(project, run);
        var first = await client.GetFromJsonAsync<JsonElement>(url, Token);
        var second = await client.GetFromJsonAsync<JsonElement>(url, Token);
        Assert.Equal("SCOPE_CANDIDATE", Field(first, "status"));
        Assert.Equal("GENERATED_NOT_TESTED", Field(first, "verificationStatus"));
        Assert.False(first.GetProperty("executionEnabled").GetBoolean());
        Assert.True(Sha256Hex.IsValid(Field(first, "scopeSha256")));
        Assert.True(Sha256Hex.IsValid(Field(first, "lineageSha256")));
        Assert.Equal(Field(first, "scopeSha256"), Field(second, "scopeSha256"));
        Assert.Equal(Field(first, "lineageSha256"), Field(second, "lineageSha256"));
        Assert.Equal(Field(first, "reviewBindingSha256"), Field(second, "reviewBindingSha256"));
        Assert.Empty(first.GetProperty("blockers").EnumerateArray());
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url, Token)).StatusCode);
        var other = await host.SeedProjectAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(Url(other.Id, run), Token)).StatusCode);
    }

    private Task<VerificationSource> ReadSourceAsync(ProjectId project, string run) =>
        host.Services.GetRequiredService<IEngineeringVerificationReader>().ReadAsync(project, run, Token);

    [Fact]
    public async Task Archive_contains_exact_utf8_bytes_in_ordinal_order_and_fixed_metadata()
    {
        var (project, run, _) = await SeedAsync(
            html: "<!doctype html><html><head><link rel=\"stylesheet\" href=\"z.css\"></head><body>café<script src=\"A.js\"></script></body></html>",
            extraFiles:
            [
                new EngineeringFileChange("z.css", "Styles", "body { color: black; }"),
                new EngineeringFileChange("A.js", "Script", "console.log('你好');"),
            ]);
        var source = await ReadSourceAsync(project, run);
        var scope = StaticWebVerificationScope.Preview(source);
        Assert.Equal("SCOPE_CANDIDATE", scope.Status);
        var archive = StaticWebSourceArchive.Build(source, scope.ReviewBindingSha256!);
        var bytes = archive.CopyBytes();
        var again = StaticWebSourceArchive.Build(await ReadSourceAsync(project, run), scope.ReviewBindingSha256!);
        Assert.Equal(bytes, again.CopyBytes());
        Assert.Equal(Sha256Hex.Of(bytes).Value, archive.ArchiveSha256);
        // Independent ZIP32 reference vector generated with Python struct/zlib and verified using zipfile.
        Assert.Equal("57b931a08d66bbf37e15ac6fb45cac0740d5ac1b7226757ddaf4486f21edff46", archive.ArchiveSha256);
        Assert.Equal(scope.SourceFingerprint, archive.SourceFingerprint);
        Assert.Equal(scope.ScopeSha256, archive.ScopeSha256);
        Assert.Equal(scope.LineageSha256, archive.LineageSha256);
        Assert.Equal(scope.ReviewBindingSha256, archive.ReviewBindingSha256);
        Assert.False(archive.ExecutionEnabled);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.Equal(new[] { "A.js", "index.html", "z.css" }, zip.Entries.Select(e => e.FullName).ToArray());
        foreach (var entry in zip.Entries)
        {
            Assert.Equal(new DateTime(2000, 1, 1), entry.LastWriteTime.DateTime);
            Assert.Equal(entry.Length, entry.CompressedLength);
            using var stream = entry.Open();
            using var data = new MemoryStream();
            stream.CopyTo(data);
            var saved = source.State.Sources.Single(f => f.Path == entry.FullName);
            Assert.Equal(Encoding.UTF8.GetBytes(saved.Content), data.ToArray());
            Assert.Equal(saved.Sha256, Sha256Hex.Of(data.ToArray()).Value);
        }

        bytes[0] ^= 0xff;
        Assert.Equal(again.CopyBytes(), archive.CopyBytes());
    }

    [Fact]
    public async Task Changed_lineage_keeps_archive_bytes_but_invalidates_previous_review_binding()
    {
        var (project, run, lease) = await SeedAsync();
        var source = await ReadSourceAsync(project, run);
        var firstScope = StaticWebVerificationScope.Preview(source);
        var first = StaticWebSourceArchive.Build(source, firstScope.ReviewBindingSha256!);
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("archive lineage change").Value), Token);
        }

        var current = await ReadSourceAsync(project, run);
        Assert.Equal(ErrorCode.SourceScopeChanged, Assert.Throws<DomainException>(() =>
            StaticWebSourceArchive.Build(current, first.ReviewBindingSha256)).Error);
        var second = StaticWebSourceArchive.Build(current, StaticWebVerificationScope.Preview(current).ReviewBindingSha256!);
        Assert.Equal(first.CopyBytes(), second.CopyBytes());
        Assert.Equal(first.ArchiveSha256, second.ArchiveSha256);
        Assert.NotEqual(first.BindingSha256, second.BindingSha256);
    }

    [Fact]
    public async Task Archive_refuses_missing_lineage_stale_selection_and_changed_source_bytes()
    {
        var (project, run, _) = await SeedAsync();
        var source = await ReadSourceAsync(project, run);
        var scope = StaticWebVerificationScope.Preview(source);
        var expected = scope.ReviewBindingSha256!;
        Assert.Throws<DomainException>(() => StaticWebSourceArchive.Build(source, ""));
        Assert.Throws<DomainException>(() => StaticWebSourceArchive.Build(source with { LatestSource = false }, expected));
        Assert.Throws<DomainException>(() => StaticWebSourceArchive.Build(source with { LineageSha256 = null }, expected));
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.EngineeringRunFiles.Where(f => f.RunId == run).ExecuteUpdateAsync(
                setters => setters.SetProperty(f => f.Content, "changed without digest"), Token);
        }

        var corrupt = await ReadSourceAsync(project, run);
        Assert.Throws<DomainException>(() => StaticWebSourceArchive.Build(corrupt, expected));
    }

    [Theory]
    [InlineData("foo.bar.js", "console.log('test');")]
    [InlineData("foo.bar/app.js", "console.log('test');")]
    [InlineData("con.js", "console.log('test');")]
    [InlineData("foo/aux/app.js", "console.log('test');")]
    [InlineData("app.js", "\uFEFFconsole.log('test');")]
    public async Task Archive_rejects_paths_or_utf8_that_legacy_consumer_cannot_safely_preserve(string path, string content)
    {
        var (project, run, _) = await SeedAsync(
            html: $"<!doctype html><html><body><script src=\"{path}\"></script></body></html>",
            extraFiles: [new EngineeringFileChange(path, "Script", content)]);
        var source = await ReadSourceAsync(project, run);
        var scope = StaticWebVerificationScope.Preview(source);
        Assert.Equal("SCOPE_CANDIDATE", scope.Status);
        Assert.Throws<DomainException>(() => StaticWebSourceArchive.Build(source, scope.ReviewBindingSha256!));
    }

    [Fact]
    public async Task Archive_rejects_case_aliased_directories_even_when_manifest_is_unique()
    {
        var (project, run, _) = await SeedAsync(
            html: "<!doctype html><html><body><script src=\"Assets/a.js\"></script><script src=\"assets/b.js\"></script></body></html>",
            extraFiles:
            [
                new EngineeringFileChange("Assets/a.js", "Script", "console.log('a');"),
                new EngineeringFileChange("assets/b.js", "Script", "console.log('b');"),
            ]);
        var source = await ReadSourceAsync(project, run);
        var scope = StaticWebVerificationScope.Preview(source);
        Assert.Equal("SCOPE_CANDIDATE", scope.Status);
        Assert.Throws<DomainException>(() => StaticWebSourceArchive.Build(source, scope.ReviewBindingSha256!));
    }

    [Fact]
    public async Task Archive_refuses_total_utf8_bounds_even_when_character_counts_are_acceptable()
    {
        var content = "/*" + new string('漢', 15000) + "*/";
        var (project, run, _) = await SeedAsync(extraFiles:
            Enumerable.Range(1, 4).Select(i => new EngineeringFileChange($"style-{i}.css", "Styles", content)).ToArray());
        var source = await ReadSourceAsync(project, run);
        var scope = StaticWebVerificationScope.Preview(source);
        Assert.Contains("SOURCE_TOTAL_BOUNDS_INVALID", scope.Blockers);
        Assert.Throws<DomainException>(() => StaticWebSourceArchive.Build(source, ""));
    }

    [Fact]
    public async Task Evaluation_input_derives_all_exact_criteria_from_the_approved_plan()
    {
        var (project, run, _) = await SeedAsync();
        var source = await ReadSourceAsync(project, run);
        var input = EvaluationPlanningInput.Capture(source, StaticWebVerificationScope.Preview(source).ReviewBindingSha256!);
        Assert.Equal(new[] { "note-storage:1", "notes-page:1" }, input.Criteria.Select(c => c.Id).ToArray());
        Assert.Equal(new[] { "Notes survive a page reload", "The page lists saved notes" },
            input.Criteria.Select(c => c.Text).ToArray());
        Assert.Equal(input.BindingSha256, EvaluationPlanningInput.Capture(source, input.Archive.ReviewBindingSha256).BindingSha256);
        Assert.True(Sha256Hex.IsValid(input.CriteriaSha256));
        Assert.False(input.ExecutionEnabled);
    }

    [Fact]
    public async Task Changed_stored_outline_cannot_reuse_approved_plan_hash()
    {
        var (project, run, _) = await SeedAsync();
        var source = await ReadSourceAsync(project, run);
        var expected = StaticWebVerificationScope.Preview(source).ReviewBindingSha256!;
        var plan = source.State.Planning.LatestPlan!;
        var changed = plan.OutlineJson.Replace("The page lists saved notes", "The page deletes all notes", StringComparison.Ordinal);
        Assert.NotEqual(plan.OutlineJson, changed);
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE implementation_plans SET outline_json = {changed} WHERE project_id = {project.Value}", Token);
        }

        var corrupt = await ReadSourceAsync(project, run);
        Assert.Throws<DomainException>(() => EvaluationPlanningInput.Capture(corrupt, expected));
    }

    [Fact]
    public async Task Evaluation_input_is_bound_to_lineage_and_rejects_old_selection()
    {
        var (project, run, lease) = await SeedAsync();
        var source = await ReadSourceAsync(project, run);
        var first = EvaluationPlanningInput.Capture(source, StaticWebVerificationScope.Preview(source).ReviewBindingSha256!);
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("changed evaluation evidence").Value), Token);
        }

        var current = await ReadSourceAsync(project, run);
        Assert.Throws<DomainException>(() => EvaluationPlanningInput.Capture(current, first.Archive.ReviewBindingSha256));
        var second = EvaluationPlanningInput.Capture(current, StaticWebVerificationScope.Preview(current).ReviewBindingSha256!);
        Assert.Equal(first.CriteriaSha256, second.CriteriaSha256);
        Assert.Equal(first.Archive.ArchiveSha256, second.Archive.ArchiveSha256);
        Assert.NotEqual(first.BindingSha256, second.BindingSha256);
    }

    [Fact]
    public async Task Unproven_writes_never_get_a_scope_digest()
    {
        var (project, run, _) = await SeedAsync(proven: false);
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Equal("BLOCKED", Field(scope, "status"));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_LINEAGE_INCOMPLETE");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("scopeSha256").ValueKind);
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Accepted_response_change_changes_lineage_and_review_binding_not_source()
    {
        var (project, run, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var url = Url(project, run);
        var first = await client.GetFromJsonAsync<JsonElement>(url, Token);
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("changed response").Value), Token);
        }

        var second = await client.GetFromJsonAsync<JsonElement>(url, Token);
        Assert.Equal("SCOPE_CANDIDATE", Field(second, "status"));
        Assert.Equal(Field(first, "sourceFingerprint"), Field(second, "sourceFingerprint"));
        Assert.Equal(Field(first, "scopeSha256"), Field(second, "scopeSha256"));
        Assert.NotEqual(Field(first, "lineageSha256"), Field(second, "lineageSha256"));
        Assert.NotEqual(Field(first, "reviewBindingSha256"), Field(second, "reviewBindingSha256"));
    }

    [Fact]
    public async Task Changed_source_bytes_invalidate_scope_even_when_saved_hash_is_unchanged()
    {
        var (project, run, _) = await SeedAsync();
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.EngineeringRunFiles.Where(f => f.RunId == run).ExecuteUpdateAsync(
                setters => setters.SetProperty(f => f.Content, "<!doctype html><html><body>Changed</body></html>"), Token);
        }

        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Equal("BLOCKED", Field(scope, "status"));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_FILE_HASH_MISMATCH");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Later_run_blocks_old_scope_and_running_run_cannot_be_a_candidate()
    {
        var (project, run, _) = await SeedAsync();
        var store = host.Services.GetRequiredService<Application.Engineering.IEngineeringStore>();
        var next = await store.AdmitAsync(project, a => Task.FromResult(
            EngineeringRunState.Admit(a.Planning, PlanningScenario.Model, DateTimeOffset.UtcNow.AddMinutes(1))), Token);
        using var client = host.CreateAuthenticatedClient();
        var old = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var running = await client.GetFromJsonAsync<JsonElement>(Url(project, next.Run.Id), Token);
        Assert.Contains(old.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_NOT_LATEST");
        Assert.Contains(running.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_NOT_COMPLETE");
        Assert.Equal(JsonValueKind.Null, old.GetProperty("scopeSha256").ValueKind);
        Assert.Equal(JsonValueKind.Null, running.GetProperty("scopeSha256").ValueKind);
    }
    [Theory]
    [InlineData("../outside.html", "UNSAFE_OR_DUPLICATE_FILE_PATH")]
    [InlineData("program.cs", "SOURCE_EXTENSION_OUT_OF_PROFILE")]
    [InlineData("other.html", "MISSING_ROOT_INDEX_HTML")]
    public async Task Mutated_file_paths_cannot_enter_scope(string path, string blocker)
    {
        var (project, run, _) = await SeedAsync();
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE engineering_run_files SET path = {path} WHERE run_id = {run}", Token);
        }

        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Equal("BLOCKED", Field(scope, "status"));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == blocker);
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Complete_proven_source_with_preflight_findings_is_blocked()
    {
        var (project, run, _) = await SeedAsync(html: "<!doctype html><html><body><script src=\"missing.js\"></script></body></html>");
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.True(Sha256Hex.IsValid(Field(scope, "lineageSha256")));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "STATIC_SOURCE_PREFLIGHT_HAS_FINDINGS");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Superseded_plan_blocks_an_otherwise_complete_scope()
    {
        var (project, run, _) = await SeedAsync();
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE implementation_plans SET status = 'Superseded' WHERE project_id = {project.Value}", Token);
        }

        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "APPROVED_PLAN_MISMATCH");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Smoke_consent_requires_exact_scope_lineage_and_isolation_but_cannot_dispatch()
    {
        var (project, run, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var url = $"/api/projects/{project}/engineering-runs/{run}/source-smoke";
        var scopeHash = Field(scope, "scopeSha256");
        var reviewHash = Field(scope, "reviewBindingSha256");
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync(url,
            new { scopeSha256 = scopeHash, reviewBindingSha256 = reviewHash, acceptContainerOnlyBrowserSandbox = true }, Token)).StatusCode);
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url,
            new { scopeSha256 = scopeHash, reviewBindingSha256 = reviewHash }, Token),
            HttpStatusCode.Conflict, "SMOKE_ISOLATION_ACK_REQUIRED");
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url,
            new { scopeSha256 = new string('0', 64), reviewBindingSha256 = reviewHash, acceptContainerOnlyBrowserSandbox = true }, Token),
            HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url,
            new { scopeSha256 = scopeHash, acceptContainerOnlyBrowserSandbox = true }, Token),
            HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        var request = new
        {
            scopeSha256 = scopeHash,
            reviewBindingSha256 = reviewHash,
            acceptContainerOnlyBrowserSandbox = true,
            executionEnabled = true,
            verified = true,
        };
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url, request, Token),
            HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url, request, Token),
            HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        Assert.False(await context.Jobs.AnyAsync(j => j.ProjectId == project, Token));
        Assert.Equal(2, await context.InferenceLeases.CountAsync(l => l.ProjectId == project, Token));
        Assert.Equal(1, await context.EngineeringRuns.CountAsync(r => r.ProjectId == project, Token));
        await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
            setters => setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("new response").Value), Token);
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url, request, Token),
            HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
    }

    [Fact]
    public async Task Unproven_or_nonlatest_source_cannot_receive_smoke_consent()
    {
        var (project, run, _) = await SeedAsync(proven: false);
        using var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{project}/engineering-runs/{run}/source-smoke";
        var request = new
        {
            scopeSha256 = new string('a', 64),
            reviewBindingSha256 = new string('b', 64),
            acceptContainerOnlyBrowserSandbox = true,
        };
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(url, request, Token),
            HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        var other = await host.SeedProjectAsync();
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync($"/api/projects/{other.Id}/engineering-runs/{run}/source-smoke", request, Token),
            HttpStatusCode.NotFound, "NOT_FOUND");

        var (validProject, validRun, _) = await SeedAsync();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(validProject, validRun), Token);
        var store = host.Services.GetRequiredService<Application.Engineering.IEngineeringStore>();
        var next = await store.AdmitAsync(validProject, a => Task.FromResult(
            EngineeringRunState.Admit(a.Planning, PlanningScenario.Model, DateTimeOffset.UtcNow.AddMinutes(1))), Token);
        var validRequest = new
        {
            scopeSha256 = Field(scope, "scopeSha256"),
            reviewBindingSha256 = Field(scope, "reviewBindingSha256"),
            acceptContainerOnlyBrowserSandbox = true,
        };
        foreach (var id in new[] { validRun, next.Run.Id })
        {
            await PlanningEndpointTests.Refused(await client.PostAsJsonAsync($"/api/projects/{validProject}/engineering-runs/{id}/source-smoke", validRequest, Token),
                HttpStatusCode.Conflict, "SOURCE_SCOPE_CHANGED");
        }
    }

    private static SourceSmokePins FixturePins() => new("sha256:" + new string('a', 64),
        new string('b', 64), new string('c', 64), 1);

    private static SourceSmokeAdmission Admission(JsonElement scope, string? requestId = null) =>
        new(requestId ?? HexId.New(), Field(scope, "scopeSha256"), Field(scope, "reviewBindingSha256"), true, FixturePins());

    private static string SmokeReport(SourceSmokePins pins)
    {
        var checks = new Dictionary<string, bool>
        {
            ["exact_source_hashes"] = true,
            ["non_root"] = true,
            ["no_host_mounts"] = true,
            ["root_write_denied"] = true,
            ["network_denied"] = true,
            ["javascript_syntax"] = true,
            ["local_assets_linked"] = true,
            ["browser_rendered"] = true,
            ["source_integrity_unchanged"] = true,
        };
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "OWNER_INVOKED_DOCKER_SOURCE_SMOKE",
            recordedAtUtc = "2026-12-02T12:00:00Z",
            imageTag = "fixture",
            imageId = pins.ImageId,
            archiveSha256 = pins.ArchiveSha256,
            sourceSha256 = pins.RunnerSourceSha256,
            sourceFiles = pins.SourceFiles,
            status = "SMOKE_PASS_NOT_VERIFIED",
            generatedArtifactVerified = false,
            independentFunctionalVerification = false,
            browserSandbox = "DISABLED_CONTAINER_ONLY",
            passed = 9,
            required = 9,
            containerRemoved = true,
            reason = (string?)null,
            checks,
            modelInvoked = false,
            dockerNetwork = "none",
            hostMounts = 0,
            runtimeProfileQualified = false,
        });
    }

    private static SourceSmokeObservation Observation(SourceSmokeReceiptView item, SourceSmokePins pins) =>
        new(item.Id, item.ReviewBindingSha256, pins, true, 0, SmokeReport(pins));

    private static string EvidenceUrl(ProjectId project, string run) =>
        $"/api/projects/{project}/engineering-runs/{run}/source-smoke-evidence";

    [Fact]
    public async Task Smoke_receipt_replay_is_single_use_and_cross_project_rebinding_is_denied()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var admission = Admission(scope);
        var store = host.Services.GetRequiredService<ISourceSmokeEvidenceStore>();
        var first = await store.ReserveAsync(project, run, admission, Token);
        var replay = await store.ReserveAsync(project, run, admission, Token);
        Assert.True(first.Created);
        Assert.False(replay.Created);
        Assert.Equal(first.Receipt.Id, replay.Receipt.Id);
        Assert.False(replay.Receipt.Verified);
        Assert.Equal("Running", replay.Receipt.State);
        var changedPins = admission with { Pins = admission.Pins with { ArchiveSha256 = new string('e', 64) } };
        Assert.Equal(ErrorCode.IdempotencyConflict, (await Assert.ThrowsAsync<DomainException>(() =>
            store.ReserveAsync(project, run, changedPins, Token))).Error);
        var busy = await Assert.ThrowsAsync<DomainException>(() => store.ReserveAsync(project, run, Admission(scope), Token));
        Assert.Equal(ErrorCode.SmokeBusy, busy.Error);
        var (other, otherRun, _) = await SeedAsync();
        var otherScope = await client.GetFromJsonAsync<JsonElement>(Url(other, otherRun), Token);
        var conflict = await Assert.ThrowsAsync<DomainException>(() => store.ReserveAsync(other, otherRun,
            Admission(otherScope, admission.RequestId), Token));
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.Error);
        var rows = await client.GetFromJsonAsync<JsonElement>(EvidenceUrl(project, run), Token);
        Assert.Single(rows.EnumerateArray());
        using var anonymous = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(EvidenceUrl(project, run), Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(EvidenceUrl(other, run), Token)).StatusCode);
    }

    [Fact]
    public async Task Smoke_report_is_bound_to_observed_attempt_and_pins_and_never_verified()
    {
        var (project, run, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var admission = Admission(scope);
        var store = host.Services.GetRequiredService<ISourceSmokeEvidenceStore>();
        var item = (await store.ReserveAsync(project, run, admission, Token)).Receipt;
        var observation = Observation(item, admission.Pins);
        var wrong = await Assert.ThrowsAsync<DomainException>(() => store.RecordAsync(project, item.Id,
            observation with { ReceiptId = HexId.New() }, Token));
        Assert.Equal(ErrorCode.SmokeEvidenceMismatch, wrong.Error);
        var wrongImage = await Assert.ThrowsAsync<DomainException>(() => store.RecordAsync(project, item.Id,
            observation with { Pins = admission.Pins with { ImageId = "sha256:" + new string('d', 64) } }, Token));
        Assert.Equal(ErrorCode.SmokeEvidenceMismatch, wrongImage.Error);
        Assert.Equal(ErrorCode.SmokeEvidenceMismatch, (await Assert.ThrowsAsync<DomainException>(() =>
            store.RecordAsync(project, item.Id, observation with { ReviewBindingSha256 = new string('e', 64) }, Token))).Error);
        Assert.Equal(ErrorCode.NotFound, (await Assert.ThrowsAsync<DomainException>(() =>
            store.RecordAsync(ProjectId.New(), item.Id, observation, Token))).Error);
        var recorded = await store.RecordAsync(project, item.Id, observation, Token);
        Assert.Equal("Recorded", recorded.State);
        Assert.Equal("SMOKE_PASS_NOT_VERIFIED", recorded.Report!.Status);
        Assert.True(recorded.Current);
        Assert.False(recorded.Verified);
        Assert.Equal(ErrorCode.InvalidState, (await Assert.ThrowsAsync<DomainException>(() =>
            store.RecordAsync(project, item.Id, observation, Token))).Error);
        var rows = await client.GetFromJsonAsync<JsonElement>(EvidenceUrl(project, run), Token);
        var saved = Assert.Single(rows.EnumerateArray());
        Assert.Equal(item.Id, Field(saved, "id"));
        Assert.Equal(admission.Pins.ImageId, Field(saved.GetProperty("pins"), "imageId"));
        Assert.False(saved.GetProperty("verified").GetBoolean());
        Assert.True(saved.GetProperty("current").GetBoolean());

        await using var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token);
        await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
            setters => setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("changed provenance").Value), Token);
        rows = await client.GetFromJsonAsync<JsonElement>(EvidenceUrl(project, run), Token);
        saved = Assert.Single(rows.EnumerateArray());
        Assert.False(saved.GetProperty("current").GetBoolean());
        Assert.Equal("SMOKE_PASS_NOT_VERIFIED", Field(saved.GetProperty("report"), "status"));
    }

    [Theory]
    [InlineData("imageId")]
    [InlineData("archiveSha256")]
    [InlineData("sourceSha256")]
    [InlineData("sourceFiles")]
    [InlineData("cleanup")]
    [InlineData("exitCode")]
    [InlineData("compact")]
    public async Task Mismatched_report_metadata_or_unobserved_cleanup_cannot_record_a_pass(string field)
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var admission = Admission(scope);
        var store = host.Services.GetRequiredService<ISourceSmokeEvidenceStore>();
        var item = (await store.ReserveAsync(project, run, admission, Token)).Receipt;
        var observation = Observation(item, admission.Pins);
        var report = JsonNode.Parse(observation.ReportJson)!.AsObject();
        if (field == "cleanup")
        {
            observation = observation with { CleanupConfirmed = false };
        }
        else if (field == "exitCode")
        {
            observation = observation with { ExitCode = 2 };
        }
        else if (field == "compact")
        {
            foreach (var metadata in new[] { "schemaVersion", "kind", "recordedAtUtc", "imageTag", "imageId", "archiveSha256",
                "sourceSha256", "sourceFiles", "modelInvoked", "dockerNetwork", "hostMounts", "runtimeProfileQualified" })
            {
                report.Remove(metadata);
            }

            observation = observation with { ReportJson = report.ToJsonString() };
        }
        else
        {
            report[field] = field == "sourceFiles" ? JsonValue.Create(2) :
                JsonValue.Create(field == "imageId" ? "sha256:" + new string('d', 64) : new string('d', 64));
            observation = observation with { ReportJson = report.ToJsonString() };
        }

        var saved = await store.RecordAsync(project, item.Id, observation, Token);
        Assert.Equal("BLOCKED", saved.Report!.Status);
        Assert.False(saved.Verified);
        Assert.False(saved.Report.ContainerRemoved);
        if (field == "cleanup")
        {
            Assert.False(saved.CleanupConfirmed);
            Assert.Equal(ErrorCode.SmokeBusy, (await Assert.ThrowsAsync<DomainException>(() =>
                store.ReserveAsync(project, run, Admission(scope), Token))).Error);
        }
    }

    [Fact]
    public async Task Restart_interrupts_unfinished_smoke_without_replay_or_late_completion()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var admission = Admission(scope);
        var store = host.Services.GetRequiredService<ISourceSmokeEvidenceStore>();
        var item = (await store.ReserveAsync(project, run, admission, Token)).Receipt;
        await store.RecoverAsync(Token);
        await store.RecoverAsync(Token);
        var replay = await store.ReserveAsync(project, run, admission, Token);
        Assert.False(replay.Created);
        Assert.Equal("Interrupted", replay.Receipt.State);
        Assert.Null(replay.Receipt.Report);
        Assert.False(replay.Receipt.Current);
        Assert.False(replay.Receipt.Verified);
        Assert.Equal(ErrorCode.InvalidState, (await Assert.ThrowsAsync<DomainException>(() =>
            store.RecordAsync(project, item.Id, Observation(item, admission.Pins), Token))).Error);
        Assert.Equal(ErrorCode.SmokeBusy, (await Assert.ThrowsAsync<DomainException>(() =>
            store.ReserveAsync(project, run, Admission(scope), Token))).Error);
    }

    [Fact]
    public async Task Confirmed_cleanup_does_not_block_a_fresh_reservation_for_the_same_project()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var admission = Admission(scope);
        var store = host.Services.GetRequiredService<ISourceSmokeEvidenceStore>();
        var item = (await store.ReserveAsync(project, run, admission, Token)).Receipt;
        var observation = Observation(item, admission.Pins);
        Assert.True(observation.CleanupConfirmed);
        var recorded = await store.RecordAsync(project, item.Id, observation, Token);
        Assert.True(recorded.CleanupConfirmed);
        // A new admission after confirmed cleanup must not hit SmokeBusy.
        var fresh = await store.ReserveAsync(project, run, Admission(scope), Token);
        Assert.True(fresh.Created);
    }

    [Fact]
    public async Task Stale_scope_cannot_reserve_and_stale_completion_remains_historical()
    {
        var (project, run, lease) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        var admission = Admission(scope);
        var store = host.Services.GetRequiredService<ISourceSmokeEvidenceStore>();
        var item = (await store.ReserveAsync(project, run, admission, Token)).Receipt;
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.InferenceLeases.Where(l => l.Id == lease).ExecuteUpdateAsync(
                setters => setters.SetProperty(l => l.ResponseSha256, Sha256Hex.Of("changed provenance").Value), Token);
        }

        var recorded = await store.RecordAsync(project, item.Id, Observation(item, admission.Pins), Token);
        Assert.False(recorded.Current);
        Assert.False(recorded.Verified);
        Assert.Equal(ErrorCode.SourceScopeChanged, (await Assert.ThrowsAsync<DomainException>(() =>
            store.ReserveAsync(project, run, Admission(scope), Token))).Error);
    }

    [Fact]
    public async Task Production_smoke_post_cannot_create_evidence_even_with_exact_consent()
    {
        var (project, run, _) = await SeedAsync();
        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        await PlanningEndpointTests.Refused(await client.PostAsJsonAsync(
            $"/api/projects/{project}/engineering-runs/{run}/source-smoke",
            new
            {
                scopeSha256 = Field(scope, "scopeSha256"),
                reviewBindingSha256 = Field(scope, "reviewBindingSha256"),
                acceptContainerOnlyBrowserSandbox = true,
                report = SmokeReport(FixturePins()),
            }, Token), HttpStatusCode.ServiceUnavailable, "EXECUTION_UNAVAILABLE");
        var rows = await client.GetFromJsonAsync<JsonElement>(EvidenceUrl(project, run), Token);
        Assert.Empty(rows.EnumerateArray());
    }

    [Fact]
    public async Task Write_with_wrong_before_source_cannot_produce_lineage_digest()
    {
        var (project, run, _) = await SeedAsync();
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.EngineeringSourceWrites.Where(w => w.RunId == run)
                .ExecuteUpdateAsync(setters => setters.SetProperty(w => w.BeforeSourceSha256, new string('0', 64)), Token);
        }

        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Equal("BLOCKED", Field(scope, "status"));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_LINEAGE_INCOMPLETE");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }

    [Fact]
    public async Task Write_without_provenance_record_cannot_produce_lineage_digest()
    {
        var (project, run, _) = await SeedAsync();
        await using (var context = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
        {
            await context.EngineeringSourceProvenance.Where(p => p.RunId == run).ExecuteDeleteAsync(Token);
        }

        using var client = host.CreateAuthenticatedClient();
        var scope = await client.GetFromJsonAsync<JsonElement>(Url(project, run), Token);
        Assert.Equal("BLOCKED", Field(scope, "status"));
        Assert.Contains(scope.GetProperty("blockers").EnumerateArray(), b => b.GetString() == "SOURCE_LINEAGE_INCOMPLETE");
        Assert.Equal(JsonValueKind.Null, scope.GetProperty("reviewBindingSha256").ValueKind);
    }
}
