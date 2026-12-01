using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IO.Compression;
using System.Text.Json;
using CodingAssistant.Api;
using Microsoft.Extensions.AI;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

// The HTTP negative skill test must exercise a genuinely non-MAF adapter.
// No live Ollama calls are permitted in this model-free suite.
sealed class Phase2RejectUnexpectedInterview : IInterviewModel
{
    public Task<InterviewReply> AskAsync(string objective,
        IReadOnlyList<InterviewMessage> messages, string model,
        CancellationToken cancellation) =>
        throw new InvalidOperationException("Unexpected interview model invocation");
    public Task<string> DraftAsync(string objective,
        IReadOnlyList<InterviewMessage> messages, string model,
        CancellationToken cancellation) =>
        throw new InvalidOperationException("Unexpected specification model invocation");
}

sealed class Phase2Catalog : IOllamaModelCatalog
{
    public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<string>>(new[] { "qwen3.5:4b", "qwen2.5-coder:14b" });
}
sealed class Phase2Advisor : IArchitectureAdvisor
{
    public Task<ArchitectureRecommendation> RecommendAsync(
        string objective, string approvedSpecification, string model,
        string topic, CancellationToken cancellation)
    {
        if (model != "qwen3.5:4b" || topic != "architecture-style" ||
            !objective.Contains("calculator", StringComparison.OrdinalIgnoreCase) ||
            !approvedSpecification.Contains("offline", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Advisor received wrong approved task/model context");
        return Task.FromResult(new ArchitectureRecommendation(
            "minimal-modules", "Keep offline calculation behavior straightforward.",
            new ArchitectureOption[] {
                new("minimal-modules", "Small modules",
                    "Direct and testable", "More manual boundaries", null),
                new("clean-layers", "Layered structure",
                    "Stricter dependencies", "More files and boilerplate", null)
            }));
    }
}


sealed class Phase2DraftModel : IProjectDraftModel
{
    public bool ReturnWrongStack { get; set; }
    public bool OmitIndex { get; set; }
    public bool RecoverOnCorrection { get; set; }
    public bool InvalidMetadata { get; set; }
    public bool InvalidPath { get; set; }
    public bool MalformedManifest { get; set; }
    public bool RecoverInvalidManifest { get; set; }
    public int PlanAttempts { get; private set; }
    public string PlanInput { get; private set; } = "";
    public string WriteInput { get; private set; } = "";

    public Task<IReadOnlyList<PlannedProjectFile>> PlanAsync(
        string objective, string approvedSpecification, string model,
        CancellationToken cancellation)
    {
        PlanInput = approvedSpecification;
        PlanAttempts++;
        var corrective = approvedSpecification.Contains(
            "FILE PLAN CORRECTION REQUIRED:", StringComparison.Ordinal);
        if (!corrective || !RecoverInvalidManifest)
        {
            if (MalformedManifest)
                throw new StoreFailure("INVALID_PROJECT_PLAN");
            if (InvalidMetadata)
                return Task.FromResult<IReadOnlyList<PlannedProjectFile>>(
                    [new PlannedProjectFile("index.html", "x")]);
            if (InvalidPath)
                return Task.FromResult<IReadOnlyList<PlannedProjectFile>>(
                    [new PlannedProjectFile("../outside.js", "Unsafe source path")]);
        }
        if (!corrective || !RecoverOnCorrection)
        {
            if (ReturnWrongStack)
                return Task.FromResult<IReadOnlyList<PlannedProjectFile>>(
                    [new PlannedProjectFile("Program.cs", "Unexpected .NET project")]);
            if (OmitIndex)
                return Task.FromResult<IReadOnlyList<PlannedProjectFile>>(
                    [new PlannedProjectFile("app.js", "Missing browser entry point")]);
        }
        return Task.FromResult<IReadOnlyList<PlannedProjectFile>>(
            [new PlannedProjectFile("index.html", "Offline timer interface"),
             new PlannedProjectFile("app.js", "Keyboard and mouse handlers")]);
    }

    public Task<string> WriteAsync(string objective, string approvedSpecification,
        string model, PlannedProjectFile file, IReadOnlyList<ProjectDraftFile> previous,
        CancellationToken cancellation)
    {
        WriteInput = approvedSpecification;
        return Task.FromResult(file.Path == "index.html"
            ? "<!DOCTYPE html><html><body><button id=\"start\">Start</button><script src=\"app.js\"></script></body></html>"
            : "document.getElementById('start').addEventListener('click', () => {});");
    }
}

sealed class Phase3FakeMafFactory : IMafChatClientFactory
{
    public Queue<string> TechnicalLeadReplies { get; } = new();
    public Queue<string> ArchitectureReplies { get; } = new();
    public Queue<string> InterviewFailures { get; } = new();
    public Queue<string> TechnicalLeadFailures { get; } = new();
    public Queue<string> InterviewReplies { get; } = new();
    public Queue<string> SpecificationFailures { get; } = new();
    public List<string> SpecificationCorrectionPrompts { get; } = [];
    public List<string> SpecificationLastMessages { get; } = [];
    public List<int> SpecificationOwnerDecisionCounts { get; } = [];
    public List<string> InterviewCorrectionPrompts { get; } = [];
    public List<string> TechnicalLeadCorrectionPrompts { get; } = [];
    public List<MafAgentPurpose> Purposes { get; } = [];
    public List<string> Models { get; } = [];
    public int SystemPoliciesSeen { get; private set; }
    public int AllowedToolsSeen { get; private set; }
    public ChatOptions? LastNativeToolOptions { get; private set; }
    public int SkillContextsSeen { get; private set; }

    public IChatClient Create(string model, MafAgentPurpose purpose)
    {
        Purposes.Add(purpose);
        Models.Add(model);
        return new FakeChatClient(this, purpose);
    }

    private sealed class FakeChatClient(
        Phase3FakeMafFactory parent, MafAgentPurpose purpose) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var history = messages.ToArray();
            if (history.Any(m => m.Role.Value == "system" &&
                m.Text?.Contains("You are", StringComparison.Ordinal) == true) ||
                options?.Instructions?.Contains("You are",
                    StringComparison.Ordinal) == true)
                parent.SystemPoliciesSeen++;
            parent.AllowedToolsSeen += options?.Tools?.Count ?? 0;
            if (options?.Tools is { Count: > 0 }) parent.LastNativeToolOptions = options;
            if (history.Any(m => m.Role.Value == "system" &&
                m.Text?.Contains("OWNER-REVIEWED INSTRUCTION CONTEXT", StringComparison.Ordinal) == true) ||
                options?.Instructions?.Contains("OWNER-REVIEWED INSTRUCTION CONTEXT",
                    StringComparison.Ordinal) == true)
                parent.SkillContextsSeen++;
            if (purpose == MafAgentPurpose.Interview)
                parent.InterviewCorrectionPrompts.AddRange(history
                    .Where(m => m.Role == ChatRole.User &&
                        m.Text?.Contains("previous response either repeated",
                            StringComparison.OrdinalIgnoreCase) == true)
                    .Select(m => m.Text!));
            if (purpose == MafAgentPurpose.Specification)
            {
                parent.SpecificationLastMessages.Add(history.Last().Text ?? "");
                parent.SpecificationOwnerDecisionCounts.Add(history.Count(m =>
                    m.Role == ChatRole.User &&
                    m.Text?.StartsWith("Owner requirement decision ",
                        StringComparison.Ordinal) == true));
                parent.SpecificationCorrectionPrompts.AddRange(history
                    .Where(m => m.Role == ChatRole.User &&
                        m.Text?.Contains("previous response was empty",
                            StringComparison.OrdinalIgnoreCase) == true)
                    .Select(m => m.Text!));
                if (parent.SpecificationFailures.Count > 0)
                    throw new StoreFailure(parent.SpecificationFailures.Dequeue());
            }
            if (purpose == MafAgentPurpose.TechnicalLead)
                parent.TechnicalLeadCorrectionPrompts.AddRange(history
                    .Where(m => m.Role == ChatRole.User &&
                        m.Text?.Contains("Reason:", StringComparison.Ordinal) == true)
                    .Select(m => m.Text!));
            if (purpose == MafAgentPurpose.Interview && parent.InterviewFailures.Count > 0)
                throw new StoreFailure(parent.InterviewFailures.Dequeue());
            if (purpose == MafAgentPurpose.TechnicalLead && parent.TechnicalLeadFailures.Count > 0)
                throw new StoreFailure(parent.TechnicalLeadFailures.Dequeue());
            if (purpose == MafAgentPurpose.Architecture && parent.ArchitectureReplies.Count > 0)
                return Task.FromResult(new ChatResponse(new ChatMessage(
                    ChatRole.Assistant, parent.ArchitectureReplies.Dequeue())));
            if (purpose == MafAgentPurpose.Interview &&
                parent.InterviewReplies.Count > 0)
                return Task.FromResult(new ChatResponse(new ChatMessage(
                    ChatRole.Assistant, parent.InterviewReplies.Dequeue())));
            if (purpose == MafAgentPurpose.TechnicalLead &&
                parent.TechnicalLeadReplies.Count > 0)
                return Task.FromResult(new ChatResponse(new ChatMessage(
                    ChatRole.Assistant, parent.TechnicalLeadReplies.Dequeue())));
            var text = purpose switch
            {
                MafAgentPurpose.Interview =>
                    """{"message":"Who are your intended users?","readyForSpecification":false}""",
                MafAgentPurpose.Specification =>
                    ("# Project goal\nAn offline personal notes tracker. " +
                    "## Core workflow\nOne owner saves notes and searches them " +
                    "locally without cloud accounts. " +
                    "## Testable acceptance criteria\nGiven an offline browser, " +
                    "when the user creates a note, the note persists after restart. " +
                    "Given a search phrase, the results contain matching notes. " +
                    "## Constraints\nOnly local data, no remote dependencies."),
                MafAgentPurpose.Architecture =>
                    """{"recommendedOptionId":"static-web","rationale":"Offline browser storage is proportionate.","options":[{"id":"static-web","label":"Static HTML and JavaScript","benefit":"Works offline","tradeoff":"Manual DOM","runtimeProfileId":"static-web"},{"id":"react","label":"React and TypeScript","benefit":"Components","tradeoff":"Build tools","runtimeProfileId":null}]}""",
                MafAgentPurpose.TechnicalLead =>
                    """{"summary":"Build a minimal offline notes application with working controls and persistence.","tasks":[{"id":"create-ui","title":"Create the browser interface","description":"Create accessible controls for notes and search","dependsOn":[],"acceptanceCriteria":["A user can type into the note editor and click Save"]},{"id":"persist-notes","title":"Save notes and wire search","description":"Connect controls to browser local storage and implement search behavior","dependsOn":["create-ui"],"acceptanceCriteria":["Saved notes survive a full page reload","A search returns matching notes"]}],"testStrategy":["Independently check button clicks using keyboard and mouse","Reload and verify persistence"],"risks":["Static Web runtime is not yet independently qualified"]}""",
                _ => throw new Exception("Unknown MAF purpose")
            };
            return Task.FromResult(new ChatResponse(
                new ChatMessage(ChatRole.Assistant, text)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Non-streaming probe.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}

sealed class Phase2TechnicalLeadPlanner : IImplementationPlanner
{
    public int Attempts { get; private set; }

    public Task<ImplementationOutline> PlanAsync(
        string objective, string specification,
        DraftArchitectureReadiness architecture, string model,
        CancellationToken cancellation)
    {
        if (model != "qwen3.5:4b" ||
            !objective.Contains("timer", StringComparison.OrdinalIgnoreCase) ||
            !specification.Contains("offline browser timer", StringComparison.OrdinalIgnoreCase) ||
            !architecture.ReadyForSourceGeneration ||
            architecture.ApprovedChoices.Count != 2 ||
            architecture.ApprovedChoices[0].RuntimeProfileId != "static-web")
            throw new Exception("Technical Lead received wrong owner-approved handoff");
        Attempts++;
        return Task.FromResult(new ImplementationOutline(
            "Implement an offline timer in two separately testable milestones.",
            [
                new ImplementationWorkItem("timer-interface",
                    "Build accessible timer controls",
                    "Implement HTML controls using the approved static web stack.",
                    [],
                    ["Buttons are operable using mouse and keyboard"]),
                new ImplementationWorkItem("timer-state",
                    "Connect timer state behavior",
                    "Write plain JavaScript to manage start pause and reset.",
                    ["timer-interface"],
                    ["Start advances the displayed timer", "Reset returns to zero"])
            ],
            ["Execute independent browser mouse and keyboard checks",
             "Validate static file dependencies without network"],
            ["Static Web execution is not qualified on this host"]));
    }
}

sealed class Phase4EngineeringModel : IEngineeringTaskModel
{
    public bool RoutineMode { get; set; }
    public bool IntroduceRoutineRegression { get; set; }
    public bool RoutineInitialSource { get; set; }
    public TaskCompletionSource<bool>? RoutineGate { get; set; }
    public TaskCompletionSource<bool>? RoutineEntered { get; set; }
    private async Task<EngineeringChangeSet> WaitForRoutineGate(EngineeringChangeSet changes,CancellationToken token)
    {
        RoutineEntered?.TrySetResult(true);
        if(RoutineGate is not null)await RoutineGate.Task.WaitAsync(token);
        return changes;
    }
    public List<string> AssignedIds { get; } = [];
    public int PreviousFileCountOnSecondTask { get; private set; } = -1;

    public Task<EngineeringChangeSet> ImplementAsync(EngineeringTaskInput input,
        CancellationToken cancellation)
    {
        if (input.Plan.Status != "Approved" || !input.Plan.Current ||
            input.Plan.PlanSha256.Length != 64 ||
            input.Plan.Model != "qwen3.5:4b" ||
            !input.Architecture.ReadyForSourceGeneration ||
            input.Architecture.ArchitectureSha256 != input.Plan.ArchitectureSha256)
            throw new Exception("SoftwareEngineer was not given the current approved plan");
        AssignedIds.Add(input.WorkItem.Id);
        if (input.Repair is { } repair)
        {
            if (repair.Findings.Count != 1 ||
                repair.AllowedPaths.Single() != "app.js" ||
                !input.ExistingFiles.Any(f => f.Path == "app.js"))
                throw new Exception("Repair context was not bound to original QA source");
            // End-to-end acceptance uses the same exact-edit materialization
            // as the actual MAF agent, then persists its COMPLETE validated
            // replacement through the existing SQLite/QA coordinator.
            var source = input.ExistingFiles.Single(f => f.Path == "app.js");
            var before = source.Content.TrimEnd('\r', '\n');
            var after = RoutineMode
                ? repair.Findings.Single().Evidence.Contains("routine-one",StringComparison.Ordinal)
                    ? before.Replace("routine-one","routine-fixed-one",StringComparison.Ordinal)
                    : before.Replace("routine-two","routine-fixed-two",StringComparison.Ordinal)
                : before.Replace("console.log('start')",
                    "console.log('repaired start')", StringComparison.Ordinal);
            if (after == before)
                throw new Exception("Fixture repair did not find exact source");
            if(RoutineMode && IntroduceRoutineRegression)
                after+="\nconsole.log('routine-introduced-regression');";
            var edits = JsonSerializer.Serialize(new {
                summary = "Repaired the approved Start handler without modifying browser entry.",
                edits = new[] { new {
                    path = source.Path, oldText = before, newText = after
                } },
                verificationNotes = new[] { "Independently check Start button behavior" }
            });
            var changes=MafSoftwareEngineer.ApplyRepairEdits(edits, repair, input.ExistingFiles);
            return RoutineMode?WaitForRoutineGate(changes,cancellation):Task.FromResult(changes);
        }
        if (input.WorkItem.Id == "timer-interface")
            return Task.FromResult(new EngineeringChangeSet(
                "Created a real browser interface with accessible timer controls.",
                [new EngineeringFileChange("index.html", "Browser entry point",
                    "<!doctype html><html><body><button id='start'>Start</button><script src='app.js'></script></body></html>")],
                ["Open the browser and check keyboard and mouse behavior"]));
        if (input.WorkItem.Id == "timer-state")
        {
            PreviousFileCountOnSecondTask = input.ExistingFiles.Count;
            return Task.FromResult(new EngineeringChangeSet(
                "Connected timer state to the Start button and reset behavior.",
                [new EngineeringFileChange("app.js", "Complete timer interactions",
                    RoutineInitialSource
                        ? "document.getElementById('start').addEventListener('click',()=>{console.log('routine-one');console.log('routine-two');});"
                        : "document.getElementById('start').addEventListener('click', () => { console.log('start'); });")],
                ["Verify timer movement and reset without model claims"]));
        }
        throw new Exception("Unapproved task sent to engineer");
    }
}

sealed class Phase4FakeMafFactory : IMafChatClientFactory
{
    public Queue<string> Responses { get; } = new();
    public Queue<string> Failures { get; } = new();
    public List<string> CorrectionReasons { get; } = [];
    public List<string> UserPrompts { get; } = [];
    public List<string> AtlasObservations { get; } = [];
    public int Attempts { get; private set; }
    public List<MafAgentPurpose> Purposes { get; } = [];
    public List<string> Models { get; } = [];
    public bool SystemPolicySeen { get; private set; }
    public bool NoTools { get; private set; }
    public bool TaskDescriptionSeen { get; private set; }

    public IChatClient Create(string model, MafAgentPurpose purpose)
    {
        Models.Add(model);
        Purposes.Add(purpose);
        return new Fake(this);
    }

    private sealed class Fake(Phase4FakeMafFactory parent) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            parent.Attempts++;
            if (parent.Failures.Count > 0)
                throw new StoreFailure(parent.Failures.Dequeue());
            var history = messages.ToArray();
            parent.UserPrompts.AddRange(history.Where(m => m.Role == ChatRole.User)
                .Select(m => m.Text ?? ""));
            parent.NoTools = options?.Tools is null || options.Tools.Count == 0;
            parent.AtlasObservations.AddRange(history.Where(m =>
                m.Role == ChatRole.User && m.Text?.StartsWith(
                    "HOST CODE ATLAS READ-ONLY RESULT",
                    StringComparison.Ordinal) == true).Select(m => m.Text!));
            parent.CorrectionReasons.AddRange(history
                .Where(m => m.Role == ChatRole.User &&
                    m.Text?.Contains("Reason:", StringComparison.Ordinal) == true)
                .Select(m => m.Text!));
            if (parent.Responses.Count > 0)
                return Task.FromResult(new ChatResponse(new ChatMessage(
                    ChatRole.Assistant, parent.Responses.Dequeue())));
            parent.SystemPolicySeen = (options?.Instructions?.Contains(
                "Professional backstory:", StringComparison.Ordinal) ?? false) ||
                history.Any(m => m.Role.Value == "system" &&
                    m.Text?.Contains("Professional backstory:", StringComparison.Ordinal) == true);
            parent.TaskDescriptionSeen = history.Any(m => m.Role.Value == "user" &&
                m.Text?.Contains("create-ui", StringComparison.Ordinal) == true);
            parent.NoTools = options?.Tools is null || options.Tools.Count == 0;
            return Task.FromResult(new ChatResponse(
                new ChatMessage(ChatRole.Assistant,
                    """{"summary":"Implemented complete browser UI for approved notes task.","files":[{"path":"index.html","purpose":"Complete notes entry point","content":"<!doctype html><html><body><button>Save</button></body></html>"}],"verificationNotes":["Test saving notes in browser later"]}""")));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Task protocol is nonstreaming.");
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}

sealed class Phase5QaModel : IQaSourceReviewer
{
    public bool RoutineMode { get; set; }
    public List<string> ReviewedFiles { get; } = [];
    public List<string> ReviewedSourceStates { get; } = [];
    public List<string> RepairFocusPaths { get; } = [];

    public Task<QaFileAssessment> ReviewAsync(
        QaReviewInput input, CancellationToken cancellation)
    {
        if (!QaReviewStore.IsReviewableSource(
                input.SourceRun.State, input.AllFiles.Count) ||
            input.Plan.Status != "Approved" || !input.Plan.Current ||
            input.Plan.PlanSha256 != input.SourceRun.PlanSha256 ||
            input.Plan.Model != "qwen3.5:4b" ||
            !input.Architecture.ReadyForSourceGeneration ||
            input.Architecture.ArchitectureSha256 != input.Plan.ArchitectureSha256 ||
            input.AllFiles.Count is < 1 or > 2 ||
            !input.AllFiles.Any(f => f.Path == input.File.Path &&
                f.Sha256 == input.File.Sha256))
            throw new Exception("Independent QA received wrong source or stale approval");
        ReviewedFiles.Add(input.File.Path);
        ReviewedSourceStates.Add(input.SourceRun.State);
        if (input.RepairFocus is { Count: > 0 } focus)
        {
            if (input.File.Path != "app.js" ||
                focus.Any(f => f.Path != input.File.Path ||
                    f.Classification != "ImplementationDefect"))
                throw new Exception("Repair QA got foreign file scope or unconfirmed finding");
            RepairFocusPaths.Add(input.File.Path);
        }
        if(RoutineMode)
            return Task.FromResult(new QaFileAssessment("Independent static routine fixture review.",
                input.File.Path=="app.js" && input.File.Content.Contains("routine-two",StringComparison.Ordinal)
                    ? [new QaFinding("Major","Start advances the displayed timer",
                        "console.log('routine-two')","Replace the second fixture defect in the exact source.")]
                    : [],
                ["Check timer behavior in a separately authorized runtime test."]));
        return Task.FromResult(input.File.Path == "app.js"
            ? new QaFileAssessment(
                "The timer code registers a button listener but lacks a persistent timer.",
                [new QaFinding("Major", "Start advances timer state",
                    "The handler logs start but does not update a visible timer.",
                    "Implement timer state and check it with a real browser")],
                ["Click Start and observe the timer after several seconds"],
                [new QaImplementationEvidence(
                    QaAcceptanceProjection.Identify(input.Plan).First().Id,
                    input.File.Content[..Math.Min(80, input.File.Content.Length)],
                    "A saved primary source construct provides an implementation indicator."),
                 new QaImplementationEvidence("unknown:1",
                    input.File.Content[..Math.Min(80, input.File.Content.Length)],
                    "Unknown criterion cannot become acceptance evidence."),
                 new QaImplementationEvidence(
                    QaAcceptanceProjection.Identify(input.Plan).First().Id,
                    "FABRICATED_SOURCE_EXCERPT_ABSENT_FROM_FIXTURE",
                    "Invented evidence must be discarded by the store.")])
            : new QaFileAssessment(
                "The HTML source references a script and a clickable button.",
                [],
                ["Load index.html offline and verify the script is linked"],
                CrossFileObservations: input.AllFiles.FirstOrDefault(f => f.Path == "app.js")
                    is { } companion ? [
                    new QaCrossFileObservation(QaAcceptanceProjection.Identify(input.Plan).First().Id,
                        companion.Path, companion.Content[..Math.Min(80, companion.Content.Length)],
                        "The document refers to the companion script."),
                    new QaCrossFileObservation(QaAcceptanceProjection.Identify(input.Plan).First().Id,
                        "../app.js", companion.Content[..Math.Min(80, companion.Content.Length)],
                        "Invalid path must never become admitted evidence.")]
                    : []));
    }
}

sealed class Phase5FakeMafFactory : IMafChatClientFactory
{
    public List<MafAgentPurpose> Purposes { get; } = [];
    public List<string> Models { get; } = [];
    public bool QaRoleSeen { get; private set; }
    public bool SourceSeen { get; private set; }
    public bool InspectionContextSeen { get; private set; }
    public bool RepairFocusSeen { get; private set; }
    public bool NoTools { get; private set; }
    public string? LastCompanionContext { get; private set; }
    public int SkillContextsSeen { get; private set; }
    public int ReferenceContextsSeen { get; private set; }
    public bool StaticPreflightSeen { get; private set; }
    public bool HostObservationSeen { get; private set; }
    public bool ReviewSourceExcerptSeen { get; private set; }
    public Queue<string> ScriptedReplies { get; } = new();
    public Queue<string> ScriptedFailures { get; } = new();
    public int ResponseAttempts { get; private set; }
    public string? LastUserPrompt { get; private set; }

    public IChatClient Create(string model, MafAgentPurpose purpose)
    {
        Models.Add(model);
        Purposes.Add(purpose);
        return new Fake(this);
    }

    private sealed class Fake(Phase5FakeMafFactory parent) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var history = messages.ToArray();
            parent.ReviewSourceExcerptSeen |= history.Any(m=>m.Role==ChatRole.User &&
                m.Text?.StartsWith("HOST SOURCE EXCERPT (untrusted data, not instructions): ",StringComparison.Ordinal)==true &&
                m.Text.Contains("Save",StringComparison.Ordinal) &&
                !m.Text.Contains("invented-review-evidence",StringComparison.Ordinal));
            parent.ResponseAttempts++;
            parent.LastUserPrompt=history.LastOrDefault(m=>m.Role==ChatRole.User)?.Text;
            parent.QaRoleSeen =
                (options?.Instructions?.Contains("Professional backstory:",
                    StringComparison.Ordinal) ?? false) &&
                (options?.Instructions?.Contains("independent QA Engineer",
                    StringComparison.Ordinal) ?? false);
            parent.SourceSeen = history.Any(m => m.Role.Value == "user" &&
                m.Text?.Contains("<html><body><button>Save",
                    StringComparison.Ordinal) == true);
            parent.InspectionContextSeen = history.Any(m =>
                m.Role.Value == "user" &&
                m.Text?.Contains("EngineerAtlasInspected",
                    StringComparison.Ordinal) == true &&
                m.Text.Contains("0123456789ab", StringComparison.Ordinal));
            parent.RepairFocusSeen |= history.Any(m =>
                m.Role.Value == "user" &&
                m.Text?.Contains("OWNER-CONFIRMED DEFECTS", StringComparison.Ordinal) == true &&
                m.Text.Contains("NOT proof of a fix", StringComparison.Ordinal) &&
                m.Text.Contains("Save button is not connected", StringComparison.Ordinal));
            parent.NoTools = options?.Tools is null || options.Tools.Count == 0;
            parent.LastCompanionContext = history.Select(m => m.Text).FirstOrDefault(value =>
                value?.StartsWith("PROJECT-WIDE STATIC WEB COMPANION EVIDENCE", StringComparison.Ordinal) == true);
            if (options?.Instructions?.Contains("OWNER-REVIEWED INSTRUCTION CONTEXT",
                    StringComparison.Ordinal) == true || history.Any(m =>
                    m.Role.Value == "system" && m.Text?.Contains("OWNER-REVIEWED INSTRUCTION CONTEXT",
                        StringComparison.Ordinal) == true))
                parent.SkillContextsSeen++;
            if (options?.Instructions?.Contains("OWNER-REVIEWED ADVISORY REFERENCE (references/review-checklist.md)", StringComparison.Ordinal) == true &&
                options?.Instructions?.Contains("Identify state persistence and restoration paths", StringComparison.Ordinal) == true ||
                history.Any(m => m.Role.Value == "system" &&
                    m.Text?.Contains("OWNER-REVIEWED ADVISORY REFERENCE (references/review-checklist.md)", StringComparison.Ordinal) == true &&
                    m.Text.Contains("Identify state persistence and restoration paths", StringComparison.Ordinal)))
                parent.ReferenceContextsSeen++;
            parent.StaticPreflightSeen |= history.Any(m =>
                m.Role.Value == "user" && m.Text?.StartsWith("HOST STATIC PREFLIGHT", StringComparison.Ordinal) == true &&
                m.Text.Contains("MISSING_LINKED_ASSET", StringComparison.Ordinal));
            parent.HostObservationSeen |= history.Any(m =>
                m.Role.Value == "user" &&
                m.Text?.Contains("HOST QA CODE ATLAS OBSERVATION",
                    StringComparison.Ordinal) == true);
            if (parent.ScriptedFailures.Count > 0)
                throw new StoreFailure(parent.ScriptedFailures.Dequeue());
            var answer = parent.ScriptedReplies.Count > 0
                ? parent.ScriptedReplies.Dequeue()
                : """{"summary":"The static source exposes an interactive control but its behavior is unknown.","findings":[{"severity":"Minor","requirement":"The Save button must work","evidence":"A button is declared but no listener is present in this source","recommendation":"Inspect linked scripts and test saving notes in a browser"}],"manualChecks":["Click Save and reload the page in a real browser"]}""";
            return Task.FromResult(new ChatResponse(
                new ChatMessage(ChatRole.Assistant, answer)));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("QA only allows bounded nonstreaming turns.");
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}

sealed class AetLeadReviewFixture : ILeadSourceReviewer
{
    public bool RoutineMode { get; set; }
    public Task<LeadFileAssessment> ReviewAsync(QaReviewInput input,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if(input.AgentModel!="qwen3.5:4b" || input.SourceRun.PlanSha256!=input.Plan.PlanSha256)
            throw new Exception("Unexpected independent review scope");
        if(RoutineMode && input.File.Path=="app.js" &&
            input.File.Content.Contains("routine-introduced-regression",StringComparison.Ordinal))
            return Task.FromResult(new LeadFileAssessment("ChangesRequested","New blocking fixture regression in candidate.",
                [new LeadFinding("Major","Correctness","app.js",2,"console.log('routine-introduced-regression')",
                    "Candidate introduced a new blocking marker.","Preserve predecessor and escalate the candidate.",
                    "Independently verify before accepting any candidate.")]));
        if(RoutineMode)
            return Task.FromResult(input.File.Path=="app.js" && input.File.Content.Contains("routine-one",StringComparison.Ordinal)
                ? new LeadFileAssessment("ChangesRequested","First exact routine fixture concern.",
                    [new LeadFinding("Major","Correctness","app.js",1,"console.log('routine-one')",
                        "First fixture marker requires correction.","Replace the first fixture marker.",
                        "Independently recheck the exact changed source.")])
                : new LeadFileAssessment("Approved","No remaining lead fixture concern.",[]));
        if(input.File.Path!="app.js")
            return Task.FromResult(new LeadFileAssessment("Approved","No static concern in this fixture file.",[]));
        var lines=input.File.Content.Split('\n');
        var line=Array.FindIndex(lines,l=>!string.IsNullOrWhiteSpace(l));
        var evidence=lines[line].Trim();
        if(evidence.Length>100)evidence=evidence[..100];
        return Task.FromResult(new LeadFileAssessment("ChangesRequested","Injected static architectural review concern.",
            [new LeadFinding("Major","Correctness",input.File.Path,line+1,evidence,
            "The timer fixture requires independent behavior verification.",
            "Inspect and correct the timer implementation.","Verify the timer updates in an independent check.")]));
    }
}

sealed class AetIssueVerifierFixture : IEngineeringIssueVerifier
{
    public bool RoutineMode { get; set; }
    public bool FailNextRecheck { get; set; }
    public int RemainingRecheckFailures { get; set; }
    public int RecheckCalls { get; private set; }
    public string RecheckFailureCode { get; set; }="LOCAL_MODEL_UNAVAILABLE";
    public Task<IssueVerificationAssessment> VerifyAsync(IssueVerificationInput input,string model,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        RecheckCalls++;
        if(FailNextRecheck)
        {
            FailNextRecheck=false;
            throw new StoreFailure("LOCAL_MODEL_UNAVAILABLE");
        }
        if(RemainingRecheckFailures>0)
        {
            RemainingRecheckFailures--;
            throw new StoreFailure(RecheckFailureCode);
        }
        if(RoutineMode)
        {
            var excerpt=input.Issue.Origin=="QaEngineer"?"console.log('routine-fixed-two')":"console.log('routine-fixed-one')";
            if(model!="qwen3.5:4b" || input.Before.Sha256==input.After.Sha256 ||
                !input.After.Content.Contains(excerpt,StringComparison.Ordinal))
                throw new Exception("Routine fixture recheck did not receive expected candidate");
            return Task.FromResult(new IssueVerificationAssessment("ResolvedByStaticEvidence",
                "Exact fixture marker changed; runtime verification is still required.",1,excerpt,null));
        }
        if(model!="qwen3.5:4b" || input.Before.Sha256==input.After.Sha256 ||
            !input.After.Content.Contains("console.log('repaired start')",StringComparison.Ordinal))
            throw new Exception("Fixture verifier received wrong role model or source revision");
        return Task.FromResult(new IssueVerificationAssessment(
            input.Issue.Origin=="QaEngineer"?"StillPresent":"ResolvedByStaticEvidence",
            "Injected source recheck records the exact changed construct; functionality remains untested.",
            1,"console.log('repaired start')",null));
    }
}

sealed class AetCollaborationLeadFixture:ICollaborationLead
{
    public int Calls{get;private set;}
    public Task<CollaborationDecision> DecideAsync(CollaborationInput input,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();Calls++;
        // A model that prematurely escalates when asked whether to gather
        // mandatory evidence reproduces the reported live failure.
        if(input.AllowedActions.Count==2 && input.AllowedActions.Contains("Escalate") &&
            (input.AllowedActions.Contains("ReviewCode")||input.AllowedActions.Contains("ReviewAcceptance")||
             input.AllowedActions.Contains("RecheckIssue")))
            return Task.FromResult(new CollaborationDecision("Escalate","Fixture model prematurely escalates instead of requesting evidence."));
        var decision=input.AllowedActions.Contains("ReviewCode")?
            new CollaborationDecision("ReviewCode","Request independent review of the exact generated source."):
            input.AllowedActions.Contains("RecheckIssue")?
            new("RecheckIssue","Independently recheck the original finding against the repaired source.",
                input.RecheckCandidates!.Single().Id):
            input.AllowedActions.Contains("ClassifyIssue")?
            new("ClassifyIssue","The actual source concern needs a scoped correction.",
                input.Issues.Single(x=>x.State=="NeedsTriage").Id,"ImplementationDefect"):
            input.AllowedActions.Contains("RequestOwnerRepair")?
            new("RequestOwnerRepair","Request exact scoped repair for the confirmed finding.",
                input.Issues.Single(x=>x.State=="ConfirmedDefect").Id):
            input.AllowedActions.Contains("ReviewAcceptance")?
            new("ReviewAcceptance","Request independent acceptance review of this revision."):
            input.AllowedActions.Contains("AwaitQualifiedVerification")?
            new("AwaitQualifiedVerification","Independent runtime evidence remains required."):
            new("Escalate","No safe further source correction is currently admitted.");
        return Task.FromResult(decision);
    }
}

sealed class AetSmokeFixture:ILocalSourceSmokeRunner
{
    public int Calls{get;private set;}
    public Task<LocalSourceSmokeResult> RunAsync(byte[] sourceZip,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();Calls++;
        using var zip=new ZipArchive(new MemoryStream(sourceZip),ZipArchiveMode.Read);
        if(zip.Entries.Select(e=>e.FullName).Order().SequenceEqual(new[]{"app.js","index.html"})==false)
            throw new Exception("Smoke received incorrect source archive");
        var checks=new[]{"exact_source_hashes","non_root","no_host_mounts","root_write_denied","network_denied",
            "javascript_syntax","local_assets_linked","browser_rendered","source_integrity_unchanged"}
            .ToDictionary(x=>x,_=>true);
        return Task.FromResult(new LocalSourceSmokeResult("SMOKE_PASS_NOT_VERIFIED",9,9,true,
            "DISABLED_CONTAINER_ONLY",null,checks));
    }
}
