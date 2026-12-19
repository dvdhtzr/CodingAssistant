// Actual Host schema for V9.4/5 core engineering, quality and existing scoped operations.
import { readFileSync, writeFileSync } from 'node:fs';
import { generate } from './generate-product-contract.mjs';
export const engineeringOperations = [
  {
    "id": "V9StartEngineering",
    "method": "post",
    "path": "/api/projects/{projectId}/engineering-runs",
    "status": "202",
    "responseFields": [
      "run",
      "tasks",
      "events",
      "files"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "planRevision",
      "planSha256",
      "resumeRunId"
    ]
  },
  {
    "id": "V9DeliveryEvidence",
    "method": "get",
    "path": "/api/projects/{projectId}/delivery-evidence",
    "status": "200",
    "responseFields": [
      "projectId",
      "runId",
      "sourceSha256",
      "lineageSha256",
      "planSha256",
      "currentSource",
      "implementationComplete",
      "blockers",
      "work",
      "verification",
      "artifacts",
      "executionEnabled",
      "verified",
      "productAccepted",
      "deliveryAllowed"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9LatestEngineering",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/latest",
    "status": "200",
    "responseFields": [
      "snapshot"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9EngineeringRun",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}",
    "status": "200",
    "responseFields": [
      "run",
      "tasks",
      "events",
      "files"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": []
  },
  {
    "id": "V9CancelEngineering",
    "method": "post",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/cancel",
    "status": "200",
    "responseFields": [
      "run",
      "tasks",
      "events",
      "files"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": []
  },
  {
    "id": "V9EngineeringMessages",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-messages",
    "status": "200",
    "responseFields": [
      "messages"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [
      "after"
    ]
  },
  {
    "id": "V9SourceReadiness",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/source-readiness",
    "status": "200",
    "responseFields": [
      "runId",
      "sourceState",
      "sourceSha256",
      "status",
      "verificationStatus",
      "executionAvailable",
      "findings"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": []
  },
  {
    "id": "V9StaticPreflight",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/static-web-preflight",
    "status": "200",
    "responseFields": [
      "runId",
      "sourceSha256",
      "status",
      "verificationStatus",
      "findings"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": []
  },
  {
    "id": "V9VerificationScope",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/verification-scope",
    "status": "200",
    "responseFields": [
      "engineeringRunId",
      "sourceFingerprint",
      "scopeSha256",
      "lineageSha256",
      "status",
      "executionEnabled",
      "blockers",
      "files"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": []
  },
  {
    "id": "V9SmokeEvidence",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/source-smoke-evidence",
    "status": "200",
    "responseFields": [
      "id",
      "runId",
      "sourceSha256",
      "state",
      "current",
      "verified"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": [],
    "array": true
  },
  {
    "id": "V9Atlas",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/atlas",
    "status": "200",
    "responseFields": [
      "runId",
      "sourceRevision",
      "coverage",
      "nodes",
      "edges",
      "diagnostics"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": []
  },
  {
    "id": "V9RepairProgress",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/repair-progress",
    "status": "200",
    "responseFields": [
      "projectId",
      "runId",
      "sourceSha256",
      "currentSource",
      "attempts",
      "convergence"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": []
  },
  {
    "id": "V9AtlasEvidence",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/atlas/evidence",
    "status": "200",
    "responseFields": [
      "runId",
      "sourceSha256",
      "lineageSha256",
      "currentSource",
      "graph",
      "issues",
      "repairProgress",
      "verified",
      "executionEnabled"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": []
  },
  {
    "id": "V9AtlasEvents",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/atlas-events",
    "status": "200",
    "responseFields": [
      "runId",
      "lastSequence",
      "events"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": [
      "after"
    ]
  },
  {
    "id": "V9AtlasReplay",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/atlas/replay",
    "status": "200",
    "responseFields": [
      "runId",
      "frames"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": []
  },
  {
    "id": "V9AtlasFrame",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/atlas/replay/{sequence}",
    "status": "200",
    "responseFields": [
      "sequence",
      "workItemId",
      "sourceRevision",
      "graph"
    ],
    "pathParams": [
      "projectId",
      "runId",
      "sequence"
    ],
    "query": []
  },
  {
    "id": "V9AtlasPath",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/atlas/path",
    "status": "200",
    "responseFields": [
      "fromId",
      "toId",
      "found",
      "nodeIds",
      "edges",
      "truncated"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": [
      "from",
      "to",
      "maxHops"
    ]
  },
  {
    "id": "V9AtlasDrift",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-runs/{runId}/atlas/drift",
    "status": "200",
    "responseFields": [
      "runId",
      "fromSequence",
      "toSequence",
      "fromRevision",
      "toRevision",
      "changes"
    ],
    "pathParams": [
      "projectId",
      "runId"
    ],
    "query": [
      "from",
      "to"
    ]
  },
  {
    "id": "V9StartLeadReview",
    "method": "post",
    "path": "/api/projects/{projectId}/lead-reviews",
    "status": "202",
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "model",
      "sourceSha256",
      "lineageSha256",
      "bindingSha256",
      "state",
      "current",
      "disposition",
      "reports"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "runId",
      "sourceSha256"
    ]
  },
  {
    "id": "V9LatestLeadReview",
    "method": "get",
    "path": "/api/projects/{projectId}/lead-reviews/latest",
    "status": "200",
    "responseFields": [
      "snapshot"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9LeadReview",
    "method": "get",
    "path": "/api/projects/{projectId}/lead-reviews/{reviewId}",
    "status": "200",
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "model",
      "sourceSha256",
      "lineageSha256",
      "bindingSha256",
      "state",
      "current",
      "disposition",
      "reports"
    ],
    "pathParams": [
      "projectId",
      "reviewId"
    ],
    "query": []
  },
  {
    "id": "V9CancelLeadReview",
    "method": "post",
    "path": "/api/projects/{projectId}/lead-reviews/{reviewId}/cancel",
    "status": "200",
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "model",
      "sourceSha256",
      "lineageSha256",
      "bindingSha256",
      "state",
      "current",
      "disposition",
      "reports"
    ],
    "pathParams": [
      "projectId",
      "reviewId"
    ],
    "query": []
  },
  {
    "id": "V9StartQaReview",
    "method": "post",
    "path": "/api/projects/{projectId}/qa-reviews",
    "status": "202",
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "model",
      "sourceSha256",
      "lineageSha256",
      "bindingSha256",
      "state",
      "current",
      "disposition",
      "reports"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "runId",
      "sourceSha256"
    ]
  },
  {
    "id": "V9LatestQaReview",
    "method": "get",
    "path": "/api/projects/{projectId}/qa-reviews/latest",
    "status": "200",
    "responseFields": [
      "snapshot"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9QaReview",
    "method": "get",
    "path": "/api/projects/{projectId}/qa-reviews/{reviewId}",
    "status": "200",
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "model",
      "sourceSha256",
      "lineageSha256",
      "bindingSha256",
      "state",
      "current",
      "disposition",
      "reports"
    ],
    "pathParams": [
      "projectId",
      "reviewId"
    ],
    "query": []
  },
  {
    "id": "V9CancelQaReview",
    "method": "post",
    "path": "/api/projects/{projectId}/qa-reviews/{reviewId}/cancel",
    "status": "200",
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "model",
      "sourceSha256",
      "lineageSha256",
      "bindingSha256",
      "state",
      "current",
      "disposition",
      "reports"
    ],
    "pathParams": [
      "projectId",
      "reviewId"
    ],
    "query": []
  },
  {
    "id": "V9AdaptiveWorkPlan",
    "method": "get",
    "path": "/api/projects/{projectId}/adaptive-work-plan",
    "status": "200",
    "responseFields": [
      "projectId",
      "planSha256",
      "runId",
      "sourceSha256",
      "operationalGraph",
      "session",
      "remediationPlans"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9WorkPlan",
    "method": "get",
    "path": "/api/projects/{projectId}/work-plan",
    "status": "200",
    "responseFields": [
      "revision",
      "planSha256",
      "sourceSha256",
      "packages"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9ProposeWorkPlan",
    "method": "post",
    "path": "/api/projects/{projectId}/work-plan/proposals",
    "status": "200",
    "responseFields": [
      "revision",
      "planSha256",
      "sourceSha256",
      "packages"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "policyRevision",
      "policySha256",
      "expectedSourceSha256",
      "expectedPlanSha256"
    ]
  },
  {
    "id": "V9Delegation",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-delegation",
    "status": "200",
    "responseFields": [
      "policy"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9TeamAuthorization",
    "method": "get",
    "path": "/api/projects/{projectId}/upfront-team-authorization",
    "status": "200",
    "responseFields": [
      "authorization"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9DelegationHistory",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-delegation/history",
    "status": "200",
    "responseFields": [
      "history"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9ProposeDelegation",
    "method": "post",
    "path": "/api/projects/{projectId}/engineering-delegation/propose",
    "status": "200",
    "responseFields": [
      "projectId",
      "revision",
      "planSha256",
      "operations",
      "policySha256",
      "status",
      "current",
      "effectiveStatus"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "expectedRevision",
      "planSha256",
      "operations"
    ]
  },
  {
    "id": "V9ApproveDelegation",
    "method": "post",
    "path": "/api/projects/{projectId}/engineering-delegation/approve",
    "status": "200",
    "responseFields": [
      "projectId",
      "revision",
      "planSha256",
      "operations",
      "policySha256",
      "status",
      "current",
      "effectiveStatus"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "revision",
      "policySha256",
      "confirmation"
    ]
  },
  {
    "id": "V9RevokeDelegation",
    "method": "post",
    "path": "/api/projects/{projectId}/engineering-delegation/revoke",
    "status": "200",
    "responseFields": [
      "projectId",
      "revision",
      "planSha256",
      "operations",
      "policySha256",
      "status",
      "current",
      "effectiveStatus"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "revision",
      "policySha256",
      "confirmation"
    ]
  },
  {
    "id": "V9CollaborationPreview",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/preview",
    "status": "200",
    "responseFields": [
      "binding",
      "bindingSha256"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [
      "runId"
    ]
  },
  {
    "id": "V9StartCollaboration",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration",
    "status": "200",
    "responseFields": [
      "id",
      "revision",
      "state",
      "binding",
      "bindingSha256",
      "current",
      "createdUtc",
      "updatedUtc"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "requestId",
      "runId",
      "bindingSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9LatestCollaboration",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/latest",
    "status": "200",
    "responseFields": [
      "session"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9Collaboration",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}",
    "status": "200",
    "responseFields": [
      "id",
      "revision",
      "state",
      "binding",
      "bindingSha256",
      "current",
      "createdUtc",
      "updatedUtc"
    ],
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": []
  },
  {
    "id": "V9CancelCollaboration",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/cancel",
    "status": "200",
    "responseFields": [
      "id",
      "revision",
      "state",
      "binding",
      "bindingSha256",
      "current",
      "createdUtc",
      "updatedUtc"
    ],
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "requestFields": [
      "expectedRevision",
      "bindingSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9ResumeCollaboration",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/resume",
    "status": "200",
    "responseFields": [
      "id",
      "revision",
      "state",
      "binding",
      "bindingSha256",
      "current",
      "createdUtc",
      "updatedUtc"
    ],
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "requestFields": [
      "expectedRevision",
      "bindingSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9AgentCommunications",
    "method": "get",
    "path": "/api/projects/{projectId}/agent-communications",
    "status": "200",
    "responseFields": [
      "messages"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [
      "after",
      "role",
      "direction"
    ]
  },
  {
    "id": "V9EngineeringIssues",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-issues",
    "status": "200",
    "responseFields": [
      "projectId",
      "runId",
      "sourceSha256",
      "planSha256",
      "currentSource",
      "issues"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [
      "runId"
    ]
  },
  {
    "id": "V9VerifyIssue",
    "method": "post",
    "path": "/api/projects/{projectId}/engineering-issues/verify",
    "status": "200",
    "responseFields": [
      "id",
      "binding",
      "state",
      "current",
      "receipt",
      "errorCode"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "issueId",
      "originalRunId",
      "referencesSha256",
      "candidateRunId",
      "candidateSourceSha256",
      "candidateLineageSha256"
    ]
  },
  {
    "id": "V9IssueVerification",
    "method": "get",
    "path": "/api/projects/{projectId}/engineering-issues/verifications/{id}",
    "status": "200",
    "responseFields": [
      "id",
      "binding",
      "state",
      "current",
      "receipt",
      "errorCode"
    ],
    "pathParams": [
      "id",
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9ProposeRepair",
    "method": "post",
    "path": "/api/projects/{projectId}/repair-proposals",
    "status": "200",
    "responseFields": [
      "id",
      "snapshot",
      "proposalSha256",
      "triageSha256",
      "revision",
      "current",
      "decisions",
      "candidatePaths"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "qaReviewId",
      "leadReviewId"
    ]
  },
  {
    "id": "V9LatestRepair",
    "method": "get",
    "path": "/api/projects/{projectId}/repair-proposals/latest",
    "status": "200",
    "responseFields": [
      "snapshot"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9RepairProposal",
    "method": "get",
    "path": "/api/projects/{projectId}/repair-proposals/{proposalId}/triage",
    "status": "200",
    "responseFields": [
      "id",
      "snapshot",
      "proposalSha256",
      "triageSha256",
      "revision",
      "current",
      "decisions",
      "candidatePaths"
    ],
    "pathParams": [
      "projectId",
      "proposalId"
    ],
    "query": []
  },
  {
    "id": "V9ClassifyRepair",
    "method": "post",
    "path": "/api/projects/{projectId}/repair-proposals/{proposalId}/triage",
    "status": "200",
    "responseFields": [
      "id",
      "snapshot",
      "proposalSha256",
      "triageSha256",
      "revision",
      "current",
      "decisions",
      "candidatePaths"
    ],
    "pathParams": [
      "projectId",
      "proposalId"
    ],
    "query": [],
    "requestFields": [
      "proposalSha256",
      "expectedRevision",
      "path",
      "index",
      "classification",
      "rationale"
    ]
  },
  {
    "id": "V9StartRepairCycle",
    "method": "post",
    "path": "/api/projects/{projectId}/repair-cycles",
    "status": "200",
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "parentRunId",
      "proposalId",
      "paths",
      "parentSourceSha256",
      "sourceSha256",
      "jobState",
      "runStatus",
      "bindingSha256",
      "current"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "proposalId",
      "proposalSha256",
      "paths",
      "ownerAuthorized",
      "strategy",
      "stagedProtocol",
      "triageSha256",
      "triageRevision",
      "failedCycleId",
      "successorConfirmation"
    ]
  },
  {
    "id": "V9RepairCycles",
    "method": "get",
    "path": "/api/projects/{projectId}/repair-cycles",
    "status": "200",
    "responseFields": [
      "cycles"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9LatestRepairCycle",
    "method": "get",
    "path": "/api/projects/{projectId}/repair-cycles/latest",
    "status": "200",
    "responseFields": [
      "cycle"
    ],
    "pathParams": [
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9RepairCycle",
    "method": "get",
    "path": "/api/projects/{projectId}/repair-cycles/{cycleId}",
    "status": "200",
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "parentRunId",
      "proposalId",
      "paths",
      "parentSourceSha256",
      "sourceSha256",
      "jobState",
      "runStatus",
      "bindingSha256",
      "current"
    ],
    "pathParams": [
      "cycleId",
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9StagedSuccessorPreview",
    "method": "get",
    "path": "/api/projects/{projectId}/repair-cycles/{cycleId}/staged-successor-preview",
    "status": "200",
    "responseFields": [
      "projectId",
      "failedCycleId",
      "failedChildRunId",
      "failedBindingSha256",
      "failedEvidenceSha256",
      "parentRunId",
      "parentSourceSha256",
      "proposalId",
      "proposalSha256",
      "triageSha256",
      "triageRevision",
      "paths",
      "model",
      "modelDigest",
      "confirmation"
    ],
    "pathParams": [
      "cycleId",
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9StartRecheck",
    "method": "post",
    "path": "/api/projects/{projectId}/repair-cycles/{cycleId}/recheck",
    "status": "200",
    "responseFields": [
      "id",
      "cycleId",
      "state",
      "createdUtc",
      "findings"
    ],
    "pathParams": [
      "cycleId",
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "ownerAuthorized"
    ]
  },
  {
    "id": "V9LatestRecheck",
    "method": "get",
    "path": "/api/projects/{projectId}/repair-cycles/{cycleId}/recheck/latest",
    "status": "200",
    "responseFields": [
      "id",
      "cycleId",
      "state",
      "createdUtc",
      "findings"
    ],
    "pathParams": [
      "cycleId",
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9HistoricalRecheck",
    "method": "get",
    "path": "/api/projects/{projectId}/repair-cycles/{cycleId}/recheck/{recheckId}",
    "status": "200",
    "responseFields": [
      "id",
      "cycleId",
      "state",
      "createdUtc",
      "findings"
    ],
    "pathParams": [
      "cycleId",
      "projectId",
      "recheckId"
    ],
    "query": []
  },
  {
    "id": "V9ResumeCollaborationAfterRepair",
    "method": "post",
    "path": "/api/projects/{projectId}/repair-cycles/{cycleId}/resume-collaboration",
    "status": "200",
    "responseFields": [
      "id",
      "revision",
      "state",
      "binding",
      "bindingSha256",
      "current",
      "createdUtc",
      "updatedUtc"
    ],
    "pathParams": [
      "cycleId",
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "requestId",
      "runId",
      "bindingSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9CancelRepairCycle",
    "method": "post",
    "path": "/api/projects/{projectId}/repair-cycles/{cycleId}/cancel",
    "status": "200",
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "parentRunId",
      "proposalId",
      "paths",
      "parentSourceSha256",
      "sourceSha256",
      "jobState",
      "runStatus",
      "bindingSha256",
      "current"
    ],
    "pathParams": [
      "cycleId",
      "projectId"
    ],
    "query": []
  },
  {
    "id": "V9IssueDisposition",
    "method": "post",
    "path": "/api/projects/{projectId}/engineering-issues/{issueId}/disposition",
    "status": "200",
    "responseFields": [
      "issueId",
      "revision",
      "decision",
      "rationale",
      "ownerId",
      "referencesSha256"
    ],
    "pathParams": [
      "projectId",
      "issueId"
    ],
    "query": [],
    "requestFields": [
      "rationale",
      "expectedRevision",
      "ownerAuthorized"
    ]
  },
  {
    "id": "V9RepairRecovery",
    "method": "get",
    "path": "/api/projects/{projectId}/repair-proposals/{proposalId}/recovery",
    "status": "200",
    "responseFields": [
      "outcomes",
      "alternateStrategyUsed",
      "groundedFindingPaths",
      "cycleInFlight",
      "stopped",
      "decision",
      "latestRunId",
      "latestSourceSha256"
    ],
    "pathParams": [
      "projectId",
      "proposalId"
    ],
    "query": []
  }
];
const [,,corePath,optionalPath,outputPath] = process.argv;
if (!corePath || !optionalPath || !outputPath) throw new Error('Usage: node generate-engineering-contract.mjs CORE OPTIONAL OUTPUT');
const read = path => JSON.parse(readFileSync(path,'utf8').replace(/^\uFEFF/,''));
const types = generate(read(corePath), engineeringOperations);
if (generate(read(optionalPath),engineeringOperations) !== types) throw new Error('Engineering contract differs by feature flags');
writeFileSync(outputPath,types,{encoding:'utf8',flag:'wx'});
console.log('Generated ' + engineeringOperations.length + ' engineering and quality operations.');
