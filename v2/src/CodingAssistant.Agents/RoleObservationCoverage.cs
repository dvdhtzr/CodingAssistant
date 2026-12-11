using CodingAssistant.Application.Agents;
using CodingAssistant.Domain.Agents;

namespace CodingAssistant.Agents;

/// <summary>Opt-in metadata coverage only. Operation labels are selected from host-owned
/// contract identities and never interpreted as permission or model instructions.</summary>
public sealed class RoleObservationCoverage
{
    internal static AgentObservationOperation PipelineOperation(AgentCall call, string contract) =>
        (call.Role, call.Purpose, contract) switch
        {
            (AgentRole.ProductOwner, AgentPurpose.Interview, "product-owner.interview") => AgentObservationOperation.ProductOwnerInterview,
            (AgentRole.ProductOwner, AgentPurpose.Specification, "product-owner.specification") => AgentObservationOperation.ProductOwnerSpecification,
            (AgentRole.SolutionArchitect, AgentPurpose.Architecture, "solution-architect.recommendation") => AgentObservationOperation.SolutionArchitectRecommendation,
            (AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, "technical-lead.plan") => AgentObservationOperation.TechnicalLeadPlan,
            (AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, "technical-lead.reorganize") => AgentObservationOperation.TechnicalLeadReorganization,
            (AgentRole.SoftwareEngineer, AgentPurpose.SoftwareEngineer, "software-engineer.implement") => AgentObservationOperation.SoftwareEngineerImplementation,
            (AgentRole.SoftwareEngineer, AgentPurpose.SoftwareEngineer, "software-engineer.repair") => AgentObservationOperation.SoftwareEngineerRepair,
            (AgentRole.SoftwareEngineer, AgentPurpose.DraftPlan, "draft.manifest") => AgentObservationOperation.DraftManifest,
            (AgentRole.SoftwareEngineer, AgentPurpose.DraftFile, "draft.file") => AgentObservationOperation.DraftFile,
            (AgentRole.SoftwareEngineer, AgentPurpose.HtmlPreview, "html.preview") => AgentObservationOperation.HtmlPreview,
            (AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, "lead-review.file") => AgentObservationOperation.LeadFileReview,
            (AgentRole.QaEngineer, AgentPurpose.QaEngineer, "qa-review.file") => AgentObservationOperation.QaFileReview,
            (AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, "repair.recheck") => AgentObservationOperation.RepairRecheck,
            (AgentRole.QaEngineer, AgentPurpose.QaEngineer, "repair.recheck") => AgentObservationOperation.RepairRecheck,
            _ => AgentObservationOperation.Unclassified,
        };

    internal static AgentObservationOperation DirectOperation(AgentCall call) =>
        (call.Role, call.Purpose, call.ObservationOperation) switch
        {
            (AgentRole.ProductOwner, AgentPurpose.Specification, AgentObservationOperation.ProductOwnerKnowledgeSpecification) => AgentObservationOperation.ProductOwnerKnowledgeSpecification,
            (AgentRole.SolutionArchitect, AgentPurpose.Architecture, AgentObservationOperation.SolutionArchitectKnowledgeRecommendation) => AgentObservationOperation.SolutionArchitectKnowledgeRecommendation,
            (AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, AgentObservationOperation.TechnicalLeadKnowledgePlan) => AgentObservationOperation.TechnicalLeadKnowledgePlan,
            (AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, AgentObservationOperation.TechnicalLeadCommunication) => AgentObservationOperation.TechnicalLeadCommunication,
            (AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, AgentObservationOperation.TechnicalLeadDelegatedTriage) => AgentObservationOperation.TechnicalLeadDelegatedTriage,
            (AgentRole.SoftwareEngineer, AgentPurpose.McpFixtureSelection, _) => AgentObservationOperation.McpFixtureSelection,
            (AgentRole.SoftwareEngineer, AgentPurpose.McpFixtureContinuation, _) => AgentObservationOperation.McpFixtureContinuation,
            (AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, AgentObservationOperation.LineageRecheck) => AgentObservationOperation.LineageRecheck,
            (AgentRole.QaEngineer, AgentPurpose.QaEngineer, AgentObservationOperation.LineageRecheck) => AgentObservationOperation.LineageRecheck,
            (AgentRole.LeadSoftwareEngineer, AgentPurpose.LeadSoftwareEngineer, AgentObservationOperation.IssueVerification) => AgentObservationOperation.IssueVerification,
            (AgentRole.QaEngineer, AgentPurpose.QaEngineer, AgentObservationOperation.IssueVerification) => AgentObservationOperation.IssueVerification,
            (AgentRole.QaEngineer, AgentPurpose.BehavioralContractReview, AgentObservationOperation.BehavioralContractReview) => AgentObservationOperation.BehavioralContractReview,
            _ => AgentObservationOperation.Unclassified,
        };
}
