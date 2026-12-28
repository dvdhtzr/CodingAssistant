using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Capabilities;
using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Coordination;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Discovery;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Domain.Review;
using CodingAssistant.Domain.Skills;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using CodingAssistant.Tests.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Infrastructure.Tests;

/// <summary>A migrated database in a fresh private temporary directory.</summary>
public sealed class TestDatabase : IAsyncLifetime
{
    private readonly ServiceProvider _services;

    public TestDatabase()
    {
        Directory = Path.Combine(Path.GetTempPath(), "ca-v2-db-" + Guid.NewGuid().ToString("N"));
        _services = new ServiceCollection().AddInfrastructure(Directory).BuildServiceProvider();
    }

    public string Directory { get; }

    public SqliteDatabase Database => _services.GetRequiredService<SqliteDatabase>();

    public IDbContextFactory<AppDbContext> Contexts => _services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    public T Get<T>()
        where T : notnull => _services.GetRequiredService<T>();

    public async ValueTask InitializeAsync()
    {
        Database.EnsurePrivateStorage();
        await using var context = await Contexts.CreateDbContextAsync();
        await SqliteDatabase.MigrateAsync(context, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (System.IO.Directory.Exists(Directory))
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
    }
}

public sealed class StorageTests
{
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_database_needs_a_data_directory(string directory) =>
        Assert.Throws<InvalidOperationException>(() => new SqliteDatabase(directory));

    [Fact]
    public async Task Storage_is_owner_private()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permission bits; Windows_storage_is_owner_private covers Windows.");
            return;
        }

        await using var db = new TestDatabase();
        await db.InitializeAsync();

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(db.Directory));
        Assert.Equal(UnixFileMode.None,
            File.GetUnixFileMode(db.Database.FilePath) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    [Fact]
    public async Task Windows_storage_is_owner_private()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows access rules; Storage_is_owner_private covers Unix.");
            return;
        }

        await using var db = new TestDatabase();
        await db.InitializeAsync();
        var directory = new DirectoryInfo(db.Directory);
        var file = new FileInfo(db.Database.FilePath);

        Assert.True(directory.GetAccessControl().AreAccessRulesProtected);
        AssertOnlyOwnerSystemAndAdministrators(directory.GetAccessControl());
        AssertOnlyOwnerSystemAndAdministrators(file.GetAccessControl());

        // Not inherited by the files, so only the directory check can refuse it.
        var everyone = new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.Read, AccessControlType.Allow);
        var shared = directory.GetAccessControl();
        shared.AddAccessRule(everyone);
        directory.SetAccessControl(shared);
        var refused = Assert.Throws<InvalidOperationException>(db.Database.EnsurePrivateStorage);
        Assert.Contains("unexpected Windows identity", refused.Message, StringComparison.Ordinal);

        shared.RemoveAccessRule(everyone);
        directory.SetAccessControl(shared);
        db.Database.EnsurePrivateStorage();

        var sharedFile = file.GetAccessControl();
        sharedFile.AddAccessRule(everyone);
        file.SetAccessControl(sharedFile);
        refused = Assert.Throws<InvalidOperationException>(db.Database.ValidateFiles);
        Assert.Contains("unexpected Windows identity", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Redirected_data_directory_is_refused()
    {
        var target = System.IO.Directory.CreateTempSubdirectory("ca-v2-target-").FullName;
        var link = Path.Combine(Path.GetTempPath(), "ca-v2-link-" + Guid.NewGuid().ToString("N"));
        var kept = Path.Combine(target, "kept.txt");
        File.WriteAllText(kept, "kept");
        try
        {
            CreateDirectoryLink(link, target);
            var refused = Assert.Throws<InvalidOperationException>(
                () => new SqliteDatabase(link).EnsurePrivateStorage());
            Assert.Contains("redirected", refused.Message, StringComparison.Ordinal);

            // Not recursive: this removes the link only.
            System.IO.Directory.Delete(link);
            Assert.Equal("kept", File.ReadAllText(kept));
        }
        finally
        {
            if (System.IO.Directory.Exists(link))
            {
                System.IO.Directory.Delete(link);
            }

            System.IO.Directory.Delete(target, recursive: true);
        }
    }

    [Fact]
    public async Task Database_uses_its_own_v2_file()
    {
        await using var db = new TestDatabase();
        await db.InitializeAsync();

        Assert.Equal("codingassistant-v2.db", Path.GetFileName(db.Database.FilePath));
        Assert.True(File.Exists(db.Database.FilePath));
    }

    [SupportedOSPlatform("windows")]
    private static void AssertOnlyOwnerSystemAndAdministrators(FileSystemSecurity security)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var expected = new[]
        {
            identity.User!.Value,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value,
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value,
        };
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToArray();
        Assert.All(rules, rule => Assert.Equal(AccessControlType.Allow, rule.AccessControlType));
        Assert.Equal(expected.Order(StringComparer.Ordinal),
            rules.Select(rule => rule.IdentityReference.Value).Distinct().Order(StringComparer.Ordinal));
    }

    /// <summary>A symbolic link needs extra rights on Windows; a directory junction does not.</summary>
    private static void CreateDirectoryLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            System.IO.Directory.CreateSymbolicLink(link, target);
            return;
        }

        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = $"/d /c mklink /J \"{link}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }
}

public sealed class KnowledgeEvaluationPersistenceTests
{
    [Fact]
    public async Task Evaluation_report_is_durable_idempotent_and_digest_bound()
    {
        await using var db = new TestDatabase();
        await db.InitializeAsync();
        var corpus = KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus();
        var scores = corpus.Cases.Select(subject => KnowledgeEvaluationScoring.Score(subject,
            subject.RelevantChunkKeys.Count == 0
                ? []
                : [new KnowledgeEvaluationHit(subject.RelevantChunkKeys[0], subject.Language, subject.Version,
                    subject.Authority, 100, subject.Framework, subject.FrameworkVersion)])).ToArray();
        var report = KnowledgeEvaluationReport.Compose(corpus, scores, new string('a', 32),
            DateTimeOffset.UtcNow);
        var store = db.Get<IKnowledgeEvaluationStore>();

        var first = await store.SaveAsync(report, CancellationToken.None);
        var repeated = await store.SaveAsync(report, CancellationToken.None);
        var read = await store.FindAsync(report.ReportId, CancellationToken.None);

        Assert.Equal(report.Digest(), first.Digest());
        Assert.Equal(first.Digest(), repeated.Digest());
        Assert.NotNull(read);
        Assert.Equal(report.Digest(), read!.Digest());
        Assert.Throws<DomainException>(() => store.SaveAsync(report with
        {
            Scores = scores.Select((score, index) => index == 0 ? score with { PrecisionAtK = .5d } : score).ToArray(),
        }, CancellationToken.None).GetAwaiter().GetResult());
    }
}

public sealed class KnowledgeEvaluationPairPlanPersistenceTests
{
    [Fact]
    public async Task Pair_plan_approval_is_exact_idempotent_and_durable()
    {
        await using var db = new TestDatabase();
        await db.InitializeAsync();
        var corpus = KnowledgeEvaluationCorpusCatalog.LoadFrozenLanguageExpertCorpus();
        var plan = new KnowledgeEvaluationPairPlan(new string('a', 32), corpus.Digest(), corpus.Revision,
            new string('b', 64), "Use only approved documentation.", 4_000,
            corpus.Cases.Select(subject => subject.CaseId).ToArray()).Require(corpus);
        var store = db.Get<IKnowledgeEvaluationPairPlanStore>();

        var draft = await store.SaveDraftAsync(plan, CancellationToken.None);
        Assert.Equal("Draft", draft.State);
        await Assert.ThrowsAsync<DomainException>(() => store.ApproveAsync(plan.PlanId, "wrong",
            DateTimeOffset.UtcNow, CancellationToken.None));
        var approved = await store.ApproveAsync(plan.PlanId, plan.Confirmation(),
            DateTimeOffset.UtcNow, CancellationToken.None);
        var repeated = await store.ApproveAsync(plan.PlanId, "ignored after approval",
            DateTimeOffset.UtcNow, CancellationToken.None);
        var read = await store.FindAsync(plan.PlanId, CancellationToken.None);

        Assert.Equal("Approved", approved.State);
        Assert.Equal(approved.Plan.Digest(), repeated.Plan.Digest());
        Assert.NotNull(read);
        Assert.Equal("Approved", read!.State);
        Assert.NotNull(read.ApprovedUtc);
    }
}

public sealed class SchemaTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task All_migrations_are_applied()
    {
        await using var context = await db.Contexts.CreateDbContextAsync(Token);

        Assert.Empty(await context.Database.GetPendingMigrationsAsync(Token));
    }

    [Fact]
    public async Task Job_state_check_constraint_rejects_unknown_states()
    {
        await using var context = await db.Contexts.CreateDbContextAsync(Token);

        var error = await Assert.ThrowsAsync<SqliteException>(() => context.Database.ExecuteSqlRawAsync("""
            INSERT INTO jobs (id, kind, payload_json, state, attempt, max_attempts, created_utc, updated_utc)
            VALUES ('aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'k', '{{}}', 'Exploded', 0, 1, 'x', 'x')
            """, Token));
        Assert.Contains("CHECK", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Foreign_keys_are_enforced()
    {
        await using var context = await db.Contexts.CreateDbContextAsync(Token);
        context.ActivityEvents.Add(ActivityEvent.Create(ProjectId.New(), "JobQueued", DateTimeOffset.UtcNow));

        await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync(Token));
    }

    [Fact]
    public void Every_reference_to_a_project_cascades_on_delete()
    {
        using var context = db.Contexts.CreateDbContext();
        var projectReferences = context.Model.GetEntityTypes()
            .SelectMany(entity => entity.GetForeignKeys())
            .Where(key => key.PrincipalEntityType.ClrType == typeof(Project))
            .ToList();

        Assert.NotEmpty(projectReferences);
        Assert.All(projectReferences, key => Assert.Equal(DeleteBehavior.Cascade, key.DeleteBehavior));
    }

    [Fact]
    public async Task Deleting_a_project_leaves_no_rows_behind_and_keeps_other_projects()
    {
        var now = DateTimeOffset.UtcNow;
        var doomed = Project.Create(HexId.New(), "Doomed", "objective", now);
        var kept = Project.Create(HexId.New(), "Kept", "objective", now);
        var nativeProposals = new Dictionary<ProjectId, string>();
        var coordinationGrants = new Dictionary<ProjectId, string>();
        var coordinationIntents = new Dictionary<ProjectId, string>();
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.AddRange(doomed, kept);
            foreach (var project in new[] { doomed, kept })
            {
                context.Jobs.Add(Job.Create("k", project.Id, "{}", null, 1, now));
                context.ActivityEvents.Add(ActivityEvent.Create(project.Id, "JobQueued", now));
                // Schema-only synthetic encrypted envelope; no production capture or consent.
                var recording = RecordingPolicy.Restore(project.Id, 1, RecordingLevel.Detailed);
                context.ObservatoryPolicies.Add(new ObservatoryPolicyRow(recording));
                var capture = new CaptureIdentity(project.Id, HexId.New(), HexId.New(), 1, null, 1,
                    recording.Level, CaptureClassification.Context, now, now.AddDays(7), false, false, 1);
                context.ObservatoryCaptureMetadata.Add(new ObservatoryCaptureMetadataRow(capture));
                context.ObservatoryCaptures.Add(new ObservatoryCaptureRow(capture,
                    new ObservatoryEncryptedCapture(new byte[11].Append((byte)(project.Id == doomed.Id ? 1 : 2)).ToArray(), [1], new byte[16])));
                var knowledgeDraft = new KnowledgeSourceDraft(project.Id, HexId.New(), 0, null,
                    "Fixture knowledge", "Schema-only knowledge fixture.", "nomic-embed-text:v1.5", Sha256Hex.Of("embedding").Value);
                var mcp = new McpFixtureGrant(project.Id, HexId.New(), AgentRole.SoftwareEngineer,
                    McpFixtureGrant.QualificationPurpose, 5197, "qwen3.5:9b", Sha256Hex.Of("fixture-model").Value);
                context.McpCapabilityGrants.Add(McpCapabilityGrant.Approve(mcp, mcp.Confirmation(), now));
                context.KnowledgeSources.Add(KnowledgeSourceVersion.Approve(knowledgeDraft,
                    KnowledgeSourceApproval.Preview(knowledgeDraft).Confirmation, now));
                context.DocumentationStaging.Add(StagedPage(project.Id, now));
                context.AgentRoleModels.Add(AgentRoleModel.Choose(project.Id, AgentRole.TechnicalLead, "qwen2.5-coder:14b", now));
                context.InferenceLeases.Add(InferenceLease.Start(project.Id, AgentRole.TechnicalLead, "ref", null,
                    "qwen2.5-coder:14b", now));
                var interview = PlanningScenario.ApprovedInterview(project.Id, now, Domain.Drafts.TaskAgentContract.QualifiedModel);
                context.AddRange(interview.Added);
                var planning = new PlanningState(project.Id, interview.ApprovedSpecification, [], []);
                var plan = PlanningScenario.ApprovedPlan(planning, now);
                context.AddRange(planning.Added);
                // Schema-only approved grant and reserved intent: populate both the
                // direct project cascade and the indirect project/grant cascade.
                CoordinationModel[] pins = [.. CoordinationOperations.ModelRoles(CoordinationPhase.SourceAndReview)
                    .Select(role => new CoordinationModel(role, PlanningScenario.Model, Sha256Hex.Of(role.ToString()).Value))];
                var coordinationGrant = CoordinationGrant.Propose(new(1, project.Id.Value, HexId.New(), 1,
                    CoordinationPhase.SourceAndReview, CoordinationPlanning.CaptureBaseline(project, interview, planning, null),
                    [.. CoordinationOperations.For(CoordinationPhase.SourceAndReview)], pins,
                    CoordinationGrantBinding.OrdinaryContext, now, now.AddHours(1)));
                coordinationGrant.Approve(1, coordinationGrant.BindingSha256,
                    "APPROVE COORDINATION " + coordinationGrant.BindingSha256, now);
                var sourceAdmission = Sha256Hex.Of("schema-only source admission").Value;
                var coordinationJob = Job.Create("engineering.run", project.Id, "{}", Sha256Hex.Parse(sourceAdmission), 1, now);
                var sourcePin = pins.Single(pin => pin.Role == AgentRole.SoftwareEngineer);
                var coordinationIntent = CoordinationIntent.Reserve(coordinationGrant, new(1, project.Id.Value,
                    coordinationGrant.Id, 1, coordinationGrant.BindingSha256, CoordinationOperation.AdmitInitialSource,
                    coordinationGrant.BindingSha256, sourceAdmission, coordinationJob.Id.Value,
                    sourcePin.Role, sourcePin.Name, sourcePin.Digest, sourceAdmission), now);
                context.CoordinationGrants.Add(coordinationGrant);
                context.CoordinationIntents.Add(coordinationIntent);
                context.Jobs.Add(coordinationJob);
                coordinationGrants.Add(project.Id, coordinationGrant.Id);
                coordinationIntents.Add(project.Id, coordinationIntent.Id);
                var delegation = new DelegationState(planning, []);
                delegation.Propose(0, plan.PlanSha256, ["SendMessage"], now);
                context.AddRange(delegation.Added);
                var run = EngineeringRunState.Admit(planning, "qwen2.5-coder:14b", now);
                while (run.NextTask is { } task)
                {
                    run.StartTask(task.WorkItemId, now);
                    run.CompleteTask(task.WorkItemId, new EngineeringChangeSet("Save cascade fixture source.",
                        [new EngineeringFileChange("index.html", "Browser entry", "<!doctype html><html><body><h1>Notes</h1></body></html>")],
                        []), now);
                }

                run.Finish(true, null, now);
                context.AddRange(run.Added);
                context.AddRange(run.Activity);
                // Schema-only fixture: receipt references are filled without invoking any execution or adapter.
                var hash = Sha256Hex.Of("fixture binding").Value;
                // Schema-only communication rows exercise project and session cascade without any real invocation.
                var collaborationBinding = new CollaborationBinding(project.Id, run.Run.Id, plan.PlanSha256,
                    run.SourceFingerprint(), hash, 1, hash);
                var collaborationHash = collaborationBinding.Digest();
                var session = CollaborationSession.Admit(HexId.New(), collaborationBinding, collaborationHash,
                    "START " + collaborationHash, now);
                context.CollaborationSessions.Add(session);
                var grantBinding = new DelegatedRepairGrantBinding(HexId.New(), session.Id, session.Revision,
                    session.BindingSha256, collaborationBinding, ["index.html"]);
                var grantHash = grantBinding.Digest();
                context.DelegatedRepairAuthorizations.Add(DelegatedRepairAuthorization.Approve(grantBinding, grantHash,
                    "AUTHORIZE REPAIR " + grantHash, now));
                var lineageScope = new LineageRepairScope(grantBinding with { GrantId = HexId.New() }, 8);
                var lineageApproval = new LineageRepairApproval(lineageScope, HexId.New(), hash, hash, 1,
                    [new LineageConcern(hash, "index.html")]);
                var lineageHash = lineageApproval.Digest();
                var lineageAuthority = LineageRepairAuthorization.Approve(lineageApproval, lineageHash,
                    "AUTHORIZE LINEAGE REPAIR " + lineageHash, now);
                context.LineageRepairAuthorizations.Add(lineageAuthority);
                SeedCoordinationEpoch(context, run, session, lineageAuthority, now);
                var communication = new CommunicationContext(project.Id, run.Run.Id, run.Tasks[0].WorkItemId, 1,
                    AgentRole.SoftwareEngineer, plan.PlanSha256, run.SourceFingerprint(), 1, hash, HexId.New());
                var submission = new CommunicationSubmission(session.Id, session.Revision, communication, HexId.New(),
                    """{"toAgent":"ProductOwner","kind":"Recommendation","summary":"Schema-only fixture."}""");
                context.AgentCommunications.Add(CommunicationRow.Create(session.Id, session.Revision, submission.LeaseId,
                    submission.Parse(), 0, now));
                var smokeScope = new Domain.Execution.SourceSmokeScopeBinding(project.Id, run.Run.Id, plan.PlanSha256,
                    hash, hash, hash, hash, 1);
                var smokeAdmission = new Domain.Execution.SourceSmokeAdmission(HexId.New(), hash, hash, true,
                    new Domain.Execution.SourceSmokePins("sha256:" + hash, hash, hash, 1));
                context.SourceSmokeReceipts.Add(Domain.Execution.SourceSmokeReceipt.Reserve(smokeScope, smokeAdmission, now));
                nativeProposals.Add(project.Id, SeedNativeLedger(context, project.Id, run.Run.Id, plan.PlanSha256, now));
                // Schema-only review fixture: populate both sides of the job/review relationship.
                var reviewBinding = new LeadReviewBinding(run.Run.Id, plan.PlanSha256, plan.SpecificationSha256,
                    plan.ArchitectureSha256, run.SourceFingerprint(), hash, "qwen3.5:9b", hash);
                var reviewJob = Job.Create("review.lead", project.Id, "{}", Sha256Hex.Parse(reviewBinding.Digest()), 1, now);
                context.Jobs.Add(reviewJob);
                var leadReview = LeadReviewRun.Admit(reviewJob, reviewBinding, now);
                var sourceFile = Assert.Single(run.Sources);
                var assessment = new LeadFileAssessment("ChangesRequested", "Static cascade fixture assessment.",
                    [new LeadFinding("Major", "Correctness", sourceFile.Path, 1, "<h1>Notes</h1>",
                        "The heading needs review.", "Inspect the markup.", "Check the heading.")]);
                LeadReviewFile[] reports = [new(sourceFile.Path, sourceFile.Sha256, HexId.New(), hash, assessment)];
                leadReview.Complete(reports, run.Sources, now);
                context.LeadReviews.Add(leadReview);
                context.RepairProposals.Add(RepairProposal.Create(project.Id, leadReview, AgentRole.LeadSoftwareEngineer,
                    run, EngineeringIssueProjection.Lead(leadReview.Id.Value, reports, true, true), now));
                // Schema-only repair recheck fixture: a cycle job and its one durable recheck.
                var cycleJob = Job.Create("engineering.repair", project.Id, "{}", Sha256Hex.Parse(hash), 1, now);
                var recheckJob = Job.Create("engineering.recheck", project.Id, "{}", Sha256Hex.Parse(hash), 1, now);
                context.Jobs.AddRange(cycleJob, recheckJob);
                context.RepairRechecks.Add(RepairRecheck.Create(recheckJob.Id, project.Id, cycleJob.Id, hash, now));
                // Schema-only owner disposition fixture: one append-only revision for the issue.
                context.IssueDispositions.Add(IssueDisposition.Create(project.Id,
                    new IssueDispositionRecord("issue-fixture", 1, "Dispose", "Schema-only fixture.", "owner", hash), now));
                // Schema-only work plan fixture: one stored reorganization revision.
                context.WorkPlanRevisions.Add(new WorkPlanRevisionRow(project.Id, hash, 1, "[]", now));
                var import = Domain.Atlas.AtlasImport.Create(HexId.New(), project.Id,
                    new Domain.Atlas.GitHubCommit("example", "Project", new string('a', 40)), Sha256Hex.Of("rev").Value,
                    "SYNTAX_ONLY", 1, 0, "{}", now);
                context.Add(import);
                context.Add(Domain.Atlas.ProjectGuide.Start(import, "qwen3.5:9b", null, now));
                context.Add(Domain.Changes.ProjectChange.Start(import, "Show the date of each note.", "qwen3.5:9b", null, now));
                context.Add(Domain.Reviews.ProjectReview.Start(import, "Tell me what is wrong with the notes list.", [], "qwen3.5:9b", null, now));
                // Stopped, because only one run of all projects may be going on.
                var repositoryRun = Domain.Execution.RepositoryRun.Start(import, hash, "repository:example/Project",
                    [new("App", Domain.Execution.RepositoryTool.DotNet, "App.csproj", true, false)], now);
                repositoryRun.Interrupt(now);
                context.Add(repositoryRun);
                var webTests = Domain.Execution.WebTestList.Start(project.Id, run.Run.Id, hash, hash, "qwen3.5:9b", null, now);
                webTests.Propose([new("test-1", "Title", new("requirement", "Reference"), [new("expect", null, "Notes")])], now);
                webTests.Approve(webTests.TestsSha256!, webTests.Tests, now);
                context.AddRange(webTests, Domain.Execution.WebTestRun.Start(new(project.Id, run.Run.Id, hash, hash, hash, hash, hash, 1), webTests,
                    "sample:working", new(hash, hash, hash, "29", "digest"), now));
                var spec = planning.Specification!;
                var draft = TaskBuildScenario.Completed(new PlanningState(project.Id, spec, [], []), now, "App.csproj", "Program.cs");
                context.AddRange(draft.Added);
                var build = Domain.Drafts.TaskBuild.Prepare(project.Id, HexId.New(), Domain.Drafts.TaskAgentContract.Preview(project, draft), now);
                var control = Domain.Execution.M1ControlPlan.Draft(project.Id, 0, null, "Fixed fixture", now);
                control.Approve(1, "APPROVE " + control.PlanHash, now);
                var intent = Domain.Execution.M1RunIntent.Create(project.Id, 1, control.PlanHash, HexId.New(), control, now);
                context.M1ControlPlans.Add(control);
                context.M1RunIntents.Add(intent);
                context.M1RunEvents.Add(Domain.Execution.M1RunEvent.Create(intent, 1, "IntentCreated", now));
                context.Add(build);
                context.Add(Domain.Drafts.TaskBuildEvent.Create(build.Id, 1, "TaskScopePrepared", now));
                context.Add(Domain.Drafts.HtmlArtifact.Create(project.Id, "qwen3.5:4b",
                    "<!doctype html><html><body><h1>Notes</h1></body></html>", now));
                context.Add(Domain.Atlas.AtlasImportFile.Create(import.Id, "Sample/Order.cs", Sha256Hex.Of("x").Value, "x"));
                var review = SkillReviewEvent.Record(project.Id, "requirements-discovery", 1, AgentRole.ProductOwner, "1",
                    Sha256Hex.Of("c").Value, "L", Sha256Hex.Of("r").Value, SkillReviewDecision.ApproveLocalUse, now);
                context.SkillReviews.Add(review);
                context.SkillUses.Add(SkillUse.Admit(project.Id, HexId.New(), "requirements-discovery", AgentRole.ProductOwner,
                    1, review.ReviewSha256, review.ContentSha256, "interview-turn", Sha256Hex.Of("x"), "qwen2.5-coder:14b", now));
            }

            await context.SaveChangesAsync(Token);
        }

        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            await context.Projects.Where(p => p.Id == doomed.Id).ExecuteDeleteAsync(Token);
        }

        await using var check = await db.Contexts.CreateDbContextAsync(Token);
        Assert.False(await check.M1RunIntents.AnyAsync(r => r.ProjectId == doomed.Id, Token));
        Assert.True(await check.M1RunIntents.AnyAsync(r => r.ProjectId == kept.Id, Token));
        Assert.Empty(await check.M1RunEvents.Where(e => !check.M1RunIntents.Any(r => r.Id == e.RunId)).ToListAsync(Token));
        Assert.False(await check.NativeExecutionProposals.AnyAsync(p => p.Id == nativeProposals[doomed.Id], Token));
        Assert.True(await check.NativeExecutionProposals.AnyAsync(p => p.Id == nativeProposals[kept.Id], Token));
        Assert.Empty(await check.NativeExecutionProposals.Where(p => !check.NativeEvaluationReviews.Any(r => r.Id == p.ReviewId)).ToListAsync(Token));
        Assert.False(await check.CoordinationGrants.AnyAsync(g => g.ProjectId == doomed.Id && g.Id == coordinationGrants[doomed.Id], Token));
        Assert.True(await check.CoordinationGrants.AnyAsync(g => g.ProjectId == kept.Id && g.Id == coordinationGrants[kept.Id], Token));
        Assert.False(await check.CoordinationIntents.AnyAsync(i => i.ProjectId == doomed.Id, Token));
        Assert.True(await check.CoordinationIntents.AnyAsync(i => i.ProjectId == kept.Id && i.Id == coordinationIntents[kept.Id], Token));
        Assert.Empty(await check.CoordinationIntents.Where(i => !check.CoordinationGrants.Any(g =>
            g.ProjectId == i.ProjectId && g.Id == i.GrantId)).ToListAsync(Token));
        foreach (var table in ProjectScopedTables(check))
        {
            // Table names come from the EF model, not from input; the project ID is a parameter.
            var count = "SELECT COUNT(*) AS \"Value\" FROM \"" + table + "\" WHERE project_id = {0}";
            var orphans = await check.Database.SqlQueryRaw<int>(count, doomed.Id.Value).SingleAsync(Token);
            var survivors = await check.Database.SqlQueryRaw<int>(count, kept.Id.Value).SingleAsync(Token);
            Assert.True(orphans == 0, $"{table} kept rows of a deleted project");
            Assert.True(survivors > 0, $"{table} lost rows of another project (or the test did not fill it)");
        }
    }

    /// <summary>A schema-only staged passage. Nothing is fetched: the page is a file beside the tests.</summary>
    private static StagedDocumentation StagedPage(ProjectId projectId, DateTimeOffset now)
    {
        var profile = DocumentationSourceRegistry.Find("python-library-reference");
        var excerpt = DocumentationPage.Excerpts(DocumentationFixtures.Page(DocumentationFixtures.CsvLibrary))[0];
        var whole = new DateTimeOffset(now.UtcDateTime.AddTicks(-(now.UtcDateTime.Ticks % TimeSpan.TicksPerSecond)),
            TimeSpan.Zero);
        var snapshot = DocumentationPage.Snapshots(profile, "3.13", "https://docs.python.org/3.13/library/csv.html",
            "3.13", [excerpt], whole, DocumentationCacheStatus.Fetched, now)[0];
        return StagedDocumentation.Stage(HexId.New(), projectId, profile, snapshot, excerpt, 1,
            Sha256Hex.Of("schema-only read event").Value, now);
    }

    private static void SeedCoordinationEpoch(AppDbContext context, EngineeringRunState run, CollaborationSession session,
        LineageRepairAuthorization authority, DateTimeOffset now)
    {
        // Schema-only child and receipt; the production transition independently checks successful job/source evidence.
        var approval = authority.Approval();
        var parent = session.Binding();
        var hash = Sha256Hex.Of("coordination epoch fixture").Value;
        var child = EngineeringRunState.AdmitRepair(run, run.Run.Id, run.SourceFingerprint(),
            "qwen2.5-coder:14b", now.AddTicks(1), RepairStrategies.Primary);
        context.AddRange(child.Added);
        context.AddRange(child.Activity);
        var origin = new DelegatedRepairOrigin(authority.Id, approval.Scope.Root.Digest(), session.Id,
            session.Revision, HexId.New(), hash, new LineageRepairOrigin(authority.ApprovalSha256, 1));
        var binding = new RepairCycleBinding(parent.ProjectId.Value, approval.ProposalId, approval.ProposalSha256,
            approval.TriageSha256, approval.TriageRevision, HexId.New(), hash, hash, "LeadSoftwareEngineer",
            parent.RunId, parent.SourceSha256, parent.LineageSha256, child.Run.Id, parent.PlanSha256,
            child.Run.SpecificationSha256, child.Run.ArchitectureSha256, ["index.html"], "qwen2.5-coder:14b", hash, origin);
        var jobId = HexId.New();
        authority.Consume(LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, []),
            jobId, binding, RepairStrategies.Primary, session.Id, session.Revision);
        var childBinding = parent with { RunId = child.Run.Id, LineageSha256 = hash };
        var cycle = new LineageCycleEvidence(1, jobId, approval.Scope.Digest(), binding, binding.Digest(),
            RepairStrategies.Primary, JobState.Succeeded, childBinding, HexId.New(), hash, hash,
            JobState.Succeeded, approval.InitialConcerns);
        var convergence = LineageConvergence.Evaluate(approval.Scope, approval.Scope.Digest(), approval.InitialConcerns, [cycle]);
        var receipt = LineageCoordinationHandoff.Capture(authority, session, HexId.New(), childBinding, cycle, convergence);
        context.CollaborationSessions.Add(session.Continue(receipt, now.AddTicks(2)));
        context.LineageCoordinationEpochs.Add(LineageCoordinationEpoch.Create(authority, receipt, now.AddTicks(2)));
    }

    private static string SeedNativeLedger(AppDbContext context, ProjectId projectId, string runId, string planSha256,
        DateTimeOffset now)
    {
        // Schema-only identity: no actual behavioral review, binder or execution authority.
        var hash = Sha256Hex.Of("native ledger cascade fixture").Value;
        var identity = new NativeEvaluationIdentity(projectId.Value, runId, HexId.New(), planSha256, hash,
            hash, "qwen2.5-coder:14b", hash, hash, hash, hash, hash, hash, hash, hash, hash, hash, hash, hash,
            NativeEvaluationIdentity.CurrentProfileSha256());
        var review = NativeEvaluationReview.Stage(identity, HexId.New(), now);
        review.Acknowledge(identity, "REVIEW EVALUATION " + identity.ReviewSha256, now);
        var proposal = NativeExecutionProposal.Propose(review, identity, HexId.New(), now);
        context.NativeEvaluationReviews.Add(review);
        context.NativeExecutionProposals.Add(proposal);
        return proposal.Id;
    }

    // Every table with a foreign key to projects; new modules are covered automatically.
    private static IEnumerable<string> ProjectScopedTables(AppDbContext context) =>
        context.Model.GetEntityTypes()
            .Where(entity => !entity.IsOwned() && entity.GetTableName() != "projects" &&
                entity.GetForeignKeys().Any(key => key.PrincipalEntityType.ClrType == typeof(Project)))
            .Select(entity => entity.GetTableName()!)
            .Distinct(StringComparer.Ordinal);
}

public sealed class JobStoreTests(TestDatabase db) : IClassFixture<TestDatabase>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Job_round_trips_through_the_store()
    {
        var store = db.Get<Application.Jobs.IJobStore>();
        var job = Job.Create("kind.a", null, """{"x":1}""", Domain.Primitives.Sha256Hex.Of("binding"), 2, DateTimeOffset.UtcNow);
        await store.AddAsync(job, null, Token);

        job.Admit(DateTimeOffset.UtcNow);
        job.Start(DateTimeOffset.UtcNow);
        await store.SaveAsync(job, null, Token);
        var loaded = await store.FindAsync(job.Id, Token);

        Assert.NotNull(loaded);
        Assert.Equal(JobState.Running, loaded.State);
        Assert.Equal(1, loaded.Attempt);
        Assert.Equal(job.BindingSha256, loaded.BindingSha256);
        Assert.Equal("""{"x":1}""", loaded.PayloadJson);
    }

    [Fact]
    public async Task Restart_recovery_interrupts_only_unfinished_jobs()
    {
        var store = db.Get<Application.Jobs.IJobStore>();
        var now = DateTimeOffset.UtcNow;
        var queued = Job.Create("kind.b", null, "{}", null, 1, now);
        var done = Job.Create("kind.b", null, "{}", null, 1, now);
        done.Admit(now);
        done.Start(now);
        done.Succeed(now);
        await store.AddAsync(queued, null, Token);
        await store.AddAsync(done, null, Token);

        await store.InterruptUnfinishedAsync(now, Token);

        Assert.Equal(JobState.Interrupted, (await store.FindAsync(queued.Id, Token))!.State);
        Assert.Equal(JobState.Succeeded, (await store.FindAsync(done.Id, Token))!.State);
    }

    [Fact]
    public async Task A_next_step_ends_once_and_a_restart_stops_a_pending_one_with_a_visible_event()
    {
        var store = db.Get<Application.Jobs.IJobStore>();
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(HexId.New(), "Next step", "objective", now);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            await context.SaveChangesAsync(Token);
        }

        var jobs = Enumerable.Range(0, 3).Select(_ => Job.Create("kind.next", project.Id, "{}", null, 1, now)).ToArray();
        foreach (var job in jobs)
        {
            job.Admit(now);
            job.Start(now);
            await store.AddAsync(job, null, Token);
        }

        jobs[0].Succeed(now); // Starts nothing.
        jobs[1].Succeed(now, hasNextStep: true);
        jobs[2].Succeed(now, hasNextStep: true);
        foreach (var job in jobs)
        {
            await store.SaveAsync(job, null, Token);
        }

        Assert.False(await store.EndNextStepAsync(jobs[0].Id, JobNextStep.Done, null, Token));
        Assert.True(await store.EndNextStepAsync(jobs[1].Id, JobNextStep.Done, null, Token));
        Assert.False(await store.EndNextStepAsync(jobs[1].Id, JobNextStep.Stopped, null, Token));
        await store.InterruptUnfinishedAsync(now, Token);
        await store.InterruptUnfinishedAsync(now, Token); // A second restart must not report it again.

        var saved = new List<Job>();
        foreach (var job in jobs)
        {
            saved.Add((await store.FindAsync(job.Id, Token))!);
        }

        Assert.Equal([null, JobNextStep.Done, JobNextStep.Stopped], saved.Select(j => j.NextStep));
        Assert.All(saved, j => Assert.Equal(JobState.Succeeded, j.State));
        await using var read = await db.Contexts.CreateDbContextAsync(Token);
        var stopped = Assert.Single(await read.ActivityEvents
            .Where(e => e.ProjectId == project.Id && e.Kind == "JobNextStepStopped").ToListAsync(Token));
        Assert.Equal(jobs[2].Id.Value, stopped.ReferenceId);
    }

    [Fact]
    public async Task Activity_is_read_in_sequence_order_after_a_cursor()
    {
        var project = Project.Create(HexId.New(), "Activity", "objective", DateTimeOffset.UtcNow);
        await using (var context = await db.Contexts.CreateDbContextAsync(Token))
        {
            context.Projects.Add(project);
            for (var i = 0; i < 5; i++)
            {
                context.ActivityEvents.Add(ActivityEvent.Create(project.Id, "JobQueued", DateTimeOffset.UtcNow,
                    new ActivityDetails(ReferenceId: "e" + i)));
            }

            await context.SaveChangesAsync(Token);
        }

        var reader = db.Get<Application.Activity.IActivityReader>();
        var all = await reader.ReadAfterAsync(project.Id, 0, 100, null, Token);
        var rest = await reader.ReadAfterAsync(project.Id, all[1].Sequence, 100, null, Token);

        Assert.Equal(["e0", "e1", "e2", "e3", "e4"], all.Select(e => e.ReferenceId));
        Assert.Equal(["e2", "e3", "e4"], rest.Select(e => e.ReferenceId));
        Assert.True(all.Zip(all.Skip(1)).All(pair => pair.First.Sequence < pair.Second.Sequence));
    }

    [Fact]
    public void Timestamps_are_stored_as_sortable_utc_text()
    {
        var converter = new UtcTextConverter();
        var local = new DateTimeOffset(2026, 12, 2, 9, 30, 0, TimeSpan.FromHours(-5));

        var text = (string)converter.ConvertToProvider(local)!;
        var back = (DateTimeOffset)converter.ConvertFromProvider(text)!;

        Assert.Equal("2026-12-02T14:30:00.0000000Z", text);
        Assert.Equal(local, back);
        Assert.Equal(TimeSpan.Zero, back.Offset);
    }
}
