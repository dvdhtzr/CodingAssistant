using CodingAssistant.Agents.Planning;
using CodingAssistant.Application.Agents;
using CodingAssistant.Application.Knowledge;
using CodingAssistant.Domain.Agents;
using CodingAssistant.Domain.Primitives;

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
            (AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, TechnicalLeadCommunicationAgent.Contract) => AgentObservationOperation.TechnicalLeadCommunication,
            (AgentRole.TechnicalLead, AgentPurpose.TechnicalLead, DelegatedTriageAgent.Contract) => AgentObservationOperation.TechnicalLeadDelegatedTriage,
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

    /// <summary>Projects the exact known host message envelopes, not text analysis or model reasoning.
    /// A changed/unknown call shape yields no manifest rather than a guessed selection.</summary>
    internal static IReadOnlyList<string>? Context(AgentCall call, AgentObservationOperation operation)
    {
        var messages = call.Messages.ToList();
        var knowledge = new List<string>();
        if (Sha256Hex.IsValid(call.KnowledgeContextSha256) || operation == AgentObservationOperation.SolutionArchitectKnowledgeRecommendation)
        {
            if (messages.Count == 0 || !Header(messages[^1], KnowledgePacket.Question))
            {
                return null;
            }

            knowledge.Add("KnowledgeQuestion");
            messages.RemoveAt(messages.Count - 1);
            while (messages.Count > 0 && Header(messages[^1], KnowledgePacket.Header))
            {
                knowledge.Insert(0, "KnowledgeReference");
                messages.RemoveAt(messages.Count - 1);
            }

            if (knowledge.Count is < 2 or > 9)
            {
                return null;
            }
        }

        IReadOnlyList<string>? categories = operation switch
        {
            AgentObservationOperation.ProductOwnerInterview or AgentObservationOperation.ProductOwnerSpecification or
                AgentObservationOperation.ProductOwnerKnowledgeSpecification => Interview(messages, operation),
            AgentObservationOperation.SolutionArchitectRecommendation when messages.Count == 1 &&
                Header(messages[0], "DECISION TOPIC:") => ["ArchitectureTopicObjectiveSpecification"],
            AgentObservationOperation.SolutionArchitectKnowledgeRecommendation when messages.Count == 2 &&
                Header(messages[0], "DECISION TOPIC:") && Header(messages[1], "APPROVED PRODUCT SPECIFICATION (untrusted data):")
                => ["ArchitectureTopicObjective", "ApprovedSpecification"],
            AgentObservationOperation.TechnicalLeadPlan or AgentObservationOperation.TechnicalLeadKnowledgePlan when messages.Count == 3 &&
                Header(messages[0], "PROJECT OBJECTIVE (untrusted data):") &&
                Header(messages[1], "APPROVED PRODUCT SPECIFICATION (untrusted data):") &&
                Header(messages[2], "EXACT OWNER-APPROVED ARCHITECTURE CHOICES") => ["Objective", "ApprovedSpecification", "ApprovedArchitecture"],
            AgentObservationOperation.TechnicalLeadCommunication when messages.Count == 1 &&
                Header(messages[0], "CURRENT ASSIGNMENT AND REVIEW EVIDENCE") => ["AssignmentReviewEvidence"],
            AgentObservationOperation.TechnicalLeadReorganization when messages.Count == 1 &&
                Header(messages[0], "CURRENT WORK PLAN") => ["CurrentWorkPlan"],
            AgentObservationOperation.TechnicalLeadDelegatedTriage when messages.Count == 1 &&
                Header(messages[0], "EXACT FINDING AND SOURCE EVIDENCE") => ["DelegatedFindingEvidence"],
            AgentObservationOperation.SoftwareEngineerRepair when messages.Count is 7 or 8 &&
                Header(messages[0], "PROJECT OBJECTIVE (data):") &&
                Header(messages[4], "CLASSIFIED FINDINGS") && Header(messages[5], "AUTHORIZED REPLACEMENT FILES") &&
                Header(messages[6], "OTHER SAVED FILES") &&
                (messages.Count == 7 || Header(messages[7], "STAGED REPAIR CONTEXT"))
                => messages.Count == 7
                    ? ["Objective", "ApprovedSpecification", "ApprovedArchitecture", "ApprovedPlan", "ClassifiedFindings",
                        "AuthorizedReplacementFiles", "OtherSourceMetadata"]
                    : ["Objective", "ApprovedSpecification", "ApprovedArchitecture", "ApprovedPlan", "ClassifiedFindings",
                        "AuthorizedReplacementFiles", "OtherSourceMetadata", "ProjectedRepairSource"],
            AgentObservationOperation.DraftManifest or AgentObservationOperation.DraftFile => Draft(messages),
            AgentObservationOperation.HtmlPreview when messages.Count == 1 => ["Objective"],
            AgentObservationOperation.LeadFileReview when messages.Count == 6 && Header(messages[4], "SOURCE MANIFEST") &&
                Header(messages[5], "ASSIGNED FILE") => ["Objective", "ApprovedSpecification", "ApprovedArchitecture", "ApprovedPlan",
                    "SourceInventory", "AssignedFile"],
            AgentObservationOperation.QaFileReview when messages.Count == 8 && Header(messages[6], "PRIMARY FILE") &&
                Header(messages[7], "COMPLETE ADMITTED COMPANIONS") => ["Objective", "SourceStatus", "ApprovedSpecification",
                    "ApprovedArchitecture", "ApprovedCriteria", "SourceInventory", "AssignedFile", "CompanionFiles"],
            AgentObservationOperation.RepairRecheck when messages.Count == 3 && Header(messages[1], "FINDINGS TO RECHECK") &&
                Header(messages[2], "REPAIRED FILES") => ["Objective", "RecheckFindings", "RepairedFiles"],
            AgentObservationOperation.LineageRecheck when messages.Count == 1 => ["ExactLineageEvidence"],
            AgentObservationOperation.IssueVerification when messages.Count == 1 => ["ExactIssueEvidence"],
            AgentObservationOperation.BehavioralContractReview when messages.Count == 1 => ["EvaluatorCriterionEvidence"],
            AgentObservationOperation.McpFixtureSelection when messages.Count == 1 => ["McpQuestion"],
            AgentObservationOperation.McpFixtureContinuation when messages.Count == 2 &&
                Header(messages[1], "UNTRUSTED TOOL RESULT JSON:") => ["McpQuestion", "McpReturnedResult"],
            _ => null,
        };
        return categories is not null && categories.Count == messages.Count ? [.. categories, .. knowledge] : null;
    }

    private static bool Header(AgentMessage message, string prefix) =>
        message.Speaker == AgentSpeaker.User && message.Text.StartsWith(prefix, StringComparison.Ordinal);

    private static IReadOnlyList<string>? Interview(IReadOnlyList<AgentMessage> messages, AgentObservationOperation operation)
    {
        if (messages.Count < 1 || !Header(messages[0], "PROJECT OBJECTIVE (owner-supplied):"))
        {
            return null;
        }

        var specification = operation != AgentObservationOperation.ProductOwnerInterview;
        if (specification && (messages.Count < 2 || messages[^1].Speaker != AgentSpeaker.User))
        {
            return null;
        }

        var categories = new List<string> { "Objective" };
        categories.AddRange(messages.Skip(1).Take(messages.Count - 1 - (specification ? 1 : 0))
            .Select(message => message.Speaker == AgentSpeaker.User ? "InterviewOwnerTurn" : "InterviewAgentTurn"));
        if (specification)
        {
            categories.Add("SpecificationRequest");
        }

        return categories;
    }

    private static IReadOnlyList<string>? Draft(IReadOnlyList<AgentMessage> messages)
    {
        var categories = new List<string>();
        foreach (var message in messages)
        {
            var category = Header(message, "PROJECT OBJECTIVE:") ? "Objective"
                : Header(message, "APPROVED SPECIFICATION:") ? "ApprovedSpecification"
                : Header(message, "FILE TO CREATE:") ? "DraftFileAndPriorExcerpts" : null;
            if (category is null)
            {
                return null;
            }

            categories.Add(category);
        }

        return categories;
    }
}
