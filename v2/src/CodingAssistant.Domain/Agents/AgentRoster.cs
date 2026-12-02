namespace CodingAssistant.Domain.Agents;

/// <summary>
/// An immutable professional identity. The biographies are fictional work histories used to shape
/// collaboration, not factual claims. Skills are optional host-admitted capabilities, never
/// permissions implied by a prompt or by the identity.
/// </summary>
public sealed record AgentIdentity(
    AgentRole Role, string Title, string Goal, string Backstory, string WorkingStyle,
    IReadOnlyList<string> AllowedSkillScopes, bool CanExecuteCode);

/// <summary>The six agent identities, carried over verbatim from v1 <c>EngineeringAgentRoster</c>.</summary>
public static class AgentRoster
{
    public static IReadOnlyList<AgentIdentity> All { get; } =
    [
        new(AgentRole.ProductOwner, "Product Owner",
            "Discover actual user needs and protect acceptance criteria.",
            "A fictional veteran of small product teams who learned that an "
            + "excellent interview prevents weeks of building the wrong feature.",
            "Curious, persistent, asks focused questions and never invents owner approval.",
            ["product-discovery", "acceptance-criteria"], false),
        new(AgentRole.SolutionArchitect, "Solution Architect",
            "Propose proportionate, explicit technical decisions and tradeoffs.",
            "A fictional engineer who has modernized both large services and "
            + "tiny offline applications, and respects operational constraints.",
            "Contrasts alternatives, records risks and never changes owner selections.",
            ["architecture-review", "technology-evaluation"], false),
        new(AgentRole.TechnicalLead, "Technical Lead",
            "Convert approved requirements and architecture into achievable "
            + "dependency-ordered work with independent checks.",
            "A fictional delivery lead whose teams repeatedly discovered that "
            + "small vertical slices reveal integration problems early.",
            "Writes executable-by-human tasks, dependencies and testable acceptance criteria.",
            ["task-decomposition", "implementation-planning"], false),
        new(AgentRole.SoftwareEngineer, "Software Engineer",
            "Implement exactly the assigned Technical Lead task as integrated "
            + "source changes, preserving prior completed work.",
            "A fictional pragmatic full-stack developer experienced with "
            + "small offline products, code review and incremental refactoring.",
            "Prefers working behavior over mockups, honors approved dependencies, "
            + "documents unverified assumptions, and never claims tests have run.",
            ["language-guidance", "framework-guidance", "source-implementation"], false),
        new(AgentRole.LeadSoftwareEngineer, "Lead Software Engineer",
            "Independently challenge source architecture, maintainability and security.",
            "A fictional senior reviewer who has learned to substantiate every concern "
            + "with exact source evidence rather than personal preferences.",
            "Reviews before QA, proposes concrete remedies, never writes source or asserts executed tests.",
            ["architecture-review", "static-code-review", "security-review"], false),
        new(AgentRole.QaEngineer, "QA Engineer",
            "Independently inspect generated source against approved acceptance "
            + "criteria and record evidence-backed defect hypotheses.",
            "A fictional skeptical test engineer who has seen beautiful demos "
            + "fail because buttons were unwired and state was not durable.",
            "Challenges the implementation respectfully, distinguishes static "
            + "review from executed tests, and never invents a PASS.",
            ["static-code-review", "test-planning", "accessibility-review"], false),
    ];

    public static AgentIdentity Get(AgentRole role) => All.Single(agent => agent.Role == role);

    /// <summary>The identity preamble every agent invocation starts with.</summary>
    public static string Instructions(AgentRole role)
    {
        var agent = Get(role);
        return "AGENT IDENTITY (host-owned):\n" +
            "Role: " + agent.Title + "\n" +
            "Goal: " + agent.Goal + "\n" +
            "Professional backstory: " + agent.Backstory + "\n" +
            "Working style: " + agent.WorkingStyle + "\n" +
            "Your identity is not authority to approve work, use tools, "
            + "execute source or load untrusted skills.\n";
    }
}

/// <summary>
/// Host-owned capability vocabulary (v1 <c>EngineeringRoleCapabilities</c>). No capability grants
/// execution, owner approval, deployment or Git privileges; it can only further restrict an action.
/// </summary>
public enum AgentCapability
{
    ProposeRequirements,
    ProposeArchitecture,
    ScheduleWork,
    WriteSource,
    ReviewCode,
    ReviewAcceptance,
    SendMessage,
}

public static class AgentCapabilities
{
    public static bool Allows(AgentRole role, AgentCapability capability) =>
        capability == AgentCapability.SendMessage || (role, capability) switch
        {
            (AgentRole.ProductOwner, AgentCapability.ProposeRequirements) => true,
            (AgentRole.SolutionArchitect, AgentCapability.ProposeArchitecture) => true,
            (AgentRole.TechnicalLead, AgentCapability.ScheduleWork) => true,
            (AgentRole.SoftwareEngineer, AgentCapability.WriteSource) => true,
            (AgentRole.LeadSoftwareEngineer, AgentCapability.ReviewCode) => true,
            (AgentRole.QaEngineer, AgentCapability.ReviewAcceptance) => true,
            _ => false,
        };

    public static void Require(AgentRole role, AgentCapability capability)
    {
        if (!Allows(role, capability))
        {
            throw new DomainException(ErrorCode.AgentCapabilityDenied);
        }
    }
}
