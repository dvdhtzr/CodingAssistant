using System.Runtime.CompilerServices;
using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Agents.Engineering;

/// <summary>
/// The Software Engineer (v1 <c>MafSoftwareEngineer</c>, initial generation): one approved task per call, three
/// attempts, each retry carrying only a validator hint. The model may ask for up to two host-run, read-only atlas
/// lookups over the already-saved files; those do not use an attempt. Static-web output is checked before the
/// host sees it. The returned change set is unverified source text; the host re-validates it before saving.
/// </summary>
public sealed class SoftwareEngineerAgent(AgentPipeline pipeline, IAtlasInspector inspector) : ISoftwareEngineer
{
    public const int MaxAttempts = 3;

    public Task<EngineeringResult> ImplementAsync(SoftwareEngineerRequest request, CancellationToken cancellation)
    {
        var plan = request.Plan;
        if (plan.Status != Domain.Planning.ImplementationPlanStatus.Approved || !request.Architecture.Ready ||
            request.Architecture.Sha256 != plan.ArchitectureSha256 || !plan.Outline.Tasks.Any(t => t.Id == request.WorkItem.Id) ||
            request.ExistingFiles.Count > EngineeringLimits.MaxDistinctFiles)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var inspectionAllowed = request.ExistingFiles.Count > 0;
        var rootEntryRequired = plan.Outline.Tasks.ToList().FindIndex(t => t.Id == request.WorkItem.Id) == 0;
        var inspections = new StrongBox<int>(0);
        var contract = new AgentContract<EngineeringResult>("software-engineer.implement", MaxAttempts,
            (text, attempt) => EvaluateAsync(request, text, attempt, inspectionAllowed, rootEntryRequired, inspections),
            async (error, attempt) =>
            {
                var reason = SoftwareEngineerContracts.TransportReason(error);
                await request.OnOutputRejected(attempt, SoftwareEngineerContracts.Category(reason));
                return SoftwareEngineerContracts.Correction(reason);
            })
        {
            MaxConsultations = inspector.MaximumPerTask,
        };
        var policy = SoftwareEngineerContracts.Policy + (inspectionAllowed ? "\n" + SoftwareEngineerContracts.AtlasInspectionPolicy : "");
        var messages = Messages(request, pipeline.ObservesInitialEngineer, out var manifest);
        var call = new AgentCall(request.ProjectId, AgentRole.SoftwareEngineer, AgentPurpose.SoftwareEngineer,
            request.Model, request.ReferenceId, Domain.Engineering.SourceFingerprints.OfAny(request.ExistingFiles), policy,
            messages)
        {
            ContextManifest = manifest,
            WorkBinding = pipeline.ObservesInitialEngineer ? request.WorkBinding : null,
        };
        if (request.Coordination is { } coordination)
        {
            if (request.Knowledge is not null || coordination.Round.WorkItemId != request.WorkItem.Id ||
                request.WorkBinding is not { } binding || binding.RunId != coordination.Round.Authority.RunId ||
                binding.WorkItemId != coordination.Round.WorkItemId || binding.JobId != coordination.Round.Authority.JobId)
            {
                throw new DomainException(ErrorCode.DelegationNotAuthorized);
            }

            call = coordination.Bind(call);
        }

        return pipeline.RunAsync(contract, call, cancellation, request.Knowledge);
    }

    private async Task<AgentVerdict<EngineeringResult>> EvaluateAsync(SoftwareEngineerRequest request, string text, int attempt,
        bool inspectionAllowed, bool rootEntryRequired, StrongBox<int> inspections)
    {
        string reason;
        try
        {
            if (inspectionAllowed && inspector.IsRequest(text))
            {
                // v1 refuses a third lookup before running it.
                if (inspections.Value == inspector.MaximumPerTask)
                {
                    throw new DomainException(ErrorCode.AtlasToolLimit);
                }

                var inspection = inspector.TryInspect(text, request.Plan.PlanSha256, request.ExistingFiles)!;
                inspections.Value++;
                await request.OnAtlasInspection(inspection.Observation);
                return new AgentVerdict<EngineeringResult>.Consult(
                    SoftwareEngineerContracts.InspectionResult(inspections.Value, inspector.MaximumPerTask, inspection.ResultJson))
                {
                    Inspection = inspection.Observation,
                    ActualResultJson = inspection.ResultJson,
                };
            }

            if (TryCandidate(request, text, rootEntryRequired, out var accepted, out reason))
            {
                return new AgentVerdict<EngineeringResult>.Accept(accepted!);
            }
        }
        catch (DomainException error) when (error.Error == ErrorCode.ModelOutputRejected)
        {
            reason = SoftwareEngineerContracts.TransportReason(error.Error); // A malformed inspection request.
        }

        // Only the allowlisted category is ever persisted; never the rejected text.
        var category = SoftwareEngineerContracts.Category(reason);
        await request.OnOutputRejected(attempt, category);
        return new AgentVerdict<EngineeringResult>.Retry(SoftwareEngineerContracts.Correction(reason))
        {
            RejectionCategory = category,
        };
    }

    internal static bool TryCandidate(SoftwareEngineerRequest request, string text, bool rootEntryRequired,
        out EngineeringResult? accepted, out string reason)
    {
        reason = !SoftwareEngineerContracts.TryParse(text, out var result, out var problem) ? problem
            : request.Architecture.StaticWeb && result!.Files.Any(f =>
                Path.GetExtension(f.Path) is not (".html" or ".css" or ".js" or ".json" or ".md"))
                ? "STATIC_WEB_PATH: Use only HTML, CSS, JS, JSON or Markdown."
                : request.Architecture.StaticWeb && rootEntryRequired &&
                    !result!.Files.Any(f => f.Path.Equals("index.html", StringComparison.OrdinalIgnoreCase))
                    ? "STATIC_WEB_ENTRY: The first task must create root index.html."
                    : "";
        if (reason.Length == 0 && request.Architecture.StaticWeb && StaticWebTaskAssetContract.Enabled(request.Plan.Outline) &&
            !StaticWebTaskAssetContract.Accepts(request.ExistingFiles, result!))
        {
            reason = StaticWebTaskAssetContract.Correction;
        }

        if (reason.Length == 0 && request.Architecture.StaticWeb && StaticWebTaskAssetContract.Enabled(request.Plan.Outline) &&
            !CompleteSourceGuard.Accepts(result!))
        {
            reason = CompleteSourceGuard.Correction;
        }

        if (reason.Length == 0)
        {
            reason = EngineeringSourceQuality.InitialRejection(request.Plan.Outline, request.WorkItem.Id,
                request.Architecture.StaticWeb, request.ExistingFiles, result!) ?? "";
        }

        accepted = reason.Length == 0 ? new EngineeringResult(result!, Sha256Hex.Of(text).Value) : null;
        return accepted is not null;
    }

    /// <summary>v1's message sequence for an initial-generation task.</summary>
    internal static List<AgentMessage> Messages(SoftwareEngineerRequest request, bool observe, out AgentContextManifest? manifest)
    {
        var plan = request.Plan;
        var launchPreparation = new[] { "launch", "testing", "deploy", "verification" }
            .Any(term => request.WorkItem.Title.Contains(term, StringComparison.OrdinalIgnoreCase));
        var quality = EngineeringSourceQuality.Enabled(request.Plan.Outline, request.Architecture.StaticWeb);
        var totalBudget = launchPreparation && !quality ? 1600 : EngineeringSourceQuality.TotalPriorCharacters;
        var perFileLimit = launchPreparation && !quality ? 600 : EngineeringSourceQuality.PerFilePriorCharacters;
        var remaining = totalBudget;
        var priorFiles = request.ExistingFiles
            .OrderBy(file => file.Path.Equals("index.html", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Select(file =>
            {
                var length = Math.Min(file.Content.Length, Math.Min(remaining, perFileLimit));
                remaining -= length;
                return new
                {
                    file.Path,
                    file.Purpose,
                    file.Sha256,
                    originalLength = file.Content.Length,
                    complete = length == file.Content.Length,
                    content = file.Content[..length],
                };
            }).ToArray();
        var rootEntryRequired = plan.Outline.Tasks.ToList().FindIndex(t => t.Id == request.WorkItem.Id) == 0;
        var taskContract = TaskSourceContract.Describe(plan.Outline, request.WorkItem.Id, request.Architecture.StaticWeb);
        List<AgentMessage> messages =
        [
            User("PROJECT OBJECTIVE (data):\n" + request.Objective),
            User("APPROVED PRODUCT SPECIFICATION (data):\n" + request.ApprovedSpecification),
            User("EXACT ARCHITECTURE (data):\n" + JsonSerializer.Serialize(request.Architecture.ApprovedChoices) +
                "\nArchitecture SHA: " + plan.ArchitectureSha256),
            User("APPROVED TECHNICAL LEAD PLAN (data):\n" + (quality
                ? JsonSerializer.Serialize(new { plan.Revision, plan.PlanSha256, plan.Outline })
                : JsonSerializer.Serialize(new
                {
                    plan.Revision,
                    plan.PlanSha256,
                    plan.Outline.Summary,
                    tasks = plan.Outline.Tasks.Select(t => new { t.Id, t.Title, t.DependsOn, t.AcceptanceCriteria }),
                }))),
            User("ASSIGNED TASK (data):\n" + JsonSerializer.Serialize(request.WorkItem)),
            User(request.Architecture.StaticWeb
                ? "STATIC WEB INTEGRATION REQUIREMENT: Final source must contain "
                    + "root index.html and only HTML/CSS/JS/JSON/Markdown files. "
                    + (rootEntryRequired
                        ? "This is the first task: establish index.html now, even "
                            + "if the initial UI is minimal. Later tasks will extend it."
                        : "Preserve the existing root index.html; update it if "
                            + "needed to connect this assigned task.")
                    + (StaticWebTaskAssetContract.Enabled(plan.Outline)
                        ? " APPROVED LINKED-APP CONTRACT: Every task must leave root index.html linked to app.js; every new asset must be included as a complete file in the same response. Exact paths and case must match. Return two or three files when necessary, rather than omitting a linked asset. No inline scripts or external assets. Preserve every earlier acceptance criterion. Never substitute comments for prior logic; return complete source, including unchanged implementation."
                        : "") + taskContract + (quality ? EngineeringSourceQuality.Guidance : "")
                : "Follow the exact selected technology runtime profile. "
                    + "Do not silently substitute another language or framework."),
            User("PREVIOUS SOURCE FILES (data; complete indicates whether "
                + "full content is present; do not rewrite a truncated file "
                + "from its excerpt alone):\n" + JsonSerializer.Serialize(priorFiles)),
        ];
        if (launchPreparation)
        {
            messages.Add(User(
                "SOURCE-ONLY LAUNCH PREPARATION: You may prepare complete " +
                "README.md instructions, a valid configuration/source file, " +
                "or test source text consistent with this approved assignment, " +
                "but you CANNOT run tests, launch, deploy, or claim verification. " +
                "Produce the smallest complete tangible file that advances " +
                "the accepted requirements; do not repeat a large existing " +
                "index.html unless actually modifying it. Output valid JSON " +
                "with summary, 1-3 complete files, and verificationNotes. " +
                "Document any checks that must later be performed independently." +
                (quality ? " Do not substitute documentation for implementation required by the assigned acceptance criteria." : "")));
        }

        manifest = null;
        if (observe)
        {
            List<string> categories = ["Objective", "ApprovedSpecification", "ApprovedArchitecture", "ApprovedPlan",
                "AssignedTask", "IntegrationRequirement", "PriorSource"];
            if (launchPreparation)
            {
                categories.Add("LaunchPreparation");
            }

            manifest = new AgentContextManifest(plan.PlanSha256, plan.SpecificationSha256, plan.ArchitectureSha256,
                launchPreparation, perFileLimit, totalBudget, categories,
                [.. priorFiles.Select(f => new AgentSourceExcerpt(f.Sha256, f.originalLength, f.content.Length,
                    f.complete ? "Complete" : f.content.Length == Math.Min(f.originalLength, perFileLimit)
                        ? "PerFileLimit" : "TotalBudget"))]);
        }

        return messages;
    }

    private static AgentMessage User(string text) => new(AgentSpeaker.User, text);
}
