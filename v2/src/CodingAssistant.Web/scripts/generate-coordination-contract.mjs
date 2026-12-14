// Actual authenticated Host OpenAPI is the only source for the final retained EF4 contract.
import {readFileSync,writeFileSync} from 'node:fs';
import {resolve} from 'node:path';
import {pathToFileURL} from 'node:url';
import {generate} from './generate-product-contract.mjs';
export const coordinationOperations = [
  {
    "id": "EF4CoordinationStatus",
    "method": "get",
    "path": "/api/projects/{projectId}/coordination",
    "status": "200",
    "responseFields": [
      "projectId",
      "planning",
      "source",
      "executionEnabled"
    ],
    "pathParams": [
      "projectId"
    ]
  },
  {
    "id": "EF4CoordinationPreview",
    "method": "post",
    "path": "/api/projects/{projectId}/coordination/preview",
    "status": "200",
    "responseFields": [
      "projectId",
      "grantId",
      "revision",
      "phase",
      "bindingSha256",
      "state",
      "stopReason",
      "createdUtc",
      "expiresUtc",
      "baseline",
      "allowedOperations",
      "models",
      "operations",
      "mayReplay",
      "executionEnabled",
      "sourceWriteAuthorized"
    ],
    "pathParams": [
      "projectId"
    ],
    "requestFields": [
      "phase",
      "durationMinutes"
    ]
  },
  {
    "id": "EF4CoordinationApprove",
    "method": "post",
    "path": "/api/projects/{projectId}/coordination/approve",
    "status": "200",
    "responseFields": [
      "projectId",
      "grantId",
      "revision",
      "phase",
      "bindingSha256",
      "state",
      "stopReason",
      "createdUtc",
      "expiresUtc",
      "baseline",
      "allowedOperations",
      "models",
      "operations",
      "mayReplay",
      "executionEnabled",
      "sourceWriteAuthorized"
    ],
    "pathParams": [
      "projectId"
    ],
    "requestFields": [
      "phase",
      "grantId",
      "revision",
      "bindingSha256",
      "confirmation"
    ]
  },
  {
    "id": "EF4CoordinationRevoke",
    "method": "post",
    "path": "/api/projects/{projectId}/coordination/revoke",
    "status": "200",
    "responseFields": [
      "projectId",
      "grantId",
      "revision",
      "phase",
      "bindingSha256",
      "state",
      "stopReason",
      "createdUtc",
      "expiresUtc",
      "baseline",
      "allowedOperations",
      "models",
      "operations",
      "mayReplay",
      "executionEnabled",
      "sourceWriteAuthorized"
    ],
    "pathParams": [
      "projectId"
    ],
    "requestFields": [
      "phase",
      "grantId",
      "revision",
      "bindingSha256",
      "confirmation"
    ]
  },
  {
    "id": "EF4CoordinationReconcile",
    "method": "get",
    "path": "/api/projects/{projectId}/coordination/grants/{grantId}",
    "status": "200",
    "responseFields": [
      "projectId",
      "grantId",
      "revision",
      "phase",
      "bindingSha256",
      "state",
      "stopReason",
      "createdUtc",
      "expiresUtc",
      "baseline",
      "allowedOperations",
      "models",
      "operations",
      "mayReplay",
      "executionEnabled",
      "sourceWriteAuthorized"
    ],
    "pathParams": [
      "projectId",
      "grantId"
    ],
    "query": [
      "phase"
    ]
  },
  {
    "id": "EF4SourcePreview",
    "method": "post",
    "path": "/api/projects/{projectId}/coordination/source-preview",
    "status": "200",
    "responseFields": [
      "projectId",
      "grantId",
      "revision",
      "bindingSha256",
      "planRevision",
      "planSha256",
      "admissionSha256",
      "confirmation"
    ],
    "pathParams": [
      "projectId"
    ],
    "requestFields": [
      "grantId",
      "revision",
      "bindingSha256"
    ]
  },
  {
    "id": "EF4SourceConfirm",
    "method": "post",
    "path": "/api/projects/{projectId}/coordination/source-confirm",
    "status": "200",
    "responseFields": [
      "projectId",
      "grantId",
      "runId",
      "jobId",
      "created",
      "executionEnabled"
    ],
    "pathParams": [
      "projectId"
    ],
    "requestFields": [
      "grantId",
      "revision",
      "grantSha256",
      "planRevision",
      "planSha256",
      "confirmation"
    ]
  }
];
export function generateCoordinationPair(core,optional){
  const result=generate(core,coordinationOperations);
  if(generate(optional,coordinationOperations)!==result)throw Error('EF4 coordination contract differs by feature flags');
  return result;
}
if(process.argv[1]&&import.meta.url===pathToFileURL(resolve(process.argv[1])).href){
  const [,,core,optional,output]=process.argv;
  if(!core||!optional||!output)throw Error('Usage: node generate-coordination-contract.mjs CORE OPTIONAL OUTPUT');
  const read=path=>JSON.parse(readFileSync(path,'utf8').replace(/^\uFEFF/,''));
  writeFileSync(output,generateCoordinationPair(read(core),read(optional)),{encoding:'utf8',flag:'wx'});
}
