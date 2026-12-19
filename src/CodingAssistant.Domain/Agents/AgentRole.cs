namespace CodingAssistant.Domain.Agents;

/// <summary>The six Autonomous Engineering Team roles (AET_ARCHITECTURE_V1.md).</summary>
public enum AgentRole
{
    ProductOwner,
    SolutionArchitect,
    TechnicalLead,

    /// <summary>The only role allowed to write source.</summary>
    SoftwareEngineer,

    /// <summary>Independent reviewer; never modifies source.</summary>
    LeadSoftwareEngineer,
    QaEngineer,
}
