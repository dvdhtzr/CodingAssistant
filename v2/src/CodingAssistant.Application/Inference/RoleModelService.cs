using CodingAssistant.Application.Projects;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Inference;

public sealed record RoleModelSelection(AgentRole Role, string Model, bool Overridden, string Source);

/// <summary>
/// Per-project model choice for each role (ported from v1 <c>AgentRoleModelSettings</c>). Saving a
/// choice requires the exact model to be installed locally; nothing is ever installed or substituted.
/// </summary>
public sealed class RoleModelService(
    IProjectStore projects,
    IRoleModelStore choices,
    IModelCatalog catalog,
    IInheritedModelSource inheritance,
    ModelDefaults defaults,
    TimeProvider clock)
{
    public async Task<IReadOnlyList<RoleModelSelection>> ReadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await RequireProjectAsync(projectId, cancellation);
        if (!defaults.AllowFixtureProjectChoices)
        {
            return Enum.GetValues<AgentRole>().Select(role => new RoleModelSelection(role,
                role switch
                {
                    AgentRole.SoftwareEngineer => defaults.Coder,
                    AgentRole.QaEngineer => defaults.Qa,
                    AgentRole.LeadSoftwareEngineer => defaults.Reviewer,
                    _ => defaults.Interview,
                }, false, "Fixed owner-local roster")).ToArray();
        }

        var (interview, inherited) = await InheritedAsync(projectId, cancellation);
        var chosen = (await choices.ListAsync(projectId, cancellation)).ToDictionary(c => c.Role);
        var selections = new List<RoleModelSelection>
        {
            new(AgentRole.ProductOwner, interview ?? inherited, false,
                interview is null ? "Choose in Product Discovery" : "Pinned interview model"),
        };
        foreach (var role in Enum.GetValues<AgentRole>().Where(AgentRoleModel.Configurable.Contains))
        {
            selections.Add(chosen.TryGetValue(role, out var choice)
                ? new(role, choice.Model, true, "Owner choice")
                : new(role, DefaultFor(role, inherited), false, DefaultSource(role)));
        }

        return selections;
    }

    /// <summary>The model a role should use now: the owner's choice, else the default.</summary>
    public async Task<string> ResolveAsync(ProjectId projectId, AgentRole role, CancellationToken cancellation)
    {
        var selection = (await ReadAsync(projectId, cancellation)).Single(s => s.Role == role);
        return selection.Model;
    }

    /// <summary>
    /// The model a role should use now, refused as MODEL_NOT_INSTALLED unless it is installed locally. Nothing is
    /// pulled or substituted.
    /// </summary>
    public async Task<string> InstalledAsync(ProjectId projectId, AgentRole role, CancellationToken cancellation)
    {
        var model = await ResolveAsync(projectId, role, cancellation);
        return (await catalog.ListAsync(cancellation)).Contains(model, StringComparer.Ordinal)
            ? model
            : throw new DomainException(ErrorCode.ModelNotInstalled);
    }

    /// <summary>Saves (or, with a null model, clears) the owner's choice for one role.</summary>
    public async Task<RoleModelSelection> SetAsync(ProjectId projectId, string? role, string? model,
        CancellationToken cancellation)
    {
        var agentRole = ParseConfigurableRole(role);
        await RequireProjectAsync(projectId, cancellation);
        if (!defaults.AllowFixtureProjectChoices)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (model is null)
        {
            await choices.ClearAsync(projectId, agentRole, cancellation);
        }
        else
        {
            var choice = AgentRoleModel.Choose(projectId, agentRole, model, clock.GetUtcNow());
            var installed = await catalog.ListAsync(cancellation);
            if (!installed.Contains(choice.Model, StringComparer.Ordinal))
            {
                throw new DomainException(ErrorCode.ModelNotInstalled);
            }

            await choices.SetAsync(choice, cancellation);
        }

        return (await ReadAsync(projectId, cancellation)).Single(s => s.Role == agentRole);
    }

    private static AgentRole ParseConfigurableRole(string? role) =>
        Enum.TryParse<AgentRole>(role, ignoreCase: false, out var parsed) &&
        Enum.IsDefined(parsed) && AgentRoleModel.Configurable.Contains(parsed) && role == parsed.ToString()
            ? parsed
            : throw new DomainException(ErrorCode.InvalidAgentRole);

    private async Task<(string? Interview, string Inherited)> InheritedAsync(ProjectId projectId,
        CancellationToken cancellation)
    {
        var (interview, inherited) = await inheritance.GetAsync(projectId, cancellation);
        return (interview, inherited ?? interview ?? defaults.Interview);
    }

    private string DefaultFor(AgentRole role, string inherited) => role switch
    {
        AgentRole.LeadSoftwareEngineer => defaults.Reviewer,
        AgentRole.SoftwareEngineer or AgentRole.QaEngineer => defaults.Coder,
        _ => inherited,
    };

    private static string DefaultSource(AgentRole role) => role switch
    {
        AgentRole.LeadSoftwareEngineer => "Provisional reviewer model",
        AgentRole.SoftwareEngineer or AgentRole.QaEngineer => "Preferred coding model",
        _ => "Inherited specification model",
    };

    private async Task RequireProjectAsync(ProjectId projectId, CancellationToken cancellation)
    {
        if (await projects.FindAsync(projectId, cancellation) is null)
        {
            throw new DomainException(ErrorCode.NotFound);
        }
    }
}
