using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Inference;

/// <summary>
/// The owner's model choice for one role in one project (v1 <c>agent_role_models</c>). A model
/// choice is a preference, not a skill, privilege or approval. Running work pins the model it
/// actually used in its own records.
/// </summary>
public sealed class AgentRoleModel
{
    /// <summary>Roles whose model the owner may choose per project. The Product Owner uses the interview's model.</summary>
    public static readonly IReadOnlySet<AgentRole> Configurable = new HashSet<AgentRole>
    {
        AgentRole.SolutionArchitect,
        AgentRole.TechnicalLead,
        AgentRole.SoftwareEngineer,
        AgentRole.LeadSoftwareEngineer,
        AgentRole.QaEngineer,
    };

    // For EF Core materialization only.
    private AgentRoleModel()
    {
        Model = "";
    }

    public ProjectId ProjectId { get; private set; }

    public AgentRole Role { get; private set; }

    public string Model { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public static AgentRoleModel Choose(ProjectId projectId, AgentRole role, string model, DateTimeOffset now) =>
        Configurable.Contains(role)
            ? new AgentRoleModel { ProjectId = projectId, Role = role, Model = ModelName.Require(model), UpdatedUtc = now }
            : throw new DomainException(ErrorCode.InvalidAgentRole);
}
