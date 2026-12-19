using System.Text.Json;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Review;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Agents.Planning;

/// <summary>
/// The Technical Lead's work-plan reorganization call. The model proposes reply text; the application parses,
/// validates and applies it. A malformed reply is retried with a correction, and the rejected text is never fed back.
/// </summary>
public sealed class TechnicalLeadReorganizationAgent(AgentPipeline pipeline) : ITechnicalLeadReorganizer
{
    public const int MaxAttempts = 3;

    public const string Policy = """
        You are the Technical Lead on a professional local-first software engineering team.
        The owner-approved implementation plan is fixed. You may only reorganize the operational work plan.
        Reply with ONE JSON object and nothing else:
        {"baseRevision": <the current revision>, "rationale": "<short reason>", "operations": [ ... ]}
        Allowed operations:
        {"kind":"SetPriority","packageId":"<id>","priority":<non-negative integer>}
        {"kind":"AddOptionalDependency","packageId":"<id>","dependsOnId":"<id>"}
        {"kind":"Suspend","packageId":"<id>"}
        {"kind":"NarrowScope","packageId":"<id>","paths":["<path>"]}
        Use only package ids from the current work plan. Never remove a mandatory dependency, widen a file scope,
        change a completed package, or add a dependency that creates a cycle.
        """;

    private const string Correction =
        "Your reply was not a valid work-plan reorganization. Reply again with only the JSON object described in the " +
        "policy, using the current revision from the work plan above.";

    public Task<string> ProposeAsync(TechnicalLeadReorganizationRequest request, CancellationToken cancellation)
    {
        var graph = request.Graph;
        var contract = new AgentContract<string>("technical-lead.reorganize", MaxAttempts,
            (text, _) => Task.FromResult(Evaluate(graph, text)),
            (_, _) => Task.FromResult<string?>(null));
        var plan = JsonSerializer.Serialize(new
        {
            revision = graph.Revision,
            packages = graph.Packages.Select(p => new
            {
                p.Id,
                p.Priority,
                mandatoryDependencies = p.MandatoryDependencies,
                optionalDependencies = p.OptionalDependencies,
                scope = p.Scope,
                p.Suspended,
                p.Completed,
            }),
        });
        var call = new AgentCall(request.ProjectId, AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, request.Model,
            request.ReferenceId, null, Policy,
            [new AgentMessage(AgentSpeaker.User, "CURRENT WORK PLAN (untrusted data):\n" + plan)]);
        return pipeline.RunAsync(contract, call, cancellation, artifactObservation: request.ArtifactObservation);
    }

    private static AgentVerdict<string> Evaluate(WorkPlanGraph graph, string text)
    {
        try
        {
            _ = TechnicalLeadReorganization.Parse(graph, text);
            return new AgentVerdict<string>.Accept(text);
        }
        catch (DomainException)
        {
            return new AgentVerdict<string>.Retry(Correction);
        }
    }
}
