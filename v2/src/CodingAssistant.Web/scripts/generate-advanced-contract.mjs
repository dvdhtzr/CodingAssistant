// Mechanical generation from actual authenticated Host schemas; no new authorization semantics.
import {readFileSync,writeFileSync} from 'node:fs';
import {generate} from './generate-product-contract.mjs';
export const advancedOperations=[
  {
    "id": "V9StartDecision",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/decisions",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "id",
      "sessionId",
      "sessionRevision",
      "requestId",
      "assignmentSequence",
      "jobState",
      "messageSequence",
      "reviewDispatchState",
      "reviewId"
    ],
    "requestFields": [
      "requestId",
      "expectedRevision",
      "bindingSha256",
      "assignmentSequence"
    ]
  },
  {
    "id": "V9Decisions",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/decisions",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "decisions"
    ]
  },
  {
    "id": "V9DelegatedReviews",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/reviews",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "reviews"
    ]
  },
  {
    "id": "V9DispatchReview",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/decisions/{decisionId}/review",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId",
      "decisionId"
    ],
    "query": [],
    "responseFields": [
      "reviewId",
      "decisionId",
      "messageSequence",
      "reviewer",
      "reviewState",
      "jobState"
    ]
  },
  {
    "id": "V9PreviewRepairGrant",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/repair-grants/preview",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "binding",
      "bindingSha256"
    ],
    "requestFields": [
      "grantId",
      "paths"
    ]
  },
  {
    "id": "V9ApproveRepairGrant",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/repair-grants",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "binding",
      "bindingSha256",
      "revision",
      "consumedJobId",
      "revokedUtc",
      "canAdmit"
    ],
    "requestFields": [
      "grantId",
      "paths",
      "bindingSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9RepairGrants",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/repair-grants",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "grants"
    ]
  },
  {
    "id": "V9RevokeRepairGrant",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/repair-grants/{grantId}/revoke",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId",
      "grantId"
    ],
    "query": [],
    "responseFields": [
      "binding",
      "bindingSha256",
      "revision",
      "revokedUtc",
      "canAdmit"
    ],
    "requestFields": [
      "expectedRevision",
      "bindingSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9AdmitDelegatedRepair",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/repairs",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "parentRunId",
      "proposalId",
      "paths",
      "bindingSha256",
      "jobState",
      "runStatus",
      "current"
    ],
    "requestFields": [
      "grantId",
      "grantSha256",
      "decisionId",
      "proposalId",
      "proposalSha256",
      "triageSha256",
      "triageRevision",
      "paths",
      "lineage"
    ]
  },
  {
    "id": "V9StartDelegatedTriage",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/triage",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "id",
      "requestId",
      "proposalId",
      "path",
      "findingIndex",
      "jobState",
      "decision"
    ],
    "requestFields": [
      "requestId",
      "expectedRevision",
      "bindingSha256",
      "proposalId",
      "proposalSha256",
      "triageSha256",
      "triageRevision",
      "path",
      "findingIndex"
    ]
  },
  {
    "id": "V9DelegatedTriage",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/triage",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "classifications"
    ]
  },
  {
    "id": "V9AdaptiveRemediation",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/adaptive-work-plan",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [
      "proposalId"
    ],
    "responseFields": [
      "plan",
      "bindingSha256"
    ]
  },
  {
    "id": "V9PreviewLineage",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/lineage-repair/preview",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "approval",
      "approvalSha256"
    ],
    "requestFields": [
      "authorizationId",
      "proposalId",
      "proposalSha256",
      "triageSha256",
      "triageRevision",
      "paths",
      "maxAdmissions",
      "approvalSha256",
      "confirmation",
      "allowInScopeAdditionalConcerns"
    ]
  },
  {
    "id": "V9LineageIds",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/lineage-repair",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "authorizationIds"
    ]
  },
  {
    "id": "V9ApproveLineage",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/lineage-repair",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "approval",
      "approvalSha256",
      "revision",
      "admissions",
      "convergence",
      "current",
      "refusal",
      "childReviews",
      "childInvestigation",
      "continuation"
    ],
    "requestFields": [
      "authorizationId",
      "proposalId",
      "proposalSha256",
      "triageSha256",
      "triageRevision",
      "paths",
      "maxAdmissions",
      "approvalSha256",
      "confirmation",
      "allowInScopeAdditionalConcerns"
    ]
  },
  {
    "id": "V9AdmitLineage",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/{sessionId}/lineage-repair/admit",
    "status": "200",
    "pathParams": [
      "projectId",
      "sessionId"
    ],
    "query": [],
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "parentRunId",
      "proposalId",
      "paths",
      "bindingSha256",
      "jobState",
      "runStatus",
      "current"
    ],
    "requestFields": [
      "grantId",
      "grantSha256",
      "decisionId",
      "proposalId",
      "proposalSha256",
      "triageSha256",
      "triageRevision",
      "paths",
      "lineage"
    ]
  },
  {
    "id": "V9LineageAuthorization",
    "method": "get",
    "path": "/api/projects/{projectId}/collaboration/lineage-repair/{authorizationId}",
    "status": "200",
    "pathParams": [
      "projectId",
      "authorizationId"
    ],
    "query": [],
    "responseFields": [
      "approval",
      "approvalSha256",
      "revision",
      "admissions",
      "convergence",
      "current",
      "refusal",
      "childReviews",
      "childInvestigation",
      "continuation"
    ]
  },
  {
    "id": "V9RevokeLineage",
    "method": "post",
    "path": "/api/projects/{projectId}/collaboration/lineage-repair/{authorizationId}/revoke",
    "status": "200",
    "pathParams": [
      "projectId",
      "authorizationId"
    ],
    "query": [],
    "responseFields": [
      "approval",
      "approvalSha256",
      "revision",
      "admissions",
      "convergence",
      "current",
      "refusal",
      "childReviews",
      "childInvestigation",
      "continuation"
    ],
    "requestFields": [
      "expectedRevision",
      "bindingSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9AtlasImports",
    "method": "get",
    "path": "/api/projects/{projectId}/atlas-imports",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "id",
      "projectId",
      "repositoryUrl",
      "commitSha",
      "sourceRevision",
      "coverage",
      "indexedFiles",
      "excludedFiles",
      "createdUtc"
    ],
    "array": true
  },
  {
    "id": "V9ImportAtlas",
    "method": "post",
    "path": "/api/projects/{projectId}/atlas-imports",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "id",
      "projectId",
      "repositoryUrl",
      "commitSha",
      "sourceRevision",
      "coverage",
      "indexedFiles",
      "excludedFiles",
      "createdUtc"
    ],
    "requestFields": [
      "repositoryUrl",
      "commitSha"
    ]
  },
  {
    "id": "V9ImportedAtlasDrift",
    "method": "get",
    "path": "/api/projects/{projectId}/atlas-imports/drift",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [
      "from",
      "to"
    ],
    "responseFields": [
      "repositoryUrl",
      "fromImportId",
      "toImportId",
      "fromCommitSha",
      "toCommitSha",
      "fromRevision",
      "toRevision",
      "changes"
    ]
  },
  {
    "id": "V9AtlasImport",
    "method": "get",
    "path": "/api/projects/{projectId}/atlas-imports/{importId}",
    "status": "200",
    "pathParams": [
      "projectId",
      "importId"
    ],
    "query": [],
    "responseFields": [
      "graph"
    ]
  },
  {
    "id": "V9AtlasImportFile",
    "method": "get",
    "path": "/api/projects/{projectId}/atlas-imports/{importId}/file",
    "status": "200",
    "pathParams": [
      "projectId",
      "importId"
    ],
    "query": [
      "path"
    ],
    "responseFields": [
      "path",
      "sha256",
      "content"
    ]
  },
  {
    "id": "V9AtlasImportPath",
    "method": "get",
    "path": "/api/projects/{projectId}/atlas-imports/{importId}/path",
    "status": "200",
    "pathParams": [
      "projectId",
      "importId"
    ],
    "query": [
      "from",
      "to",
      "maxHops"
    ],
    "responseFields": [
      "fromId",
      "toId",
      "found",
      "nodeIds",
      "edges",
      "truncated"
    ]
  }
];
export const optionalOperations=[
  {"id":"V9KnowledgeCurationEvidence","method":"get","path":"/api/projects/{projectId}/knowledge/curation/evidence","status":"200","pathParams":["projectId"],"query":["sequence"],"responseFields":["sequence","eventSha256","kind","actor","sourceSha256","referenceType","referenceId","createdUtc"]},
  {
    "id": "V9KnowledgeSources",
    "method": "get",
    "path": "/api/projects/{projectId}/knowledge/sources",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "sourceId",
      "version",
      "title",
      "sourceSha256",
      "approvalSha256",
      "model",
      "modelDigest",
      "authorized",
      "indexState",
      "indexSha256",
      "provenanceJson"
    ],
    "array": true
  },
  {
    "id": "V9KnowledgeSourcePreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/sources/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "preview",
      "modelDigest"
    ],
    "requestFields": [
      "sourceId",
      "expectedVersion",
      "previousApprovalSha256",
      "title",
      "text",
      "model",
      "modelDigest",
      "confirmation",
      "provenance"
    ]
  },
  {
    "id": "V9KnowledgeApproveSource",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/sources/approve",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "sourceId",
      "version",
      "title",
      "sourceSha256",
      "approvalSha256",
      "model",
      "modelDigest",
      "authorized",
      "indexState",
      "indexSha256",
      "provenanceJson"
    ],
    "requestFields": [
      "sourceId",
      "expectedVersion",
      "previousApprovalSha256",
      "title",
      "text",
      "model",
      "modelDigest",
      "confirmation",
      "provenance"
    ]
  },
  {
    "id": "V9KnowledgeRevokePreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/sources/revoke-preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "confirmation"
    ],
    "requestFields": [
      "sourceId",
      "version",
      "approvalSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgeRevokeSource",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/sources/revoke",
    "status": "204",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "sourceId",
      "version",
      "approvalSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgeIndexPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/index/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "confirmation"
    ],
    "requestFields": [
      "sourceId",
      "version",
      "approvalSha256",
      "requestId",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgeIndex",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/index",
    "status": "204",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "sourceId",
      "version",
      "approvalSha256",
      "requestId",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgeSearchPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/search/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "confirmation",
      "querySha256",
      "model",
      "modelDigest"
    ],
    "requestFields": [
      "query",
      "sources",
      "confirmation",
      "limit"
    ]
  },
  {
    "id": "V9KnowledgeSearch",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/search",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "querySha256",
      "model",
      "modelDigest",
      "queryLeaseId",
      "citations"
    ],
    "requestFields": [
      "query",
      "sources",
      "confirmation",
      "limit"
    ]
  },
  {
    "id": "V9KnowledgeArchitecturePreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/architecture/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "confirmation",
      "architectModel",
      "architectModelDigest",
      "search"
    ],
    "requestFields": [
      "specificationVersion",
      "specificationSha256",
      "topic",
      "expectedRevision",
      "query",
      "sources",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgeRecommend",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/architecture/recommend",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "topic",
      "revision",
      "proposalSha256",
      "status",
      "options"
    ],
    "requestFields": [
      "specificationVersion",
      "specificationSha256",
      "topic",
      "expectedRevision",
      "query",
      "sources",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgeUsage",
    "method": "get",
    "path": "/api/projects/{projectId}/knowledge/architecture/usage/{proposalSha256}",
    "status": "200",
    "pathParams": [
      "projectId",
      "proposalSha256"
    ],
    "query": [],
    "responseFields": [
      "sequence",
      "kind",
      "actor",
      "referenceId",
      "sourceSha256"
    ],
    "array": true
  },
  {
    "id": "V9KnowledgeRequirementsPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/requirements/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "scope",
      "search"
    ],
    "requestFields": [
      "expectedSequence",
      "model",
      "query",
      "sources",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgeDraft",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/requirements/draft",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "projectId",
      "lastSequence",
      "specification"
    ],
    "requestFields": [
      "expectedSequence",
      "model",
      "query",
      "sources",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgePlanPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/plan/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "scope",
      "search"
    ],
    "requestFields": [
      "specificationVersion",
      "specificationSha256",
      "architectureSha256",
      "expectedRevision",
      "query",
      "sources",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgePlan",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/plan/generate",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "revision",
      "planSha256",
      "outline",
      "status"
    ],
    "requestFields": [
      "specificationVersion",
      "specificationSha256",
      "architectureSha256",
      "expectedRevision",
      "query",
      "sources",
      "confirmation"
    ]
  },
  {
    "id": "V9KnowledgeEngineeringPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/engineering/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "grant",
      "confirmation"
    ],
    "requestFields": [
      "planRevision",
      "planSha256",
      "knowledge"
    ]
  },
  {
    "id": "V9KnowledgeEngineeringStart",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/engineering/start",
    "status": "202",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "run",
      "tasks",
      "events",
      "files"
    ],
    "requestFields": [
      "planRevision",
      "planSha256",
      "knowledge"
    ]
  },
  {
    "id": "V9KnowledgeLeadPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/lead-review/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "grant",
      "confirmation"
    ],
    "requestFields": [
      "runId",
      "sourceSha256",
      "knowledge"
    ]
  },
  {
    "id": "V9KnowledgeLeadStart",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/lead-review/start",
    "status": "202",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "sourceSha256",
      "reports"
    ],
    "requestFields": [
      "runId",
      "sourceSha256",
      "knowledge"
    ]
  },
  {
    "id": "V9KnowledgeQaPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/qa-review/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "grant",
      "confirmation"
    ],
    "requestFields": [
      "runId",
      "sourceSha256",
      "knowledge"
    ]
  },
  {
    "id": "V9KnowledgeQaStart",
    "method": "post",
    "path": "/api/projects/{projectId}/knowledge/qa-review/start",
    "status": "202",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "id",
      "projectId",
      "runId",
      "sourceSha256",
      "reports",
      "criteria"
    ],
    "requestFields": [
      "runId",
      "sourceSha256",
      "knowledge"
    ]
  },
  {
    "id": "V9McpGrants",
    "method": "get",
    "path": "/api/projects/{projectId}/mcp-fixture/grants",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "grantId",
      "endpoint",
      "role",
      "purpose",
      "model",
      "modelDigest",
      "approvalSha256",
      "schemaSha256",
      "tool",
      "state",
      "revokedUtc",
      "invocationId",
      "invocationSha256",
      "selectionLeaseId",
      "selectionSha256",
      "argumentSha256",
      "resultSha256",
      "continuationLeaseId",
      "continuationSha256"
    ],
    "array": true
  },
  {
    "id": "V9McpGrantPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/mcp-fixture/grants/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "grantId",
      "endpoint",
      "role",
      "purpose",
      "model",
      "modelDigest",
      "approvalSha256",
      "schemaSha256",
      "tool",
      "confirmation"
    ],
    "requestFields": [
      "grantId",
      "confirmation"
    ]
  },
  {
    "id": "V9McpApprove",
    "method": "post",
    "path": "/api/projects/{projectId}/mcp-fixture/grants/approve",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "grantId",
      "endpoint",
      "role",
      "purpose",
      "model",
      "modelDigest",
      "approvalSha256",
      "schemaSha256",
      "tool",
      "state",
      "revokedUtc",
      "invocationId",
      "invocationSha256",
      "selectionLeaseId",
      "selectionSha256",
      "argumentSha256",
      "resultSha256",
      "continuationLeaseId",
      "continuationSha256"
    ],
    "requestFields": [
      "grantId",
      "confirmation"
    ]
  },
  {
    "id": "V9McpRevokePreview",
    "method": "post",
    "path": "/api/projects/{projectId}/mcp-fixture/grants/revoke-preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "confirmation"
    ],
    "requestFields": [
      "grantId",
      "approvalSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9McpRevoke",
    "method": "post",
    "path": "/api/projects/{projectId}/mcp-fixture/grants/revoke",
    "status": "204",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "requestFields": [
      "grantId",
      "approvalSha256",
      "confirmation"
    ]
  },
  {
    "id": "V9McpInvocationPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/mcp-fixture/invocations/preview",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "grantId",
      "invocationId",
      "approvalSha256",
      "invocationSha256",
      "question",
      "confirmation"
    ],
    "requestFields": [
      "grantId",
      "approvalSha256",
      "invocationId",
      "confirmation"
    ]
  },
  {
    "id": "V9McpInvoke",
    "method": "post",
    "path": "/api/projects/{projectId}/mcp-fixture/invocations/run",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [],
    "responseFields": [
      "grantId",
      "invocationId",
      "fact",
      "resultSha256",
      "selectionLeaseId",
      "continuationLeaseId",
      "executionEnabled"
    ],
    "requestFields": [
      "grantId",
      "approvalSha256",
      "invocationId",
      "confirmation"
    ]
  },
  {
    "id": "V9ObservationHistory",
    "method": "get",
    "path": "/api/projects/{projectId}/observatory/invocations",
    "status": "200",
    "pathParams": [
      "projectId"
    ],
    "query": [
      "prefix",
      "watermark",
      "before",
      "limit"
    ],
    "responseFields": [
      "watermark",
      "invocations",
      "nextBefore"
    ]
  },
  {
    "id": "V9ObservationDetail",
    "method": "get",
    "path": "/api/projects/{projectId}/observatory/invocations/{invocationId}",
    "status": "200",
    "pathParams": [
      "projectId",
      "invocationId"
    ],
    "query": [
      "watermark",
      "after",
      "limit"
    ],
    "responseFields": [
      "events",
      "watermark",
      "nextAfter"
    ]
  },
  {
    "id": "V9ObservationArtifact",
    "method": "get",
    "path": "/api/projects/{projectId}/observatory/artifacts/{invocationId}/{leaseId}",
    "status": "200",
    "pathParams": [
      "projectId",
      "invocationId",
      "leaseId"
    ],
    "query": [],
    "responseFields": [
      "projectId",
      "invocationId",
      "leaseId",
      "model",
      "responseSha256",
      "artifactSha256",
      "handoffs"
    ]
  },
  {
    "id": "V9ObservationSourceWrite",
    "method": "get",
    "path": "/api/projects/{projectId}/observatory/source-writes/{leaseId}",
    "status": "200",
    "pathParams": [
      "projectId",
      "leaseId"
    ],
    "query": [],
    "responseFields": [
      "sequence",
      "runId",
      "workItemId",
      "leaseId",
      "planSha256",
      "beforeSourceSha256",
      "afterSourceSha256",
      "changesSha256",
      "modelDigest",
      "responseSha256"
    ]
  },
  {
    "id": "V9ObservationOrdinaryRecheck",
    "method": "get",
    "path": "/api/projects/{projectId}/observatory/ordinary-rechecks/{jobId}/{leaseId}",
    "status": "200",
    "pathParams": [
      "projectId",
      "jobId",
      "leaseId"
    ],
    "query": [],
    "responseFields": [
      "jobId",
      "repairJobId",
      "leaseId",
      "role",
      "model",
      "referenceSha256",
      "modelDigest",
      "responseSha256",
      "sourceSha256",
      "lineageSha256",
      "verdictsSha256",
      "jobState",
      "findings"
    ]
  },
  {
    "id": "V9ObservationLineageRecheck",
    "method": "get",
    "path": "/api/projects/{projectId}/observatory/lineage-rechecks/{jobId}/{leaseId}",
    "status": "200",
    "pathParams": [
      "projectId",
      "jobId",
      "leaseId"
    ],
    "query": [],
    "responseFields": [
      "jobId",
      "repairJobId",
      "leaseId",
      "role",
      "model",
      "referenceSha256",
      "modelDigest",
      "responseSha256",
      "bindingSha256",
      "verdictsSha256",
      "parentRunId",
      "childRunId",
      "childSourceSha256",
      "childLineageSha256",
      "verdict",
      "jobState"
    ]
  }
];
export function generateAdvancedPair(core,optional){
  const advanced=generate(core,advancedOperations);
  if(generate(optional,advancedOperations)!==advanced)throw Error('Advanced core contract differs by feature flags');
  for(const op of optionalOperations){
    if(core.paths[op.path]?.[op.method])throw Error('Opt-in route available in core Host: '+op.path);
  }
  return {advanced,capabilities:generate(optional,optionalOperations)};
}
const [,,corePath,optionalPath,advancedPath,capabilitiesPath]=process.argv;
if(!corePath||!optionalPath||!advancedPath||!capabilitiesPath)throw Error('Usage: node generate-advanced-contract.mjs CORE OPTIONAL ADVANCED CAPABILITIES');
const read=p=>JSON.parse(readFileSync(p,'utf8').replace(/^\uFEFF/,''));
const {advanced,capabilities}=generateAdvancedPair(read(corePath),read(optionalPath));
writeFileSync(advancedPath,advanced,{encoding:'utf8',flag:'wx'});
writeFileSync(capabilitiesPath,capabilities,{encoding:'utf8',flag:'wx'});
console.log('Generated '+advancedOperations.length+' advanced and '+optionalOperations.length+' opt-in product operations.');
