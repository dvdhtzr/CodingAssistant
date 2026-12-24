import { ApiError, invalidateSession, sessionToken } from '../shared/api';
import type { ProductOperations } from './generated/product.generated';
import type { ProductOperations as NextOperations } from './generated/next.generated';
import type { ProductOperations as EngineeringOperations } from './generated/engineering.generated';
import type { ProductOperations as AdvancedOperations } from './generated/advanced.generated';
import type { ProductOperations as CapabilityOperations } from './generated/capabilities.generated';
import type { ProductOperations as CoordinationOperations } from './generated/coordination.generated';
import {
  coordinationStatus,
  coordinationGrant,
  sourcePreview,
  sourceAdmission,
} from './coordinationGrantModel';
import {
  interviewView,
  decisionsView,
  decisionView,
  planReadView,
  planView,
} from './planningModel';
import { openedProject } from './guideModel';
import { importRequest } from './importModel';
import { featureView, projectList, projectView, statusView, validId } from './model';

type Operations = ProductOperations &
  NextOperations &
  EngineeringOperations &
  AdvancedOperations &
  CapabilityOperations &
  CoordinationOperations;
type ContextReads =
  | 'V9LocalModels'
  | 'V9Interview'
  | 'V9ArchitectureDecisions'
  | 'V9ArchitectureReadiness'
  | 'V9ImplementationPlan'
  | 'V9ProjectActivity';
type Response<K extends keyof Operations> = Operations[K]['response'];
type Body<K extends keyof Operations> = Operations[K]['body'];
type CoreId = Exclude<keyof Operations, 'V9LocalSession'>;
const operations = {
  EF4CoordinationStatus: {
    method: 'GET',
    route: '/api/projects/{projectId}/coordination',
    status: 200,
  },
  EF4CoordinationPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/coordination/preview',
    status: 200,
  },
  EF4CoordinationApprove: {
    method: 'POST',
    route: '/api/projects/{projectId}/coordination/approve',
    status: 200,
  },
  EF4CoordinationRevoke: {
    method: 'POST',
    route: '/api/projects/{projectId}/coordination/revoke',
    status: 200,
  },
  EF4CoordinationReconcile: {
    method: 'GET',
    route: '/api/projects/{projectId}/coordination/grants/{grantId}',
    status: 200,
  },
  EF4SourcePreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/coordination/source-preview',
    status: 200,
  },
  EF4SourceConfirm: {
    method: 'POST',
    route: '/api/projects/{projectId}/coordination/source-confirm',
    status: 200,
  },
  V9Status: { method: 'GET', route: '/api/status', status: 200 },
  V9Features: { method: 'GET', route: '/api/features', status: 200 },
  V9ListProjects: { method: 'GET', route: '/api/projects', status: 200 },
  V9CreateProject: { method: 'POST', route: '/api/projects', status: 201 },
  V9GetProject: { method: 'GET', route: '/api/projects/{projectId}', status: 200 },
  V9DeleteProject: { method: 'DELETE', route: '/api/projects/{projectId}', status: 204 },
  V9ResetWorkflow: {
    method: 'POST',
    route: '/api/projects/{projectId}/workflow-reset',
    status: 200,
  },
  V9ProjectActivity: { method: 'GET', route: '/api/projects/{projectId}/activity', status: 200 },
  V9AgentRoster: { method: 'GET', route: '/api/agents/roster', status: 200 },
  V9LocalModels: { method: 'GET', route: '/api/models', status: 200 },
  V9RoleModels: { method: 'GET', route: '/api/projects/{projectId}/agent-models', status: 200 },
  V9InferenceLeases: {
    method: 'GET',
    route: '/api/projects/{projectId}/inference-leases',
    status: 200,
  },
  V9Interview: { method: 'GET', route: '/api/projects/{projectId}/interview', status: 200 },
  V9InterviewTurn: {
    method: 'POST',
    route: '/api/projects/{projectId}/interview/turns',
    status: 200,
  },
  V9DraftSpecification: {
    method: 'POST',
    route: '/api/projects/{projectId}/interview/specifications',
    status: 200,
  },
  V9ApproveSpecification: {
    method: 'POST',
    route: '/api/projects/{projectId}/interview/approval',
    status: 200,
  },
  V9Handoffs: { method: 'GET', route: '/api/projects/{projectId}/handoffs', status: 200 },
  V9RuntimeProfiles: { method: 'GET', route: '/api/runtime-profiles', status: 200 },
  V9ArchitectureReadiness: {
    method: 'GET',
    route: '/api/projects/{projectId}/architecture-readiness',
    status: 200,
  },
  V9ArchitectureDecisions: {
    method: 'GET',
    route: '/api/projects/{projectId}/architecture-decisions',
    status: 200,
  },
  V9ArchitectureHistory: {
    method: 'GET',
    route: '/api/projects/{projectId}/architecture-decisions/{topic}/history',
    status: 200,
  },
  V9RecommendArchitecture: {
    method: 'POST',
    route: '/api/projects/{projectId}/architecture-decisions/recommend',
    status: 201,
  },
  V9ProposeArchitecture: {
    method: 'POST',
    route: '/api/projects/{projectId}/architecture-decisions',
    status: 201,
  },
  V9ReviewArchitecture: {
    method: 'POST',
    route: '/api/projects/{projectId}/architecture-decisions/{topic}/review',
    status: 200,
  },
  V9ImplementationPlan: {
    method: 'GET',
    route: '/api/projects/{projectId}/implementation-plan',
    status: 200,
  },
  V9GeneratePlan: {
    method: 'POST',
    route: '/api/projects/{projectId}/implementation-plan/generate',
    status: 201,
  },
  V9ApprovePlan: {
    method: 'POST',
    route: '/api/projects/{projectId}/implementation-plan/approve',
    status: 200,
  },
  V9StartEngineering: {
    method: 'POST',
    route: '/api/projects/{projectId}/engineering-runs',
    status: 202,
  },
  V9DeliveryEvidence: {
    method: 'GET',
    route: '/api/projects/{projectId}/delivery-evidence',
    status: 200,
  },
  V9LatestEngineering: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/latest',
    status: 200,
  },
  V9EngineeringRun: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}',
    status: 200,
  },
  V9CancelEngineering: {
    method: 'POST',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/cancel',
    status: 200,
  },
  V9EngineeringMessages: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-messages',
    status: 200,
  },
  V9SourceReadiness: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/source-readiness',
    status: 200,
  },
  V9StaticPreflight: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/static-web-preflight',
    status: 200,
  },
  V9VerificationScope: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/verification-scope',
    status: 200,
  },
  V9SmokeEvidence: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/source-smoke-evidence',
    status: 200,
  },
  V9Atlas: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/atlas',
    status: 200,
  },
  V9RepairProgress: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/repair-progress',
    status: 200,
  },
  V9AtlasEvidence: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/atlas/evidence',
    status: 200,
  },
  V9AtlasEvents: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/atlas-events',
    status: 200,
  },
  V9AtlasReplay: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/atlas/replay',
    status: 200,
  },
  V9AtlasFrame: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/atlas/replay/{sequence}',
    status: 200,
  },
  V9AtlasPath: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/atlas/path',
    status: 200,
  },
  V9AtlasDrift: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-runs/{runId}/atlas/drift',
    status: 200,
  },
  V9StartLeadReview: {
    method: 'POST',
    route: '/api/projects/{projectId}/lead-reviews',
    status: 202,
  },
  V9LatestLeadReview: {
    method: 'GET',
    route: '/api/projects/{projectId}/lead-reviews/latest',
    status: 200,
  },
  V9LeadReview: {
    method: 'GET',
    route: '/api/projects/{projectId}/lead-reviews/{reviewId}',
    status: 200,
  },
  V9CancelLeadReview: {
    method: 'POST',
    route: '/api/projects/{projectId}/lead-reviews/{reviewId}/cancel',
    status: 200,
  },
  V9StartQaReview: { method: 'POST', route: '/api/projects/{projectId}/qa-reviews', status: 202 },
  V9LatestQaReview: {
    method: 'GET',
    route: '/api/projects/{projectId}/qa-reviews/latest',
    status: 200,
  },
  V9QaReview: {
    method: 'GET',
    route: '/api/projects/{projectId}/qa-reviews/{reviewId}',
    status: 200,
  },
  V9CancelQaReview: {
    method: 'POST',
    route: '/api/projects/{projectId}/qa-reviews/{reviewId}/cancel',
    status: 200,
  },
  V9AdaptiveWorkPlan: {
    method: 'GET',
    route: '/api/projects/{projectId}/adaptive-work-plan',
    status: 200,
  },
  V9WorkPlan: { method: 'GET', route: '/api/projects/{projectId}/work-plan', status: 200 },
  V9ProposeWorkPlan: {
    method: 'POST',
    route: '/api/projects/{projectId}/work-plan/proposals',
    status: 200,
  },
  V9Delegation: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-delegation',
    status: 200,
  },
  V9TeamAuthorization: {
    method: 'GET',
    route: '/api/projects/{projectId}/upfront-team-authorization',
    status: 200,
  },
  V9DelegationHistory: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-delegation/history',
    status: 200,
  },
  V9ProposeDelegation: {
    method: 'POST',
    route: '/api/projects/{projectId}/engineering-delegation/propose',
    status: 200,
  },
  V9ApproveDelegation: {
    method: 'POST',
    route: '/api/projects/{projectId}/engineering-delegation/approve',
    status: 200,
  },
  V9RevokeDelegation: {
    method: 'POST',
    route: '/api/projects/{projectId}/engineering-delegation/revoke',
    status: 200,
  },
  V9CollaborationPreview: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/preview',
    status: 200,
  },
  V9StartCollaboration: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration',
    status: 200,
  },
  V9LatestCollaboration: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/latest',
    status: 200,
  },
  V9Collaboration: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/{sessionId}',
    status: 200,
  },
  V9CancelCollaboration: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/cancel',
    status: 200,
  },
  V9ResumeCollaboration: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/resume',
    status: 200,
  },
  V9AgentCommunications: {
    method: 'GET',
    route: '/api/projects/{projectId}/agent-communications',
    status: 200,
  },
  V9EngineeringIssues: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-issues',
    status: 200,
  },
  V9VerifyIssue: {
    method: 'POST',
    route: '/api/projects/{projectId}/engineering-issues/verify',
    status: 200,
  },
  V9IssueVerification: {
    method: 'GET',
    route: '/api/projects/{projectId}/engineering-issues/verifications/{id}',
    status: 200,
  },
  V9ProposeRepair: {
    method: 'POST',
    route: '/api/projects/{projectId}/repair-proposals',
    status: 200,
  },
  V9LatestRepair: {
    method: 'GET',
    route: '/api/projects/{projectId}/repair-proposals/latest',
    status: 200,
  },
  V9RepairProposal: {
    method: 'GET',
    route: '/api/projects/{projectId}/repair-proposals/{proposalId}/triage',
    status: 200,
  },
  V9ClassifyRepair: {
    method: 'POST',
    route: '/api/projects/{projectId}/repair-proposals/{proposalId}/triage',
    status: 200,
  },
  V9StartRepairCycle: {
    method: 'POST',
    route: '/api/projects/{projectId}/repair-cycles',
    status: 200,
  },
  V9RepairCycles: { method: 'GET', route: '/api/projects/{projectId}/repair-cycles', status: 200 },
  V9LatestRepairCycle: {
    method: 'GET',
    route: '/api/projects/{projectId}/repair-cycles/latest',
    status: 200,
  },
  V9RepairCycle: {
    method: 'GET',
    route: '/api/projects/{projectId}/repair-cycles/{cycleId}',
    status: 200,
  },
  V9StagedSuccessorPreview: {
    method: 'GET',
    route: '/api/projects/{projectId}/repair-cycles/{cycleId}/staged-successor-preview',
    status: 200,
  },
  V9StartRecheck: {
    method: 'POST',
    route: '/api/projects/{projectId}/repair-cycles/{cycleId}/recheck',
    status: 200,
  },
  V9LatestRecheck: {
    method: 'GET',
    route: '/api/projects/{projectId}/repair-cycles/{cycleId}/recheck/latest',
    status: 200,
  },
  V9HistoricalRecheck: {
    method: 'GET',
    route: '/api/projects/{projectId}/repair-cycles/{cycleId}/recheck/{recheckId}',
    status: 200,
  },
  V9ResumeCollaborationAfterRepair: {
    method: 'POST',
    route: '/api/projects/{projectId}/repair-cycles/{cycleId}/resume-collaboration',
    status: 200,
  },
  V9CancelRepairCycle: {
    method: 'POST',
    route: '/api/projects/{projectId}/repair-cycles/{cycleId}/cancel',
    status: 200,
  },
  V9IssueDisposition: {
    method: 'POST',
    route: '/api/projects/{projectId}/engineering-issues/{issueId}/disposition',
    status: 200,
  },
  V9RepairRecovery: {
    method: 'GET',
    route: '/api/projects/{projectId}/repair-proposals/{proposalId}/recovery',
    status: 200,
  },
  V9StartDecision: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/decisions',
    status: 200,
  },
  V9Decisions: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/decisions',
    status: 200,
  },
  V9DelegatedReviews: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/reviews',
    status: 200,
  },
  V9DispatchReview: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/decisions/{decisionId}/review',
    status: 200,
  },
  V9PreviewRepairGrant: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/repair-grants/preview',
    status: 200,
  },
  V9ApproveRepairGrant: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/repair-grants',
    status: 200,
  },
  V9RepairGrants: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/repair-grants',
    status: 200,
  },
  V9RevokeRepairGrant: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/repair-grants/{grantId}/revoke',
    status: 200,
  },
  V9AdmitDelegatedRepair: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/repairs',
    status: 200,
  },
  V9StartDelegatedTriage: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/triage',
    status: 200,
  },
  V9DelegatedTriage: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/triage',
    status: 200,
  },
  V9AdaptiveRemediation: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/adaptive-work-plan',
    status: 200,
  },
  V9PreviewLineage: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/lineage-repair/preview',
    status: 200,
  },
  V9LineageIds: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/lineage-repair',
    status: 200,
  },
  V9ApproveLineage: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/lineage-repair',
    status: 200,
  },
  V9AdmitLineage: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/{sessionId}/lineage-repair/admit',
    status: 200,
  },
  V9LineageAuthorization: {
    method: 'GET',
    route: '/api/projects/{projectId}/collaboration/lineage-repair/{authorizationId}',
    status: 200,
  },
  V9RevokeLineage: {
    method: 'POST',
    route: '/api/projects/{projectId}/collaboration/lineage-repair/{authorizationId}/revoke',
    status: 200,
  },
  V9AtlasImports: { method: 'GET', route: '/api/projects/{projectId}/atlas-imports', status: 200 },
  V9ImportAtlas: { method: 'POST', route: '/api/projects/{projectId}/atlas-imports', status: 200 },
  V9ImportedAtlasDrift: {
    method: 'GET',
    route: '/api/projects/{projectId}/atlas-imports/drift',
    status: 200,
  },
  V9NewestGitHubCommit: { method: 'GET', route: '/api/github/newest-commit', status: 200 },
  V9OpenGitHubProject: { method: 'POST', route: '/api/projects/open-github', status: 200 },
  V9WebTests: {
    method: 'GET',
    route: '/api/projects/{projectId}/web-tests',
    status: 200,
  },
  V9ProposeWebTests: {
    method: 'POST',
    route: '/api/projects/{projectId}/web-tests/lists',
    status: 200,
  },
  V9ApproveWebTests: {
    method: 'POST',
    route: '/api/projects/{projectId}/web-tests/lists/{listId}/approve',
    status: 200,
  },
  V9StartWebTestRun: {
    method: 'POST',
    route: '/api/projects/{projectId}/web-tests/runs',
    status: 200,
  },
  V9CancelWebTests: {
    method: 'POST',
    route: '/api/projects/{projectId}/web-tests/{id}/cancel',
    status: 200,
  },
  V9RepositoryRuns: {
    method: 'GET',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/runs',
    status: 200,
  },
  V9StartRepositoryRun: {
    method: 'POST',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/runs',
    status: 200,
  },
  V9CancelRepositoryRun: {
    method: 'POST',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/runs/{runId}/cancel',
    status: 200,
  },
  V9ProjectChanges: {
    method: 'GET',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/changes',
    status: 200,
  },
  V9StartProjectChange: {
    method: 'POST',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/changes',
    status: 200,
  },
  V9CancelProjectChange: {
    method: 'POST',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/changes/{changeId}/cancel',
    status: 200,
  },
  V9ProjectGuide: {
    method: 'GET',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/guide',
    status: 200,
  },
  V9StartProjectGuide: {
    method: 'POST',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/guide',
    status: 200,
  },
  V9CancelProjectGuide: {
    method: 'POST',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/guide/{guideId}/cancel',
    status: 200,
  },
  V9AtlasImport: {
    method: 'GET',
    route: '/api/projects/{projectId}/atlas-imports/{importId}',
    status: 200,
  },
  V9AtlasImportFile: {
    method: 'GET',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/file',
    status: 200,
  },
  V9AtlasImportPath: {
    method: 'GET',
    route: '/api/projects/{projectId}/atlas-imports/{importId}/path',
    status: 200,
  },
  V9KnowledgeCurationEvidence: {
    method: 'GET',
    route: '/api/projects/{projectId}/knowledge/curation/evidence',
    status: 200,
  },
  V9KnowledgeSources: {
    method: 'GET',
    route: '/api/projects/{projectId}/knowledge/sources',
    status: 200,
  },
  V9KnowledgeSourcePreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/sources/preview',
    status: 200,
  },
  V9KnowledgeApproveSource: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/sources/approve',
    status: 200,
  },
  V9KnowledgeRevokePreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/sources/revoke-preview',
    status: 200,
  },
  V9KnowledgeRevokeSource: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/sources/revoke',
    status: 204,
  },
  V9KnowledgeIndexPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/index/preview',
    status: 200,
  },
  V9KnowledgeIndex: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/index',
    status: 204,
  },
  V9KnowledgeSearchPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/search/preview',
    status: 200,
  },
  V9KnowledgeSearch: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/search',
    status: 200,
  },
  V9KnowledgeArchitecturePreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/architecture/preview',
    status: 200,
  },
  V9KnowledgeRecommend: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/architecture/recommend',
    status: 200,
  },
  V9KnowledgeUsage: {
    method: 'GET',
    route: '/api/projects/{projectId}/knowledge/architecture/usage/{proposalSha256}',
    status: 200,
  },
  V9KnowledgeRequirementsPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/requirements/preview',
    status: 200,
  },
  V9KnowledgeDraft: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/requirements/draft',
    status: 200,
  },
  V9KnowledgePlanPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/plan/preview',
    status: 200,
  },
  V9KnowledgePlan: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/plan/generate',
    status: 200,
  },
  V9KnowledgeEngineeringPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/engineering/preview',
    status: 200,
  },
  V9KnowledgeEngineeringStart: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/engineering/start',
    status: 202,
  },
  V9KnowledgeLeadPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/lead-review/preview',
    status: 200,
  },
  V9KnowledgeLeadStart: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/lead-review/start',
    status: 202,
  },
  V9KnowledgeQaPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/qa-review/preview',
    status: 200,
  },
  V9KnowledgeQaStart: {
    method: 'POST',
    route: '/api/projects/{projectId}/knowledge/qa-review/start',
    status: 202,
  },
  V9McpGrants: {
    method: 'GET',
    route: '/api/projects/{projectId}/mcp-fixture/grants',
    status: 200,
  },
  V9McpGrantPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/mcp-fixture/grants/preview',
    status: 200,
  },
  V9McpApprove: {
    method: 'POST',
    route: '/api/projects/{projectId}/mcp-fixture/grants/approve',
    status: 200,
  },
  V9McpRevokePreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/mcp-fixture/grants/revoke-preview',
    status: 200,
  },
  V9McpRevoke: {
    method: 'POST',
    route: '/api/projects/{projectId}/mcp-fixture/grants/revoke',
    status: 204,
  },
  V9McpInvocationPreview: {
    method: 'POST',
    route: '/api/projects/{projectId}/mcp-fixture/invocations/preview',
    status: 200,
  },
  V9McpInvoke: {
    method: 'POST',
    route: '/api/projects/{projectId}/mcp-fixture/invocations/run',
    status: 200,
  },
  V9ObservationHistory: {
    method: 'GET',
    route: '/api/projects/{projectId}/observatory/invocations',
    status: 200,
  },
  V9ObservationDetail: {
    method: 'GET',
    route: '/api/projects/{projectId}/observatory/invocations/{invocationId}',
    status: 200,
  },
  V9ObservationArtifact: {
    method: 'GET',
    route: '/api/projects/{projectId}/observatory/artifacts/{invocationId}/{leaseId}',
    status: 200,
  },
  V9ObservationSourceWrite: {
    method: 'GET',
    route: '/api/projects/{projectId}/observatory/source-writes/{leaseId}',
    status: 200,
  },
  V9ObservationOrdinaryRecheck: {
    method: 'GET',
    route: '/api/projects/{projectId}/observatory/ordinary-rechecks/{jobId}/{leaseId}',
    status: 200,
  },
  V9ObservationLineageRecheck: {
    method: 'GET',
    route: '/api/projects/{projectId}/observatory/lineage-rechecks/{jobId}/{leaseId}',
    status: 200,
  },
} as const satisfies { [K in CoreId]: Pick<Operations[K], 'method' | 'route' | 'status'> };

export class ProductError extends ApiError {
  constructor(
    status: number,
    readonly code: string | null,
  ) {
    super(status);
  }
}

export class ProductClient {
  // Explicit owner-token entry is in memory only, for Hosts without Windows bootstrap.
  constructor(private readonly manualToken: string | null = null) {
    if (manualToken !== null && !/^[a-f0-9]{64}$/.test(manualToken))
      throw new Error('Invalid owner token format');
  }

  token = (): Promise<string> =>
    this.manualToken !== null ? Promise.resolve(this.manualToken) : sessionToken();

  private async send<K extends CoreId>(
    id: K,
    signal: AbortSignal,
    project?: string,
    query?: Operations[K]['query'],
    body?: Body<K>,
    topic?: string,
    extraPath?: Record<string, unknown>,
  ): Promise<Response<K>> {
    const operation = operations[id];
    if (operation.route.includes('{projectId}') && !validId(project))
      throw new Error('Invalid project identifier');
    if (operation.route.includes('{topic}') && !/^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/.test(topic ?? ''))
      throw new Error('Invalid topic');
    let path = operation.route
      .replace('{projectId}', project ?? '')
      .replace('{topic}', topic ?? '');
    path = path.replace(/\{(\w+)\}/g, (_, key: string) => {
      const value = extraPath?.[key];
      if (key === 'sequence') {
        if (
          !Number.isSafeInteger(Number(value)) ||
          Number(value) < 1 ||
          !/^[1-9][0-9]*$/.test(String(value))
        )
          throw new Error('Invalid sequence');
      } else if (key === 'issueId' || key === 'proposalSha256') {
        if (typeof value !== 'string' || !/^[a-f0-9]{64}$/.test(value))
          throw new Error('Invalid issue identifier');
      } else if (!validId(value)) throw new Error('Invalid route identifier');
      return encodeURIComponent(String(value));
    });
    if (query)
      path +=
        '?' +
        new URLSearchParams(
          Object.entries(query)
            .filter(([, value]) => value !== undefined && value !== null)
            .map(([key, value]) => [key, String(value)]),
        ).toString();
    const read = operation.method === 'GET';
    for (let attempt = 0; attempt < (read && this.manualToken === null ? 2 : 1); attempt++) {
      const token = await this.token();
      if (signal.aborted) throw new DOMException('Aborted', 'AbortError');
      const response = await fetch(path, {
        method: operation.method,
        signal,
        cache: 'no-store',
        credentials: 'omit',
        redirect: 'error',
        headers: {
          Authorization: 'Bearer ' + token,
          ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
        },
        ...(body === undefined ? {} : { body: JSON.stringify(body) }),
      });
      if (response.status === 401 && this.manualToken === null) {
        invalidateSession(token);
        if (read && attempt === 0) continue;
      }
      if (response.status !== operation.status) {
        let code: string | null = null;
        try {
          const value: unknown = await response.json();
          if (
            value &&
            typeof value === 'object' &&
            'error' in value &&
            typeof value.error === 'string' &&
            /^[A-Z0-9_]{1,80}$/.test(value.error)
          )
            code = value.error;
        } catch {
          /* Empty auth errors are expected. */
        }
        throw new ProductError(response.status, code);
      }
      return (operation.status === 204 ? undefined : await response.json()) as Response<K>;
    }
    throw new ProductError(401, null);
  }

  async coordinationStatus(id: string, signal: AbortSignal) {
    return coordinationStatus(await this.send('EF4CoordinationStatus', signal, id), id);
  }
  async coordinationPreview(id: string, body: Body<'EF4CoordinationPreview'>, signal: AbortSignal) {
    return coordinationGrant(
      await this.send('EF4CoordinationPreview', signal, id, undefined, body),
      id,
      body.phase,
    );
  }
  async coordinationApprove(id: string, body: Body<'EF4CoordinationApprove'>, signal: AbortSignal) {
    return coordinationGrant(
      await this.send('EF4CoordinationApprove', signal, id, undefined, body),
      id,
      body.phase,
      body.grantId,
    );
  }
  async coordinationRevoke(id: string, body: Body<'EF4CoordinationRevoke'>, signal: AbortSignal) {
    return coordinationGrant(
      await this.send('EF4CoordinationRevoke', signal, id, undefined, body),
      id,
      body.phase,
      body.grantId,
    );
  }
  async coordinationReconcile(id: string, phase: string, grantId: string, signal: AbortSignal) {
    return coordinationGrant(
      await this.send('EF4CoordinationReconcile', signal, id, { phase }, undefined, undefined, {
        grantId,
      }),
      id,
      phase,
      grantId,
    );
  }
  async coordinationSourcePreview(id: string, body: Body<'EF4SourcePreview'>, signal: AbortSignal) {
    return sourcePreview(
      await this.send('EF4SourcePreview', signal, id, undefined, body),
      id,
      body.grantId,
    );
  }
  async coordinationSourceConfirm(id: string, body: Body<'EF4SourceConfirm'>, signal: AbortSignal) {
    return sourceAdmission(
      await this.send('EF4SourceConfirm', signal, id, undefined, body),
      id,
      body.grantId,
    );
  }

  async status(signal: AbortSignal) {
    return statusView(await this.send('V9Status', signal));
  }
  async features(signal: AbortSignal) {
    return featureView(await this.send('V9Features', signal));
  }
  async projects(signal: AbortSignal) {
    return projectList(await this.send('V9ListProjects', signal, undefined, { limit: 100 }));
  }
  async project(id: string, signal: AbortSignal) {
    return projectView(await this.send('V9GetProject', signal, id), id);
  }
  async create(body: Body<'V9CreateProject'>, signal: AbortSignal) {
    return projectView(await this.send('V9CreateProject', signal, undefined, undefined, body));
  }
  delete(id: string, signal: AbortSignal) {
    return this.send('V9DeleteProject', signal, id);
  }
  resetWorkflow(
    id: string,
    requestId: string,
    scope: string,
    confirmation: string,
    signal: AbortSignal,
  ) {
    return this.send('V9ResetWorkflow', signal, id, undefined, { requestId, scope, confirmation });
  }
  activity(id: string, after: number, signal: AbortSignal) {
    return this.send('V9ProjectActivity', signal, id, { after, limit: 200 });
  }
  roster(signal: AbortSignal) {
    return this.send('V9AgentRoster', signal);
  }
  runtimeProfiles(signal: AbortSignal) {
    return this.send('V9RuntimeProfiles', signal);
  }
  roleModels(id: string, signal: AbortSignal) {
    return this.send('V9RoleModels', signal, id);
  }
  leases(id: string, signal: AbortSignal) {
    return this.send('V9InferenceLeases', signal, id, { limit: 200 });
  }
  handoffs(id: string, signal: AbortSignal) {
    return this.send('V9Handoffs', signal, id);
  }
  async interview(id: string, signal: AbortSignal) {
    return interviewView(await this.send('V9Interview', signal, id), id);
  }
  async interviewTurn(id: string, body: Body<'V9InterviewTurn'>, signal: AbortSignal) {
    return interviewView(await this.send('V9InterviewTurn', signal, id, undefined, body), id);
  }
  async draftSpecification(id: string, body: Body<'V9DraftSpecification'>, signal: AbortSignal) {
    return interviewView(await this.send('V9DraftSpecification', signal, id, undefined, body), id);
  }
  async approveSpecification(
    id: string,
    body: Body<'V9ApproveSpecification'>,
    signal: AbortSignal,
  ) {
    return interviewView(
      await this.send('V9ApproveSpecification', signal, id, undefined, body),
      id,
    );
  }
  async decisions(id: string, signal: AbortSignal) {
    return decisionsView(await this.send('V9ArchitectureDecisions', signal, id), id);
  }
  async decisionHistory(id: string, topic: string, signal: AbortSignal) {
    const result = decisionsView(
      await this.send('V9ArchitectureHistory', signal, id, undefined, undefined, topic),
      id,
    );
    if (result.decisions.some((d) => d.topic !== topic)) throw new Error('Wrong decision topic');
    return result;
  }
  async recommend(id: string, body: Body<'V9RecommendArchitecture'>, signal: AbortSignal) {
    return decisionView(
      await this.send('V9RecommendArchitecture', signal, id, undefined, body),
      id,
    );
  }
  async propose(id: string, body: Body<'V9ProposeArchitecture'>, signal: AbortSignal) {
    return decisionView(await this.send('V9ProposeArchitecture', signal, id, undefined, body), id);
  }
  async reviewDecision(
    id: string,
    topic: string,
    body: Body<'V9ReviewArchitecture'>,
    signal: AbortSignal,
  ) {
    return decisionView(
      await this.send('V9ReviewArchitecture', signal, id, undefined, body, topic),
      id,
    );
  }
  async plan(id: string, signal: AbortSignal) {
    return planReadView(await this.send('V9ImplementationPlan', signal, id), id);
  }
  async generatePlan(id: string, body: Body<'V9GeneratePlan'>, signal: AbortSignal) {
    return planView(await this.send('V9GeneratePlan', signal, id, undefined, body), id);
  }
  async approvePlan(id: string, body: Body<'V9ApprovePlan'>, signal: AbortSignal) {
    return planView(await this.send('V9ApprovePlan', signal, id, undefined, body), id);
  }
  // Every route/method/status is mechanically checked against the retained generated contract.
  // There is no arbitrary URL or retry for an owner mutation.
  engineering<K extends keyof EngineeringOperations>(
    id: K,
    project: string,
    signal: AbortSignal,
    args: {
      path?: Omit<EngineeringOperations[K]['path'], 'projectId'>;
      query?: EngineeringOperations[K]['query'];
      body?: EngineeringOperations[K]['body'];
    } = {},
  ): Promise<Response<K>> {
    return this.send<K>(
      id,
      signal,
      project,
      args.query as Operations[K]['query'] | undefined,
      args.body as Body<K> | undefined,
      undefined,
      args.path as Record<string, unknown> | undefined,
    );
  }
  advanced<K extends keyof AdvancedOperations>(
    id: K,
    project: string,
    signal: AbortSignal,
    args: {
      path?: Omit<AdvancedOperations[K]['path'], 'projectId'>;
      query?: AdvancedOperations[K]['query'];
      body?: AdvancedOperations[K]['body'];
    } = {},
  ): Promise<Response<K>> {
    return this.send<K>(
      id,
      signal,
      project,
      args.query as Operations[K]['query'] | undefined,
      args.body as Body<K> | undefined,
      undefined,
      args.path as Record<string, unknown> | undefined,
    );
  }
  async capability<K extends keyof CapabilityOperations>(
    id: K,
    project: string,
    signal: AbortSignal,
    args: {
      path?: Omit<CapabilityOperations[K]['path'], 'projectId'>;
      query?: CapabilityOperations[K]['query'];
      body?: CapabilityOperations[K]['body'];
    } = {},
  ): Promise<Response<K>> {
    const features = await this.features(signal);
    if (
      (id.startsWith('V9Knowledge') && !features.knowledgeEnabled) ||
      (id.startsWith('V9Mcp') && !features.mcpFixtureEnabled) ||
      (id.startsWith('V9Observation') && !features.observatoryEnabled)
    )
      throw new Error('Host capability not enabled');
    return this.send<K>(
      id,
      signal,
      project,
      args.query as Operations[K]['query'] | undefined,
      args.body as Body<K> | undefined,
      undefined,
      args.path as Record<string, unknown> | undefined,
    );
  }
  contextRead<K extends ContextReads>(
    id: K,
    project: string,
    signal: AbortSignal,
    query?: Operations[K]['query'],
  ): Promise<Response<K>> {
    return this.send<K>(id, signal, id === 'V9LocalModels' ? undefined : project, query);
  }
  async newestCommit(repositoryUrl: string, signal: AbortSignal) {
    const found = await this.send('V9NewestGitHubCommit', signal, undefined, { repositoryUrl });
    const exact = importRequest(String(found.repositoryUrl), String(found.commitSha));
    if (exact.repositoryUrl !== repositoryUrl) throw new Error('Another project was looked up');
    return exact;
  }
  async openGitHub(body: Body<'V9OpenGitHubProject'>, signal: AbortSignal) {
    return openedProject(
      await this.send('V9OpenGitHubProject', signal, undefined, undefined, body),
      body,
    );
  }
  async guideMarkdown(project: string, importId: string, guideId: string, signal: AbortSignal) {
    if (![project, importId, guideId].every(validId)) throw new Error('Invalid guide scope');
    const token = await this.token();
    if (signal.aborted) throw new DOMException('Aborted', 'AbortError');
    const response = await fetch(
      `/api/projects/${project}/atlas-imports/${importId}/guide/${guideId}/markdown`,
      {
        signal,
        cache: 'no-store',
        credentials: 'omit',
        redirect: 'error',
        headers: { Authorization: 'Bearer ' + token },
      },
    );
    if (response.status !== 200) throw new ProductError(response.status, null);
    if (response.headers.get('content-type')?.split(';')[0].toLowerCase() !== 'text/markdown')
      throw new Error('Unexpected guide media type');
    return response.blob();
  }
  async sourceArchive(project: string, runId: string, signal: AbortSignal): Promise<Blob> {
    if (!validId(project) || !validId(runId)) throw new Error('Invalid source archive scope');
    const token = await this.token();
    if (signal.aborted) throw new DOMException('Aborted', 'AbortError');
    const response = await fetch(
      '/api/projects/' + project + '/engineering-runs/' + runId + '/zip',
      {
        signal,
        cache: 'no-store',
        credentials: 'omit',
        redirect: 'error',
        headers: { Authorization: 'Bearer ' + token },
      },
    );
    if (response.status !== 200) throw new ProductError(response.status, null);
    if (response.headers.get('content-type')?.split(';')[0].toLowerCase() !== 'application/zip')
      throw new Error('Unexpected archive media type');
    const blob = await response.blob();
    if (blob.size < 22 || blob.size > 1_000_000)
      throw new Error('Archive size outside source bounds');
    return blob;
  }
}

export function requestId(): string {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) =>
    b.toString(16).padStart(2, '0'),
  ).join('');
}
