// V9.2/3 and team metadata. Only actual Host schema bytes are inputs.
// Keep the already accepted eight-operation core artifact independently drift-checked.
import { readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
import { generate } from './generate-product-contract.mjs';

const P = '/api/projects/{projectId}';
const fields = {
  interview: [
    'projectId',
    'model',
    'lastSequence',
    'readyForSpecification',
    'nextTurnIsFinalAnswer',
    'messages',
    'specification',
  ],
  decision: [
    'schemaVersion',
    'projectId',
    'topic',
    'revision',
    'specificationVersion',
    'specificationSha256',
    'recommendedOptionId',
    'rationale',
    'options',
    'proposalSha256',
    'status',
    'selectedOptionId',
    'proposedUtc',
    'reviewedUtc',
    'specificationCurrent',
    'effectiveStatus',
  ],
  plan: [
    'projectId',
    'revision',
    'specificationVersion',
    'specificationSha256',
    'architectureSha256',
    'model',
    'outline',
    'planSha256',
    'status',
    'createdUtc',
    'approvedUtc',
    'current',
    'effectiveStatus',
  ],
};
const get = (id, suffix, responseFields, pathParams = ['projectId'], query = []) => ({
  id,
  method: 'get',
  path: P + suffix,
  status: '200',
  responseFields,
  pathParams,
  query,
});
const post = (
  id,
  suffix,
  responseFields,
  requestFields,
  status = '200',
  pathParams = ['projectId'],
) => ({ id, method: 'post', path: P + suffix, status, responseFields, requestFields, pathParams });
const globalGet = (id, path, responseFields) => ({
  id,
  method: 'get',
  path,
  status: '200',
  responseFields,
});

export const nextOperations = [
  globalGet('V9AgentRoster', '/api/agents/roster', ['engine', 'agents']),
  globalGet('V9LocalModels', '/api/models', ['models']),
  get('V9RoleModels', '/agent-models', ['agents']),
  get('V9InferenceLeases', '/inference-leases', ['leases'], ['projectId'], ['limit']),
  get('V9Interview', '/interview', fields.interview),
  post('V9InterviewTurn', '/interview/turns', fields.interview, [
    'expectedSequence',
    'message',
    'model',
    'skill',
  ]),
  post('V9DraftSpecification', '/interview/specifications', fields.interview, [
    'expectedSequence',
    'model',
    'skill',
  ]),
  post('V9ApproveSpecification', '/interview/approval', fields.interview, ['version', 'sha256']),
  get('V9Handoffs', '/handoffs', ['handoffs']),
  globalGet('V9RuntimeProfiles', '/api/runtime-profiles', [
    'schemaVersion',
    'registryExecutionAvailable',
    'profiles',
  ]),
  get('V9ArchitectureReadiness', '/architecture-readiness', [
    'status',
    'readyForSourceGeneration',
    'architectureSha256',
    'blockingTopics',
    'approvedChoices',
  ]),
  get('V9ArchitectureDecisions', '/architecture-decisions', ['schemaVersion', 'decisions']),
  get(
    'V9ArchitectureHistory',
    '/architecture-decisions/{topic}/history',
    ['schemaVersion', 'decisions'],
    ['projectId', 'topic'],
  ),
  post(
    'V9RecommendArchitecture',
    '/architecture-decisions/recommend',
    fields.decision,
    [
      'schemaVersion',
      'specificationVersion',
      'specificationSha256',
      'topic',
      'expectedRevision',
      'skill',
    ],
    '201',
  ),
  post(
    'V9ProposeArchitecture',
    '/architecture-decisions',
    fields.decision,
    [
      'schemaVersion',
      'specificationVersion',
      'specificationSha256',
      'topic',
      'recommendedOptionId',
      'rationale',
      'options',
      'expectedRevision',
    ],
    '201',
  ),
  post(
    'V9ReviewArchitecture',
    '/architecture-decisions/{topic}/review',
    fields.decision,
    [
      'schemaVersion',
      'expectedRevision',
      'proposalSha256',
      'action',
      'selectedOptionId',
      'confirmation',
    ],
    '200',
    ['projectId', 'topic'],
  ),
  get('V9ImplementationPlan', '/implementation-plan', [
    'schemaVersion',
    'plan',
    'history',
    'architecture',
  ]),
  post(
    'V9GeneratePlan',
    '/implementation-plan/generate',
    fields.plan,
    [
      'schemaVersion',
      'specificationVersion',
      'specificationSha256',
      'architectureSha256',
      'expectedRevision',
    ],
    '201',
  ),
  post('V9ApprovePlan', '/implementation-plan/approve', fields.plan, [
    'schemaVersion',
    'expectedRevision',
    'planSha256',
    'confirmation',
  ]),
];

export function generateNextPair(core, optional) {
  const types = generate(core, nextOperations);
  if (generate(optional, nextOperations) !== types)
    throw new Error('Discovery/planning/team contract differs by feature flags');
  return types;
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  const [, , corePath, optionalPath, outputPath] = process.argv;
  if (!corePath || !optionalPath || !outputPath)
    throw new Error('Usage: node generate-next-contract.mjs CORE OPTIONAL OUTPUT');
  const read = (path) => JSON.parse(readFileSync(path, 'utf8').replace(/^\uFEFF/, ''));
  writeFileSync(outputPath, generateNextPair(read(corePath), read(optionalPath)), {
    encoding: 'utf8',
    flag: 'wx',
  });
  console.log(
    'Generated ' +
      nextOperations.length +
      ' discovery, planning and team operations from both Host schemas.',
  );
}
