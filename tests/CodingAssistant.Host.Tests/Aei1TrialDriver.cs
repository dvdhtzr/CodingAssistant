using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Benchmark;
using CodingAssistant.Application.Changes;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Application.Reviews;
using CodingAssistant.Domain.Atlas;
using CodingAssistant.Domain.Benchmark;
using CodingAssistant.Domain.Changes;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Reviews;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CodingAssistant.Host.Tests.PlanningEndpointTests;

namespace CodingAssistant.Host.Tests;

/// <summary>
/// What drives the AEI-1 trials. It owns no judgement: it starts a project, runs the product's own
/// pipeline over it, and reports what the trial spent and what source it produced. Scoring stays with
/// <see cref="BenchmarkScoring"/> and evidence with the independent evaluators, because a driver that
/// could also decide an outcome would be the one thing the protocol does not allow.
/// </summary>
internal static class Aei1
{
    /// <summary>Where the repository is, found the way the architecture tests find it.</summary>
    public static string Root { get; } = FindRoot();

    public static string Folder => Path.Combine(Root, "benchmarks", "aei1");

    /// <summary>
    /// Why a trial was not run. A case the harness cannot start faithfully is recorded as such and
    /// never as a trial that produced nothing: the difference is the whole point of the readback.
    ///
    /// The frozen artifact itself can now be opened, pinned to the digest the cohort froze, through
    /// <c>AtlasImportService.ImportPinnedAsync</c>. What is still missing is the rest of the trial: a
    /// change case has to go through the project-change flow and a review case through the review flow,
    /// and neither is driven here yet. The engineering pipeline is not the answer for either, because
    /// it starts from nothing.
    /// </summary>
    public const string NoShownClaims =
        "the case places claims that are stated only in its sealed expectations, which may not be shown to a model";

    /// <summary>
    /// One claim as the benchmark holds it: the id and text the model is shown, and the id the sealed
    /// rules know it by. The last of those is never shown, and the two differ on purpose.
    /// </summary>
    public sealed record Aei1Claim(string Id, string Text, string ClaimId);

    private sealed record ClaimsDocument(Aei1Claim[]? Claims);

    /// <summary>
    /// The claims a review case asks about, as an unsealed file states them. Q2 cannot be put to a model
    /// without showing it the claims to place, and they were written down only inside its sealed
    /// expectations, whose own first line forbids putting any part of that file in front of a model. The
    /// owner settled it on 2026-12-25: the claim texts may be shown and the expected verdicts stay
    /// sealed. A case with no such file shows nothing, and is not run.
    ///
    /// The shown ids are not the sealed ones. In the sealed file each claim's id is the verdict expected
    /// of it, so showing those ids would hand over the answers; the model is shown neutral ids and
    /// <see cref="Aei1Claim.ClaimId"/> is used only to translate its answer back for judging.
    /// </summary>
    public static IReadOnlyList<Aei1Claim> Claims(BenchmarkCase subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var path = Path.Combine(Folder, "claims", subject.CaseId + ".json");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<ClaimsDocument>(File.ReadAllText(path),
                new JsonSerializerOptions(JsonSerializerDefaults.Web))?.Claims ?? []
            : [];
    }

    /// <summary>Whether a case is judged on where it places claims, which it cannot be without being shown them.</summary>
    public static bool PlacesClaims(BenchmarkCase subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return subject.Criteria.Any(criterion => criterion.CriterionId == "verdicts");
    }

    /// <summary>
    /// The frozen artifact a case starts from, found by matching the cohort's own digest rather than by
    /// a name written down twice. A second mapping is a second thing that can disagree with the cohort.
    /// </summary>
    public static IReadOnlyList<(string Path, string Text)> StartingArtifact(BenchmarkCase subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return Directory.GetDirectories(Path.Combine(Folder, "fixtures"))
            .Select(folder => (IReadOnlyList<(string Path, string Text)>)[.. Directory.GetFiles(folder)
                .OrderBy(file => file, StringComparer.Ordinal)
                .Select(file => (Path.GetFileName(file), File.ReadAllText(file)))])
            .Single(files => BenchmarkCohortFile.Starts(subject, files));
    }

    /// <summary>
    /// What a project holds after a proposal is applied: the artifact it started from, with the changed
    /// files replaced and any added file put in. The scorer's bindings are over this, so it is computed
    /// from the frozen artifact and the saved edits and never from anything the model said about them.
    /// </summary>
    public static IReadOnlyList<(string Path, string Text)> Applied(
        IReadOnlyList<(string Path, string Text)> started, IReadOnlyList<ChangedFile> changed)
    {
        ArgumentNullException.ThrowIfNull(started);
        ArgumentNullException.ThrowIfNull(changed);
        var files = started.ToDictionary(file => file.Path, file => file.Text, StringComparer.Ordinal);
        foreach (var file in changed)
        {
            files[file.Path] = file.After;
        }

        return [.. files.OrderBy(file => file.Key, StringComparer.Ordinal).Select(file => (file.Key, file.Value))];
    }

    private static string FindRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "CodingAssistant.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Solution root not found.");
    }
}

/// <summary>
/// The frozen cohort and the frozen running order, read together. The order is derived from the cohort
/// and the frozen seed and then checked against the file, rather than taken from either alone: a plan
/// the rules would not produce is a plan nobody reviewed, and a file that has drifted from the rules is
/// refused here instead of being run.
/// </summary>
internal sealed record Aei1Schedule(BenchmarkCohort Cohort, BenchmarkPlan Plan, BenchmarkParameters Parameters)
{
    public static Aei1Schedule Read(string runtimeDigest)
    {
        var cohort = BenchmarkCohortFile.Read(File.ReadAllText(Path.Combine(Aei1.Folder, "cohort.json")));
        var frozen = JsonDocument.Parse(File.ReadAllText(Path.Combine(Aei1.Folder, "plan.json"))).RootElement;
        if (frozen.GetProperty("cohortSha256").GetString() != cohort.Digest() ||
            frozen.GetProperty("revision").GetInt32() != cohort.Revision)
        {
            throw new InvalidOperationException("The frozen plan is not this cohort's.");
        }

        var declared = frozen.GetProperty("parameters");
        var parameters = new BenchmarkParameters(runtimeDigest,
            declared.GetProperty("temperatureMilli").GetInt32(), declared.GetProperty("topPMilli").GetInt32(),
            declared.GetProperty("samplingSeed").GetInt32(), declared.GetProperty("contextTokens").GetInt32(),
            declared.GetProperty("orderSeed").GetInt32(), declared.GetProperty("resetProjectBetweenTrials").GetBoolean());
        var plan = BenchmarkPlan.Create(cohort, parameters);

        var order = frozen.GetProperty("order").EnumerateArray()
            .Select(row => (row.GetProperty("order").GetInt32(), row.GetProperty("pairId").GetString(),
                row.GetProperty("arm").GetString()))
            .ToArray();
        var produced = plan.Trials
            .Select(trial => (trial.Order, (string?)trial.PairId, (string?)trial.Arm.ToString()))
            .ToArray();
        if (!order.SequenceEqual(produced))
        {
            throw new InvalidOperationException("The frozen running order is not the one the plan rules produce.");
        }

        return new Aei1Schedule(cohort, plan, parameters);
    }

    /// <summary>The slots this harness can start faithfully, in the frozen order.</summary>
    public IReadOnlyList<BenchmarkTrialSlot> Runnable => [.. Plan.Trials.Where(slot => !IsBlocked(slot))];

    /// <summary>The slots it cannot, and the reason, which is recorded rather than worked around.</summary>
    public IReadOnlyList<BenchmarkTrialSlot> Blocked => [.. Plan.Trials.Where(IsBlocked)];

    private bool IsBlocked(BenchmarkTrialSlot slot)
    {
        var subject = Cohort.Case(slot.CaseId);
        return Aei1.PlacesClaims(subject) && Aei1.Claims(subject).Count == 0;
    }
}

/// <summary>
/// What a case asks for, composed from the part of the cohort that may be shown: its title and the
/// statements of its criteria. The sealed expectations are never read here and never reach a prompt;
/// that file exists so the exact inputs and outputs are not what the model is taught to satisfy.
/// </summary>
internal static class Aei1Task
{
    public static string Objective(BenchmarkCase subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return subject.Title + ". It must hold to all of: " +
            string.Join(" ", subject.Criteria.Select(criterion => criterion.Statement));
    }

    public static string Answer(BenchmarkCase subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return "One person, offline, in a browser, with nothing installed and nothing fetched.";
    }
}

/// <summary>
/// What a trial ended as, before anything judges it. A slot the harness did not start carries its
/// reason and no run, because an absent trial and a trial that produced nothing are different claims.
/// </summary>
internal sealed record Aei1TrialOutcome(BenchmarkTrialSlot Slot, BenchmarkRun? Run, string? NotRun)
{
    /// <summary>
    /// What a review trial submitted, where the trial was one. It is carried beside the run because a
    /// run records what a trial spent and produced, and a review produces places rather than source.
    /// The driver never judges it: <see cref="BenchmarkReviewEvaluator"/> does, against the sealed rules.
    /// </summary>
    public BenchmarkReviewSubmission? Submission { get; init; }

    public static Aei1TrialOutcome Skipped(BenchmarkTrialSlot slot, string reason) => new(slot, null, reason);
}

/// <summary>
/// The ledger a run resumes from: one line per finished trial, keyed by the cohort it belongs to. A
/// trial already in it is never run again, so an interrupted run costs the trials it had left and not
/// the ones it had done.
/// </summary>
internal sealed class Aei1Ledger(string path, string cohortSha256)
{
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly Dictionary<int, BenchmarkRun> _finished = Load(path, cohortSha256);

    public IReadOnlyCollection<BenchmarkRun> Finished => _finished.Values;

    public bool Has(int order) => _finished.ContainsKey(order);

    public void Record(BenchmarkRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        _finished[run.Order] = run;
        var directory = Path.GetDirectoryName(path);
        if (directory is { Length: > 0 })
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            cohortSha256,
            runs = _finished.Values.OrderBy(entry => entry.Order),
        }, Format));
    }

    private static Dictionary<int, BenchmarkRun> Load(string path, string cohortSha256)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var read = JsonSerializer.Deserialize<LedgerDocument>(File.ReadAllText(path), Format);

        // A ledger from another cohort is not this run's history. Resuming into it would silently mix
        // trials of two different frozen sets, so it is ignored rather than trusted.
        return read?.CohortSha256 == cohortSha256 && read.Runs is { } runs
            ? runs.ToDictionary(run => run.Order)
            : [];
    }

    private sealed record LedgerDocument(string? CohortSha256, IReadOnlyList<BenchmarkRun>? Runs);
}

/// <summary>
/// One trial, driven through the product's own endpoints. Nothing here is a shortcut past a gate the
/// product keeps: the specification, both architecture decisions and the plan are approved through the
/// same calls an owner would make, and no source is placed that an inference lease did not produce.
/// </summary>
internal sealed class Aei1TrialDriver(TestHost host, Aei1Schedule schedule, string modelDigest)
{
    /// <summary>
    /// Runs one slot and reports what it spent. The arm is applied as a condition on the project before
    /// the pipeline starts, so the two trials of a pair differ in that condition and nothing else.
    /// </summary>
    public async Task<Aei1TrialOutcome> RunAsync(BenchmarkTrialSlot slot, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(slot);
        var subject = schedule.Cohort.Case(slot.CaseId);

        // A review case whose claims are not shown anywhere cannot be driven: the only place they exist
        // is the sealed expectations file, which may not be put in front of a model, in part or whole.
        if (subject.Family is "review" && Aei1.Claims(subject).Count == 0 && Aei1.PlacesClaims(subject))
        {
            return Aei1TrialOutcome.Skipped(slot, Aei1.NoShownClaims);
        }

        return subject.Family switch
        {
            "change" => await ChangeAsync(slot, subject, cancellation),
            "review" => await ReviewAsync(slot, subject, cancellation),
            _ => await BuildAsync(slot, subject, cancellation),
        };
    }

    /// <summary>
    /// A review case: the frozen artifact is opened read-only and reviewed through the product's own
    /// review flow, which saves only places that are in the snapshot. What the trial submits is those
    /// places; whether they are the right ones is the sealed evaluator's business and not this driver's.
    /// </summary>
    private async Task<Aei1TrialOutcome> ReviewAsync(BenchmarkTrialSlot slot, BenchmarkCase subject,
        CancellationToken cancellation)
    {
        var client = host.CreateAuthenticatedClient();
        var project = await Json(await client.PostAsJsonAsync("/api/projects", new
        {
            requestId = HexId.New(),
            title = $"AEI-1 {slot.CaseId} r{slot.Repeat} {slot.Arm}",
            objective = Aei1Task.Objective(subject),
        }, cancellation));
        var id = project.GetProperty("id").GetString()!;
        var projectId = ProjectId.Parse(id);
        await EnableCaptureAsync(id, projectId, cancellation);
        var started = Aei1.StartingArtifact(subject);

        var timer = Stopwatch.GetTimestamp();
        var import = await host.Services.GetRequiredService<AtlasImportService>().ImportPinnedAsync(projectId,
            subject.CaseId.ToLowerInvariant() + "-start", subject.StartingArtifactSha256!, started,
            files => BenchmarkCohortFile.Artifact(files), cancellation);
        if (import.ArtifactSha256 != subject.StartingArtifactSha256)
        {
            throw new InvalidOperationException("The opened artifact is not the one the cohort froze.");
        }

        _ = await Json(await client.PostAsJsonAsync($"/api/projects/{id}/atlas-imports/{import.Id}/reviews", new
        {
            sourceRevision = import.SourceRevision,
            request = Aei1Task.Objective(subject),
            // Only the id and the text. The id the sealed rules know the claim by is deliberately not
            // here: it is the verdict expected of it, and this request is what the model reads.
            claims = Aei1.Claims(subject).Select(claim => new { id = claim.Id, text = claim.Text }),
        }, cancellation));

        var reviews = host.Services.GetRequiredService<IProjectReviewStore>();
        var pending = (await reviews.ListAsync(projectId, import.Id, 10, cancellation))[0];
        if (pending.JobId is { } job)
        {
            await host.Services.GetRequiredService<IJobQueue>().WaitAsync(job, cancellation);
        }

        var elapsed = (int)Stopwatch.GetElapsedTime(timer).TotalSeconds;
        var review = await reviews.FindAsync(projectId, pending.Id, cancellation)
            ?? throw new InvalidOperationException("The review was not saved.");
        var rounds = await RoundsAsync(client, $"/api/projects/{id}", cancellation);
        var effort = BenchmarkEffort.Of(rounds.Count, elapsed, rounds, null);

        // A review changes nothing, so the artifact the trial produced is the one it reviewed. What it
        // found is the submission, which is about that same artifact and says so by its digest.
        // The model answered about the ids it was shown; the sealed rules know the claims by other ids.
        // Translating here, after the answer is in, is what lets the ids shown carry no answer.
        var keys = Aei1.Claims(subject).ToDictionary(claim => claim.Id, claim => claim.ClaimId, StringComparer.Ordinal);
        var submission = new BenchmarkReviewSubmission(subject.CaseId, subject.StartingArtifactSha256!,
            [.. review.Findings.Select(finding => new BenchmarkFinding(finding.Path, finding.Symbol))],
            [.. review.Verdicts.Select(verdict => new BenchmarkClaimVerdict(
                keys.TryGetValue(verdict.ClaimId, out var sealedId) ? sealedId : verdict.ClaimId,
                Enum.Parse<BenchmarkVerdict>(verdict.Verdict.ToString()),
                verdict.Path is null ? null : subject.StartingArtifactSha256))]).Require();

        var run = new BenchmarkRun(HexId.New(), schedule.Cohort.Digest(), schedule.Cohort.Revision, slot.CaseId,
            slot.Arm, slot.Repeat, slot.Order, modelDigest, subject.StartingArtifactSha256!, id,
            effort.InferenceCalls, effort.ElapsedSeconds, null, effort.PromptTokens, effort.CompletionTokens,
            effort.RepairAttempts);
        return new Aei1TrialOutcome(slot, run.Require(schedule.Cohort), null) { Submission = submission };
    }

    /// <summary>
    /// A change case: the frozen artifact is opened read-only, pinned to the digest the cohort froze,
    /// and the model is asked for one change to it through the product's own change flow. The artifact
    /// the trial produced is the frozen one with the saved edits applied, computed here rather than
    /// taken from anything the model said about its own work.
    /// </summary>
    private async Task<Aei1TrialOutcome> ChangeAsync(BenchmarkTrialSlot slot, BenchmarkCase subject,
        CancellationToken cancellation)
    {
        var client = host.CreateAuthenticatedClient();
        var project = await Json(await client.PostAsJsonAsync("/api/projects", new
        {
            requestId = HexId.New(),
            title = $"AEI-1 {slot.CaseId} r{slot.Repeat} {slot.Arm}",
            objective = Aei1Task.Objective(subject),
        }, cancellation));
        var id = project.GetProperty("id").GetString()!;
        var projectId = ProjectId.Parse(id);
        await EnableCaptureAsync(id, projectId, cancellation);
        var started = Aei1.StartingArtifact(subject);

        var timer = Stopwatch.GetTimestamp();
        var import = await host.Services.GetRequiredService<AtlasImportService>().ImportPinnedAsync(projectId,
            subject.CaseId.ToLowerInvariant() + "-start", subject.StartingArtifactSha256!, started,
            files => BenchmarkCohortFile.Artifact(files), cancellation);

        // The trial has to start from the artifact the cohort froze, and nothing else.
        if (import.ArtifactSha256 != subject.StartingArtifactSha256)
        {
            throw new InvalidOperationException("The opened artifact is not the one the cohort froze.");
        }

        _ = await Json(await client.PostAsJsonAsync(
            $"/api/projects/{id}/atlas-imports/{import.Id}/changes",
            new { sourceRevision = import.SourceRevision, request = Aei1Task.Objective(subject) }, cancellation));

        var changes = host.Services.GetRequiredService<IProjectChangeStore>();
        var pending = (await changes.ListAsync(projectId, import.Id, 10, cancellation))[0];
        if (pending.JobId is { } job)
        {
            await host.Services.GetRequiredService<IJobQueue>().WaitAsync(job, cancellation);
        }

        var elapsed = (int)Stopwatch.GetElapsedTime(timer).TotalSeconds;
        var change = await changes.FindAsync(projectId, pending.Id, cancellation)
            ?? throw new InvalidOperationException("The change was not saved.");
        var rounds = await RoundsAsync(client, $"/api/projects/{id}", cancellation);
        var effort = BenchmarkEffort.Of(rounds.Count, elapsed, rounds, null);

        // A change that was not proposed produced no artifact. The trial is still a trial: it is
        // recorded with the artifact it started from, and the scorer reads it as having changed
        // nothing, which is what happened.
        var produced = change.Status == ProjectChangeStatus.Proposed
            ? Aei1.Applied(started, ChangeRules.Apply(change.Edits,
                started.ToDictionary(file => file.Path, file => new GuideFile(file.Path, file.Text),
                    StringComparer.Ordinal)).Files)
            : started;

        var run = new BenchmarkRun(HexId.New(), schedule.Cohort.Digest(), schedule.Cohort.Revision, slot.CaseId,
            slot.Arm, slot.Repeat, slot.Order, modelDigest, BenchmarkCohortFile.Artifact(produced), id,
            effort.InferenceCalls, effort.ElapsedSeconds, null, effort.PromptTokens, effort.CompletionTokens,
            effort.RepairAttempts);
        return new Aei1TrialOutcome(slot, run.Require(schedule.Cohort), null);
    }

    /// <summary>
    /// A case that starts from nothing: the product's own pipeline, driven through the same calls an
    /// owner would make.
    /// </summary>
    private async Task<Aei1TrialOutcome> BuildAsync(BenchmarkTrialSlot slot, BenchmarkCase subject,
        CancellationToken cancellation)
    {
        var client = host.CreateAuthenticatedClient();
        var project = await Json(await client.PostAsJsonAsync("/api/projects", new
        {
            requestId = HexId.New(),
            title = $"AEI-1 {slot.CaseId} r{slot.Repeat} {slot.Arm}",
            objective = Aei1Task.Objective(subject),
        }, cancellation));
        var id = project.GetProperty("id").GetString()!;
        var url = $"/api/projects/{id}";
        await EnableCaptureAsync(id, ProjectId.Parse(id), cancellation);

        var timer = Stopwatch.GetTimestamp();
        await Json(await client.PostAsJsonAsync(url + "/interview/turns", new { expectedSequence = 0 }, cancellation));
        await Json(await client.PostAsJsonAsync(url + "/interview/turns",
            new { expectedSequence = 1, message = Aei1Task.Answer(subject) }, cancellation));
        var specification = (await Json(await client.PostAsJsonAsync(url + "/interview/specifications",
            new { expectedSequence = 3 }, cancellation))).GetProperty("specification");
        var version = specification.GetProperty("version").GetInt32();
        var sha = specification.GetProperty("sha256").GetString()!;
        await Json(await client.PostAsJsonAsync(url + "/interview/approval", new { version, sha256 = sha }, cancellation));
        await RecommendAndApproveTrialAsync(client, url, version, sha, "technology-stack", cancellation);
        await RecommendAndApproveTrialAsync(client, url, version, sha, "architecture-style", cancellation);
        var plan = await PlanAsync(client, url, version, sha);

        using var started = await client.PostAsJsonAsync(url + "/engineering-runs", new
        {
            planRevision = 1,
            planSha256 = plan.GetProperty("planSha256").GetString(),
        }, cancellation);
        var view = await Json(started);
        var runId = view.GetProperty("run").GetProperty("id").GetString()!;
        await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>()
            .CreateDbContextAsync(cancellation))
        {
            var row = await db.EngineeringRuns.AsNoTracking().SingleAsync(entry => entry.Id == runId, cancellation);
            var job = row.JobId ?? throw new InvalidOperationException("Engineering job not attached.");
            await host.Services.GetRequiredService<IJobQueue>().WaitAsync(job, cancellation);
        }

        var elapsed = (int)Stopwatch.GetElapsedTime(timer).TotalSeconds;
        var completed = await client.GetFromJsonAsync<JsonElement>($"{url}/engineering-runs/{runId}", cancellation);
        var files = completed.GetProperty("files").EnumerateArray()
            .Select(file => (Path: file.GetProperty("path").GetString()!, Text: file.GetProperty("content").GetString()!))
            .ToArray();

        var rounds = await RoundsAsync(client, url, cancellation);
        var effort = BenchmarkEffort.Of(rounds.Count, elapsed, rounds, null);
        var run = new BenchmarkRun(HexId.New(), schedule.Cohort.Digest(), schedule.Cohort.Revision, slot.CaseId,
            slot.Arm, slot.Repeat, slot.Order, modelDigest,

            // The artifact is hashed by the benchmark's own rule, so a trial's source is bound the same
            // way a frozen starting artifact is, and a renamed file is a different artifact.
            files.Length > 0 ? BenchmarkCohortFile.Artifact(files) : Sha256Hex.Of("").Value, id,
            effort.InferenceCalls, effort.ElapsedSeconds, null, effort.PromptTokens, effort.CompletionTokens,
            effort.RepairAttempts);
        return new Aei1TrialOutcome(slot, run.Require(schedule.Cohort), null);
    }

    private async Task EnableCaptureAsync(string id, ProjectId projectId, CancellationToken cancellation)
    {
        var store = new EfObservatoryCaptureStore(
            host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>(), TimeProvider.System);
        var initial = await store.ReadPolicyAsync(projectId, cancellation);
        using var consent = host.CreateAuthenticatedClient();
        consent.BaseAddress = new Uri("http://127.0.0.1:12345");
        consent.DefaultRequestHeaders.Add("Origin", consent.BaseAddress!.GetLeftPart(UriPartial.Authority));
        consent.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        consent.DefaultRequestHeaders.Add("X-CodingAssistant-Client", "observatory-recording");
        using var response = await consent.PutAsJsonAsync($"/api/projects/{id}/observatory/recording", new
        {
            expectedRevision = initial.Revision,
            level = RecordingLevel.FullProtocol.ToString(),
            confirmation = initial.ConfirmationFor(RecordingLevel.FullProtocol),
        }, cancellation);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> RecommendAndApproveTrialAsync(HttpClient client, string url,
        int version, string sha, string topic, CancellationToken cancellation)
    {
        var proposal = await Json(await client.PostAsJsonAsync(url + "/architecture-decisions/recommend",
            new { schemaVersion = 1, specificationVersion = version, specificationSha256 = sha, topic, expectedRevision = 0 },
            cancellation));
        var hash = proposal.GetProperty("proposalSha256").GetString()
            ?? throw new InvalidOperationException("The architecture proposal has no digest.");
        var selected = proposal.GetProperty("recommendedOptionId").GetString()
            ?? throw new InvalidOperationException("The architecture proposal has no recommended option.");
        if (!proposal.GetProperty("options").EnumerateArray().Any(option =>
                option.GetProperty("id").GetString() == selected))
        {
            throw new InvalidOperationException("The architecture proposal recommended an option it did not declare.");
        }

        return await Json(await client.PostAsJsonAsync($"{url}/architecture-decisions/{topic}/review", new
        {
            schemaVersion = 1,
            expectedRevision = 1,
            proposalSha256 = hash,
            action = "Approve",
            selectedOptionId = selected,
            confirmation = "APPROVE " + hash,
        }, cancellation));
    }

    /// <summary>
    /// What each round reported, from the host's own observation of the provider. A round that did not
    /// report its tokens is carried as absent, which is what makes the whole total absent: a sum over
    /// the rounds that happened to report reads as a measurement of the trial when it is not one.
    /// </summary>
    private static async Task<IReadOnlyList<(int? Prompt, int? Completion)>> RoundsAsync(HttpClient client, string url,
        CancellationToken cancellation)
    {
        using var read = await client.GetAsync(url + "/observatory/invocations", cancellation);
        if (read.StatusCode == HttpStatusCode.NotFound)
        {
            // This host keeps no invocation history, so no round reported anything, and the trial's
            // token total is absent rather than zero. Requiring the history to be there is the real
            // runner's job, before it spends the owner's host on trials.
            return [];
        }

        var history = await Json(read);
        var watermark = history.GetProperty("watermark").GetInt64();
        var invocations = new List<JsonElement>();
        AddInvocations(history, invocations);
        var nextAfter = history.TryGetProperty("nextAfter", out var firstNext) &&
            firstNext.ValueKind == JsonValueKind.Number ? firstNext.GetInt64() : (long?)null;
        while (nextAfter is { } after)
        {
            using var page = await client.GetAsync(url + "/observatory/invocations?after=" + after, cancellation);
            var next = await Json(page);
            AddInvocations(next, invocations);
            nextAfter = next.TryGetProperty("nextAfter", out var following) &&
                following.ValueKind == JsonValueKind.Number ? following.GetInt64() : (long?)null;
        }

        if (invocations.Count == 0)
        {
            return [];
        }

        var rounds = new List<(int?, int?)>();
        foreach (var invocation in invocations)
        {
            var detail = await client.GetFromJsonAsync<JsonElement>(
                $"{url}/observatory/invocations/{invocation.GetProperty("invocationId").GetString()}?watermark={watermark}",
                cancellation);
            foreach (var row in detail.GetProperty("events").EnumerateArray())
            {
                var payload = row.GetProperty("payload");
                if (payload.GetProperty("stage").GetString() != "ProviderObserved")
                {
                    continue;
                }

                var completion = payload.GetProperty("provider").GetProperty("completion");
                rounds.Add((Count(completion, "promptEvalCount"), Count(completion, "evalCount")));
            }
        }

        return rounds;

        static void AddInvocations(JsonElement page, List<JsonElement> target)
        {
            if (page.TryGetProperty("invocations", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                target.AddRange(entries.EnumerateArray());
            }
        }

        static int? Count(JsonElement completion, string field) =>
            completion.ValueKind == JsonValueKind.Object && completion.TryGetProperty(field, out var value) &&
                value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count)
                ? count
                : null;
    }
}
