using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Agents.Ollama;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Inference;
using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Knowledge;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using CodingAssistant.Infrastructure.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Every project that uses this host is limited, because more tests at once are slower. Measured for the Host
// tests on a computer with 28 logical processors: 128 seconds with 4 at once, 223 seconds with 28.
[assembly: Xunit.v3.Parallelization(MaxThreads = 4)]

namespace CodingAssistant.Host.Tests;

/// <summary>
/// Hosts the real v2 app in memory: real startup (private storage, migrations, job recovery)
/// on a temporary data directory, plus a test job handler and a log capture. A host on its own fresh
/// directory starts from <see cref="PreparedDatabase"/>; one opened on a named directory runs the migrations itself.
/// </summary>
public sealed class TestHost : WebApplicationFactory<Program>
{
    public const string OwnerToken = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly string _dataDirectory;
    private readonly bool _retainDataDirectory;
    private readonly bool _startsFromPreparedDatabase;

    public TestHost() : this(null, false)
    {
    }

    /// <summary>Starts a host on a fresh data directory, or on an existing one to model a restart.</summary>
    private TestHost(string? dataDirectory, bool retainDataDirectory)
    {
        _dataDirectory = dataDirectory ?? Path.Combine(Path.GetTempPath(), "ca-v2-test-" + Guid.NewGuid().ToString("N"));
        _retainDataDirectory = retainDataDirectory;
        _startsFromPreparedDatabase = dataDirectory is null;
    }

    /// <summary>Starts a host that can be reopened on the same data directory after the first one is disposed.</summary>
    public static TestHost Open(string? dataDirectory = null, bool retainDataDirectory = false,
        Action<IServiceCollection>? qualificationServices = null, bool knowledgeEnabled = false, int mcpFixturePort = 0,
        bool roleObservationEnabled = false, bool documentationFixture = false) =>
        new(dataDirectory, retainDataDirectory)
        {
            QualificationServices = qualificationServices,
            KnowledgeEnabled = knowledgeEnabled,
            DocumentationFixtureEnabled = documentationFixture,
            McpFixturePort = mcpFixturePort,
            ObservatoryEnabled = roleObservationEnabled,
            RoleObservationEnabled = roleObservationEnabled,
        };

    /// <summary>The data directory this host uses. A later host on it sees this host's durable state.</summary>
    public string DataDirectory => _dataDirectory;

    /// <summary>Models the fake local catalog reports as installed.</summary>
    public static readonly string[] InstalledModels = ["qwen2.5-coder:14b", "qwen3-coder:30b", "small:3b"];

    public CapturedLogs Logs { get; } = new();

    public BlockingJobHandler Blocking { get; } = new();

    public ScriptedChat Chat { get; } = new();

    public bool ObservatoryEnabled { get; init; }

    public bool RoleObservationEnabled { get; init; }

    public bool KnowledgeEnabled { get; init; }

    public int McpFixturePort { get; init; }

    public bool ProtectedCaptureEnabled { get; init; }

    public bool QualificationNormalLogging { get; init; }

    public string? QualificationWebRoot { get; init; }

    public Func<ScriptedChat, ILoggerFactory, IChatClientFactory>? QualificationChatFactory { get; init; }

    internal Action<IServiceCollection>? QualificationServices { get; init; }

    public FixtureArchiveDownloader Archives { get; } = new();

    /// <summary>
    /// Stands in for an enabled reader. It is only registered when a test asks for it, so that a host
    /// left alone keeps the real one, which refuses because the owner has not enabled fetching.
    /// </summary>
    public FixtureDocumentationFetcher Documentation { get; } = new();

    public bool DocumentationFixtureEnabled { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (_startsFromPreparedDatabase && !Directory.Exists(_dataDirectory))
        {
            PreparedDatabase.WriteTo(_dataDirectory);
        }

        if (QualificationWebRoot is not null)
        {
            builder.UseContentRoot(QualificationWebRoot);
        }

        builder.UseSetting("CodingAssistant:OwnerToken", OwnerToken);
        builder.UseSetting("CodingAssistant:Models:Interview", "qwen2.5-coder:14b");
        builder.UseSetting("CodingAssistant:Models:Reviewer", "qwen3-coder:30b");
        builder.UseSetting("CodingAssistant:Models:Qa", "small:3b");
        builder.UseSetting("CodingAssistant:DataDirectory", _dataDirectory);
        if (ObservatoryEnabled)
        {
            builder.UseSetting("CodingAssistant:ObservatoryEnabled", "true");
        }

        builder.UseSetting("CodingAssistant:ObservatoryRoleCoverageEnabled", RoleObservationEnabled ? "true" : "false");
        builder.UseSetting("CodingAssistant:KnowledgeEnabled", KnowledgeEnabled ? "true" : "false");
        if (McpFixturePort != 0)
        {
            builder.UseSetting("CodingAssistant:McpFixtureEnabled", "true");
            builder.UseSetting("CodingAssistant:McpFixturePort", McpFixturePort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        builder.UseSetting("CodingAssistant:ObservatoryProtectedCaptureEnabled", ProtectedCaptureEnabled ? "true" : "false");
        builder.ConfigureLogging(logging =>
        {
            if (QualificationNormalLogging)
            {
                logging.SetMinimumLevel(LogLevel.Information);
            }
            else
            {
                // Only the capture: printing every trace message as well made a run log about 170 MB.
                logging.ClearProviders().AddProvider(Logs).SetMinimumLevel(LogLevel.Trace);
            }
        });
        builder.ConfigureTestServices(services =>
        {
            // Preserve explicit model overrides used by existing actual-model qualification hosts.
            var fixtureDefaults = (ModelDefaults)services.Last(d => d.ServiceType == typeof(ModelDefaults)).ImplementationInstance!;
            fixtureDefaults.AllowFixtureProjectChoices = true;
            services.AddSingleton<IJobHandler, EchoJobHandler>();
            services.AddSingleton<IJobHandler>(Blocking);
            services.AddSingleton<IModelCatalog>(new FixedCatalog(InstalledModels));
            services.AddSingleton<IChatClientFactory>(provider =>
                QualificationChatFactory?.Invoke(Chat, provider.GetRequiredService<ILoggerFactory>()) ?? Chat);
            if (DocumentationFixtureEnabled)
            {
                services.AddSingleton<Application.Knowledge.IDocumentationFetcher>(Documentation);
            }

            services.AddSingleton<Application.Atlas.IGitHubArchiveDownloader>(Archives);
            services.AddSingleton<Application.Atlas.IGitHubNewestCommit>(Archives);
            // No test may start a container because the owner's own safety check happened to pass.
            services.AddSingleton(new WebTestRunnerOptions(null, Path.Combine(_dataDirectory, "no-docker-safety.json")));
            QualificationServices?.Invoke(services);
        });
    }

    /// <summary>
    /// A differently configured host on this host's data directory while both are up. The product refuses
    /// that, because startup recovery would interrupt this host's jobs; use it only when none are unfinished.
    /// </summary>
    public WebApplicationFactory<Program> Alongside(Action<IWebHostBuilder> configure)
    {
        _ = Services; // Starts this host first, so it creates the private data directory.
        var separate = Directory.CreateDirectory(Path.Combine(_dataDirectory, "alongside")).FullName;
        return WithWebHostBuilder(builder =>
        {
            configure(builder);
            builder.ConfigureTestServices(services => services.AddSingleton(_ => new DataDirectoryLease(separate)));
        });
    }

    public HttpClient CreateAuthenticatedClient(string token = OwnerToken)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Creates a project through the API.</summary>
    public async Task<Project> SeedProjectAsync(string title = "Test project", string objective = "Test objective")
    {
        var response = await CreateAuthenticatedClient().PostAsJsonAsync("/api/projects",
            new { requestId = HexId.New(), title, objective });
        response.EnsureSuccessStatusCode();
        var id = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString();
        var contexts = Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await contexts.CreateDbContextAsync();
        var project = await context.Projects.SingleAsync(p => p.Id == new ProjectId(id!));
        project.SetLanguageTarget(new ProjectLanguageTarget(DocumentationLanguage.Python, "3.13", "CPython",
            DocumentationStability.Stable), project.Revision);
        await context.SaveChangesAsync();
        return project;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && !_retainDataDirectory && Directory.Exists(_dataDirectory))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }
}

/// <summary>Succeeds, or throws when the payload asks it to, so tests can drive both paths.</summary>
internal sealed class EchoJobHandler : IJobHandler
{
    public const string Kind = "test.echo";

    string IJobHandler.Kind => Kind;

    public Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation) =>
        job.Payload<EchoPayload>().Throw
            ? throw new InvalidOperationException("Echo handler failure requested by the test")
            : Task.FromResult(JobOutcome.Success);
}

internal sealed record EchoPayload(bool Throw);

/// <summary>Holds its job running until released, so tests can observe a busy project.</summary>
public sealed class BlockingJobHandler : IJobHandler
{
    public const string Kind = "test.block";

    private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Started { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    string IJobHandler.Kind => Kind;

    public async Task<JobOutcome> RunAsync(JobContext job, CancellationToken cancellation)
    {
        Started.TrySetResult();
        await _release.Task.WaitAsync(cancellation);
        return JobOutcome.Success;
    }

    public void Release()
    {
        _release.TrySetResult();
        _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

internal sealed class FixedCatalog(string[] installed) : IModelCatalog
{
    public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<string>>(installed);

    /// <summary>A stable digest per model name, as an unchanged local model would report.</summary>
    public Task<string?> DigestAsync(string model, CancellationToken cancellation) =>
        Task.FromResult<string?>(installed.Contains(model) ? Sha256Hex.Of("digest:" + model).Value : null);
}

/// <summary>Captures every log message and exception text written by the host.</summary>
public sealed class CapturedLogs : ILoggerProvider
{
    public ConcurrentQueue<string> Entries { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturedLogs owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            owner.Entries.Enqueue($"{logLevel} {category}: {formatter(state, exception)} {exception}");
    }
}

/// <summary>A local-model stand-in: interview turns get a numbered question, drafts a fixed specification.</summary>
public sealed class ScriptedChat : IChatClientFactory, IChatClient
{
    // Deliberately different questions: similar ones would trip the repeated-question guard.
    private static readonly string[] Questions =
    [
        "Who will use the notes app day to day?",
        "Which devices must be supported offline?",
        "How should search results be ranked?",
        "What happens when two edits conflict?",
        "Which export formats matter for backups?",
    ];

    private int _questions;
    private int _engineerCalls;
    private int _decisionCalls;
    private int _triageCalls;
    private int _lineageRecheckCalls;

    public int LineageRecheckCalls => Volatile.Read(ref _lineageRecheckCalls);
    public ReplyGate? LineageRecheckGate { get; set; }
    public string LineageRecheckReply { get; set; } = """{"verdict":"Addressed","rationale":"The repaired source no longer contains the cited concern."}""";

    public int TriageCalls => Volatile.Read(ref _triageCalls);
    public ReplyGate? TriageGate { get; set; }

    /// <summary>Classification answers to use before falling back to <see cref="TriageReply"/>.</summary>
    public ConcurrentQueue<string> TriageReplies { get; } = new();

    public string TriageReply { get; set; } = """{"classification":"ImplementationDefect","rationale":"The cited listing logic needs a scoped correction.","rootCauseHypothesis":"The entry point may omit persisted notes."}""";

    public int DecisionCalls => Volatile.Read(ref _decisionCalls);
    public ReplyGate? DecisionGate { get; set; }

    /// <summary>Decision answers to use before falling back to <see cref="DecisionReply"/>.</summary>
    public ConcurrentQueue<string> DecisionReplies { get; } = new();

    /// <summary>A scripted decision that behaves like a request the transport gave up on.</summary>
    public const string NoAnswer = "<no answer>";
    public const string AbortedAnswer = "<aborted answer>";

    public ReplyGate? DelegatedReviewGate { get; set; }
    public string DecisionReply { get; set; } = """{"toAgent":"ProductOwner","kind":"ReviewRequested","summary":"Inspect the saved source independently.","requestedRole":"LeadSoftwareEngineer"}""";

    /// <summary>Holds a Software Engineer answer in flight: the call signals <see cref="Entered"/> and waits for <see cref="Release"/>.</summary>
    public sealed class ReplyGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>When set, Software Engineer calls wait on this gate before answering; a test must restore it to null.</summary>
    public ReplyGate? EngineerGate { get; set; }

    /// <summary>How many Software Engineer calls have started; a repair must never call the model twice.</summary>
    public int EngineerCalls => Volatile.Read(ref _engineerCalls);

    public ConcurrentQueue<string> SystemPrompts { get; } = new();

    /// <summary>The Solution Architect's reply (both options are valid for either topic).</summary>
    public const string Recommendation = """
        {"recommendedOptionId":"static-site","rationale":"A static page is the smallest thing that works offline.",
         "options":[{"id":"static-site","label":"Static site","benefit":"Simple to host offline","tradeoff":"No server logic","runtimeProfileId":"static-web"},
                    {"id":"small-api","label":"Small local API","benefit":"Room for server logic","tradeoff":"More moving parts","runtimeProfileId":null}]}
        """;

    /// <summary>The Technical Lead's reply.</summary>
    public const string Plan = """
        {"summary":"Build the notes page first, then add storage.",
         "tasks":[{"id":"notes-page","title":"Notes page","description":"Write the page markup and script.","dependsOn":[],
                   "acceptanceCriteria":["The page lists saved notes"]}],
         "testStrategy":["Open the page and add a note"],"risks":[]}
        """;

    /// <summary>The Software Engineer's valid reply for the first (static-web) task.</summary>
    public const string Implementation = """
        {"summary":"Creates the notes page entry point.","files":[{"path":"index.html","purpose":"Browser entry point",
         "content":"<!doctype html><html><body><h1>Notes</h1><script>const notes = [];</script></body></html>"}],
         "verificationNotes":["Open the page and add a note"]}
        """;

    /// <summary>Per-call Software Engineer answers, used before <see cref="EngineerReply"/>. Each step may gate its own call.</summary>
    public ConcurrentQueue<(string Reply, ReplyGate? Gate)> EngineerScript { get; } = new();

    /// <summary>The Technical Lead answer; a test may replace it with a multi-task plan and must restore it.</summary>
    public string PlanReply { get; set; } = Plan;

    /// <summary>The Technical Lead answer to an operational work-plan reorganization call; null answers with <see cref="PlanReply"/>.</summary>
    public string? TechnicalLeadReorganizationReply { get; set; }

    /// <summary>What the Software Engineer answers; a test may change it and must restore it.</summary>
    public string EngineerReply { get; set; } = Implementation;

    /// <summary>The Software Engineer's valid reply for the second (static-web) task.</summary>
    public const string AppReply = """
        {"summary":"Adds the notes logic.","files":[{"path":"app.js","purpose":"Interactive application logic",
         "content":"const notes = []; function addNote(text) { notes.push(text); }"}],
         "verificationNotes":["Add a note and see it listed"]}
        """;

    /// <summary>A two-task plan: the second task depends on the first.</summary>
    public const string TwoTaskPlan = """
        {"summary":"Build the notes page, then its logic.",
         "tasks":[{"id":"notes-page","title":"Notes page","description":"Write the page markup.","dependsOn":[],
                   "acceptanceCriteria":["The page exists"]},
                  {"id":"notes-logic","title":"Notes logic","description":"Write the note script.","dependsOn":["notes-page"],
                   "acceptanceCriteria":["A note can be added"]}],
         "testStrategy":["Open the page and add a note"],"risks":[]}
        """;

    /// <summary>The draft model's default manifest: two static-web files.</summary>
    public const string Manifest = """
        {"files":[{"path":"index.html","purpose":"Browser entry point"},{"path":"app.js","purpose":"Interactive application logic"}]}
        """;

    /// <summary>Manifest replies to use before falling back to <see cref="Manifest"/> (a test may queue malformed ones).</summary>
    public ConcurrentQueue<string> ManifestReplies { get; } = new();

    public Dictionary<string, string> LeadFileReplies { get; } = new(StringComparer.Ordinal);

    private int _behavioralReviewCalls;
    public int BehavioralReviewCalls => Volatile.Read(ref _behavioralReviewCalls);
    public ReplyGate? BehavioralReviewGate { get; set; }
    public ConcurrentQueue<string> BehavioralReviewReplies { get; } = new();

    public string BehavioralReviewReply { get; set; } = """
        {"verdict":"UnableToDetermine","rationale":"The trusted evaluator does not establish coverage of this criterion."}
        """;

    /// <summary>What the model answers for every part of a project guide.</summary>
    public string GuideReply { get; set; } = """
        {"statements":[{"text":"An order can be placed.","path":"Sample/Order.cs","startLine":1,"endLine":2},
                       {"text":"This place does not exist.","path":"Sample/Missing.cs","startLine":1,"endLine":2}]}
        """;

    /// <summary>The test list that the model proposes for a page.</summary>
    public string WebTestReply { get; set; } = """
        {"tests":[{"title":"The heading is shown","criterionId":"notes-page:1","steps":[{"action":"expect","target":"","value":"Notes"}]},
                  {"title":"A wrong amount","criterionId":"notes-page:1","steps":[{"action":"expect","target":"","value":"12.00"}]}]}
        """;

    public ReplyGate? WebTestGate { get; set; }

    public ReplyGate? GuideGate { get; set; }

    public ConcurrentQueue<string> GuideMessages { get; } = new();

    /// <summary>Answers about a requested change, one for each model call.</summary>
    public ConcurrentQueue<string> ChangeReplies { get; } = new();

    public ConcurrentQueue<string> ReviewReplies { get; } = new();

    /// <summary>Everything a review call put in front of the model, so a test can check what it was shown.</summary>
    public ConcurrentQueue<string> ReviewMessages { get; } = new();

    public string LeadReply { get; set; } = """{"disposition":"Approved","summary":"No static concerns were found.","findings":[]}""";

    /// <summary>The Lead answer to a recheck, which asks for verdicts. Null means the Lead answers with <see cref="LeadReply"/>.</summary>
    public string? LeadRecheckReply { get; set; }

    public string QaReply { get; set; } = """{"summary":"Static QA of saved notes source only.","findings":[],"manualChecks":["Open the page and create a note."],"implementationEvidence":[],"crossFileObservations":[]}""";

    public IChatClient Create(string model, AgentPurpose purpose) => purpose switch
    {
        AgentPurpose.DraftPlan => new Fixed(this, ManifestReplies.TryDequeue(out var reply) ? reply : Manifest),
        AgentPurpose.DraftFile => new Fixed(this, "<!doctype html><p>draft source</p>"),
        AgentPurpose.HtmlPreview => new Fixed(this, "<!DOCTYPE html><html><body><h1>Offline notes</h1></body></html>"),
        AgentPurpose.SoftwareEngineer => EngineerScript.TryDequeue(out var step)
            ? new GatedFixed(this, step.Reply, step.Gate)
            : new GatedFixed(this, EngineerReply, EngineerGate),
        AgentPurpose.LeadSoftwareEngineer => new LeadRouted(this),
        AgentPurpose.QaEngineer or AgentPurpose.BehavioralContractReview => new QaRouted(this),
        AgentPurpose.Specification => new Fixed(this, "# Offline notes\n\n## Goal\n" + new string('x', 400)),
        AgentPurpose.Architecture => new Fixed(this, Recommendation),
        AgentPurpose.TechnicalLead => new TechnicalLeadRouted(this),
        AgentPurpose.ProjectGuide => new GuideRouted(this),
        AgentPurpose.ProjectChange => new Fixed(this, ChangeReplies.TryDequeue(out var answer) ? answer : "{}"),
        AgentPurpose.ProjectReview => new Recorded(this, ReviewMessages,
            ReviewReplies.TryDequeue(out var reviewed) ? reviewed : "{}"),
        AgentPurpose.WebTestList => new GatedFixed(this, WebTestReply, WebTestGate),
        _ => this,
    };

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        SystemPrompts.Enqueue(options?.Instructions ?? "");
        var n = Interlocked.Increment(ref _questions);
        var json = JsonSerializer.Serialize(new
        {
            message = Questions[(n - 1) % Questions.Length],
            readyForSpecification = false,
            choice = new { kind = "single", options = new[] { "First option", "Second option" } }
        });
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, json)));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    /// <summary>A gated answer ignores cancellation on purpose: it models a late model reply that arrives after a stop.</summary>
    private sealed class GatedFixed(ScriptedChat owner, string answer, ReplyGate? gate) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            owner.SystemPrompts.Enqueue(options?.Instructions ?? "");
            Interlocked.Increment(ref owner._engineerCalls);
            if (gate is not null)
            {
                gate.Entered.TrySetResult();
                await gate.Release.Task;
            }

            return new ChatResponse(new ChatMessage(ChatRole.Assistant, answer));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    /// <summary>Answers a recheck (its instructions ask for verdicts) with <see cref="LeadRecheckReply"/>, and any other Lead call with <see cref="LeadReply"/>.</summary>
    private sealed class TechnicalLeadRouted(ScriptedChat owner) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var instructions = options?.Instructions ?? "";
            owner.SystemPrompts.Enqueue(instructions);
            if (instructions.Contains("Coordinate the exact assigned work as Technical Lead.", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref owner._decisionCalls);
                if (owner.DecisionGate is { } gate)
                {
                    gate.Entered.TrySetResult();
                    await gate.Release.Task;
                }

                var decision = owner.DecisionReplies.TryDequeue(out var scripted) ? scripted : owner.DecisionReply;
                return decision == NoAnswer ? throw new DomainException(ErrorCode.LocalModelUnavailable)
                    : decision == AbortedAnswer ? throw new DomainException(ErrorCode.ModelOutputAborted)
                    : new ChatResponse(new ChatMessage(ChatRole.Assistant, decision));
            }

            if (instructions.Contains("Classify the exact independent review finding as Technical Lead.", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref owner._triageCalls);
                if (owner.TriageGate is { } triageGate)
                {
                    triageGate.Entered.TrySetResult();
                    await triageGate.Release.Task;
                }

                return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    owner.TriageReplies.TryDequeue(out var triage) ? triage : owner.TriageReply));
            }

            var reorganization = instructions.Contains("operational work plan", StringComparison.Ordinal)
                ? owner.TechnicalLeadReorganizationReply
                : null;
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, reorganization ?? owner.PlanReply));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class GuideRouted(ScriptedChat owner) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            owner.SystemPrompts.Enqueue(options?.Instructions ?? "");
            owner.GuideMessages.Enqueue(string.Join('\n', messages.Select(m => m.Text)));
            if (owner.GuideGate is { } gate)
            {
                gate.Entered.TrySetResult();
                await gate.Release.Task;
            }

            return new ChatResponse(new ChatMessage(ChatRole.Assistant, owner.GuideReply));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class QaRouted(ScriptedChat owner) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var instructions = options?.Instructions ?? "";
            owner.SystemPrompts.Enqueue(instructions);
            if (instructions.Contains("BEHAVIORAL CONTRACT REVIEW:", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref owner._behavioralReviewCalls);
                if (owner.BehavioralReviewGate is { } behavioralGate)
                {
                    behavioralGate.Entered.TrySetResult();
                    await behavioralGate.Release.Task;
                }

                return new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    owner.BehavioralReviewReplies.TryDequeue(out var behavioralReply) ? behavioralReply : owner.BehavioralReviewReply));
            }

            if (instructions.Contains("LINEAGE RECHECK:", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref owner._lineageRecheckCalls);
                if (owner.LineageRecheckGate is { } gate)
                {
                    gate.Entered.TrySetResult();
                    await gate.Release.Task;
                }

                return new ChatResponse(new ChatMessage(ChatRole.Assistant, owner.LineageRecheckReply));
            }

            return new ChatResponse(new ChatMessage(ChatRole.Assistant, owner.QaReply));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class LeadRouted(ScriptedChat owner) : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var instructions = options?.Instructions ?? "";
            owner.SystemPrompts.Enqueue(instructions);
            if (owner.DelegatedReviewGate is { } gate)
            {
                gate.Entered.TrySetResult();
                await gate.Release.Task;
            }

            if (instructions.Contains("LINEAGE RECHECK:", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref owner._lineageRecheckCalls);
                if (owner.LineageRecheckGate is { } recheckGate)
                {
                    recheckGate.Entered.TrySetResult();
                    await recheckGate.Release.Task;
                }

                return new ChatResponse(new ChatMessage(ChatRole.Assistant, owner.LineageRecheckReply));
            }

            var recheck = instructions.Contains("verdicts", StringComparison.Ordinal) ? owner.LeadRecheckReply : null;
            var assigned = owner.LeadFileReplies.FirstOrDefault(pair => messages.Any(message =>
                message.Text?.StartsWith("ASSIGNED FILE (data): " + pair.Key + "\n", StringComparison.Ordinal) == true));
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, recheck ?? assigned.Value ?? owner.LeadReply));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    /// <summary>A fixed answer that also keeps what it was asked, for a test that checks the prompt itself.</summary>
    private sealed class Recorded(ScriptedChat owner, ConcurrentQueue<string> asked, string answer) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            owner.SystemPrompts.Enqueue(options?.Instructions ?? "");
            asked.Enqueue((options?.Instructions ?? "") + "\n" + string.Join('\n', messages.Select(message => message.Text)));
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class Fixed(ScriptedChat owner, string answer) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            owner.SystemPrompts.Enqueue(options?.Instructions ?? "");
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Serves one fixture archive for any commit and records what was asked for (the v1 smoke test's
/// <c>AtlasFixtureDownloader</c>). No network is used.
/// </summary>
/// <summary>
/// Answers with checked-in pages instead of opening an address. It still refuses an address the profile
/// does not cover, because the canonical check is the fetcher's first act and this keeps it.
/// </summary>
public sealed class FixtureDocumentationFetcher : Application.Knowledge.IDocumentationFetcher
{
    /// <summary>What a page at an address contains. An address with no entry here is reported missing.</summary>
    public ConcurrentDictionary<string, string> Pages { get; } = new(StringComparer.Ordinal);

    public DateTimeOffset RetrievedUtc { get; set; } = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

    public List<string> Requested { get; } = [];

    public Task<IReadOnlyList<Application.Knowledge.DocumentationFetch>> FetchAsync(
        Domain.Knowledge.DocumentationProfile profile, string version, IReadOnlyList<string> urls,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(urls);
        if (urls.Count == 0 || urls.Count > profile.MaximumPagesPerFetch)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var pages = new List<Application.Knowledge.DocumentationFetch>();
        foreach (var url in urls)
        {
            var canonical = Domain.Knowledge.DocumentationPath.Canonical(profile, version, url);
            Requested.Add(canonical);
            pages.Add(new Application.Knowledge.DocumentationFetch(canonical,
                Pages.TryGetValue(canonical, out var html)
                    ? html
                    : throw new DomainException(ErrorCode.DocumentationFetchFailed),
                RetrievedUtc));
        }

        return Task.FromResult<IReadOnlyList<Application.Knowledge.DocumentationFetch>>(pages);
    }
}

public sealed class FixtureArchiveDownloader : Application.Atlas.IGitHubArchiveDownloader, Application.Atlas.IGitHubNewestCommit
{
    private int _downloads;

    public int Downloads => _downloads;

    public static string Newest { get; } = new('e', 40);

    public Task<string> FindAsync(string owner, string repo, CancellationToken cancellation) => repo == "Missing"
        ? Task.FromException<string>(new DomainException(ErrorCode.AtlasRepositoryNotAccessible))
        : Task.FromResult(Newest);

    public Domain.Atlas.GitHubCommit? Last { get; private set; }

    /// <summary>Commits GitHub does not have; asking for one fails as a missing public commit does.</summary>
    public ConcurrentDictionary<string, byte> Missing { get; } = new(StringComparer.Ordinal);

    /// <summary>The v1 fixture: three source files under a root folder, plus a dependency and an image that are excluded.</summary>
    public static byte[] Archive { get; } = Build(
        ("Sample-root/Sample/App.csproj", "<Project/>"),
        ("Sample-root/Sample/Order.cs", "namespace Sample;\npublic class Order { public void Place() {} }"),
        ("Sample-root/Sample/client.ts", "export const task = 7;"),
        ("Sample-root/node_modules/dependency.js", "untrusted dependency"),
        ("Sample-root/Assets/image.png", "not source"));

    /// <summary>What the next download returns.</summary>
    public byte[] Served { get; set; } = Archive;

    public Task<byte[]> DownloadAsync(Domain.Atlas.GitHubCommit commit, CancellationToken cancellation)
    {
        Interlocked.Increment(ref _downloads);
        Last = commit;
        return Missing.ContainsKey(commit.Commit)
            ? Task.FromException<byte[]>(new DomainException(ErrorCode.AtlasRepositoryNotAccessible))
            : Task.FromResult(Served);
    }

    public static byte[] Build(params (string Name, string Content)[] entries)
    {
        using var output = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = zip.CreateEntry(name);
                entry.ExternalAttributes = 0x81A4 << 16; // A regular file (rw-r--r--), as in the v1 fixture.
                using var writer = new StreamWriter(entry.Open());
                writer.Write(content);
            }
        }

        return output.ToArray();
    }
}
