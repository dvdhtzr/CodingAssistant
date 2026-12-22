import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  workGraph,
  graphRequest,
  teamAuthorization,
} from '../src/product/advancedEngineeringModel.ts';
import {
  canonicalReferences,
  referencesDigest,
  dispositionBody,
} from '../src/product/issueModel.ts';
import { policyView } from '../src/product/engineeringModel.ts';
const project = 'a'.repeat(32),
  hash = 'c'.repeat(64),
  time = '2026-12-12T00:00:00Z';
const pkg = (id: string, deps: string[] = []) => ({
  id,
  priority: 0,
  mandatoryDependencies: deps,
  optionalDependencies: [],
  scope: null,
  completed: false,
  suspended: false,
});
const raw = {
  revision: 0,
  planSha256: hash,
  sourceSha256: hash,
  packages: [pkg('one'), pkg('two', ['one'])],
};
const plan = {
  projectId: project,
  revision: 1,
  specificationVersion: 1,
  specificationSha256: hash,
  architectureSha256: hash,
  model: 'fixture:7b',
  outline: {
    summary: 'Plan',
    tasks: [
      {
        id: 'one',
        title: 'One',
        description: 'Work',
        dependsOn: [],
        acceptanceCriteria: ['Present'],
      },
      {
        id: 'two',
        title: 'Two',
        description: 'Work',
        dependsOn: ['one'],
        acceptanceCriteria: ['Present'],
      },
    ],
    testStrategy: [],
    risks: [],
  },
  planSha256: hash,
  status: 'Approved',
  effectiveStatus: 'Approved',
  createdUtc: time,
  approvedUtc: time,
  current: true,
};
const policy = policyView(
  {
    projectId: project,
    revision: 1,
    planRevision: 1,
    planSha256: hash,
    specificationVersion: 1,
    specificationSha256: hash,
    architectureSha256: hash,
    operations: ['ScheduleWork'],
    policySha256: hash,
    status: 'Approved',
    createdUtc: time,
    approvedUtc: time,
    current: true,
    effectiveStatus: 'Approved',
  },
  project,
);
test('operational graph proposal retains mandatory dependencies and exact approved ScheduleWork binding', () => {
  const graph = workGraph(raw);
  assert.deepEqual(graphRequest(graph, policy, plan), {
    expectedPlanSha256: hash,
    expectedSourceSha256: hash,
    policyRevision: 1,
    policySha256: hash,
  });
  assert.throws(() => graphRequest(graph, { ...policy, operations: ['SendMessage'] }, plan));
  assert.throws(() => graphRequest(graph, { ...policy, current: false }, plan));
  assert.throws(() =>
    graphRequest(workGraph({ ...raw, packages: [pkg('one'), pkg('two')] }), policy, plan),
  );
  assert.throws(() => workGraph({ ...raw, packages: [pkg('one', ['two']), pkg('two', ['one'])] }));
  assert.throws(() => workGraph({ ...raw, packages: [pkg('one', ['missing'])] }));
});
test('aggregate team readback never grants combined repair or execution authority', () => {
  const authorization = {
    projectId: project,
    approvedPlanSha256: null,
    policy: null,
    session: null,
    authorizations: [],
    combinedPlanAndRepairApproval: false,
    sourceWriteAuthorized: false,
    executionEnabled: false,
    verified: false,
  };
  assert.deepEqual(teamAuthorization({ authorization }, project).authorizations, []);
  assert.throws(() =>
    teamAuthorization(
      { authorization: { ...authorization, combinedPlanAndRepairApproval: true } },
      project,
    ),
  );
  assert.throws(() =>
    teamAuthorization(
      { authorization: { ...authorization, sourceWriteAuthorized: true } },
      project,
    ),
  );
});
const ref = {
  reviewId: 'b'.repeat(32),
  path: 'index.html',
  leaseId: 'e'.repeat(32),
  findingIndex: 0,
  responseSha256: 'f'.repeat(64),
  current: true,
  latestReview: true,
};
test('issue reference digest uses exact canonical ASCII fields and ordinal ordering', async () => {
  assert.equal(
    await referencesDigest([ref]),
    '0bd47c2f8b7c09256c2467983e992f68454b146556cd8fbf1c4f8cfae799b147',
  );
  const next = { ...ref, reviewId: 'a'.repeat(32) };
  assert.equal(canonicalReferences([ref, next]), canonicalReferences([next, ref]));
  assert.throws(() => canonicalReferences([{ ...ref, path: '../file.html' }]));
  assert.throws(() => canonicalReferences([]));
});
test('only eligible static Lead findings allow explicit owner disposition', () => {
  const issue = {
    id: hash,
    state: 'Open',
    path: 'index.html',
    fileSha256: hash,
    origin: 'LeadSoftwareEngineer',
    category: 'Architecture',
    severity: 'Major',
    evidence: 'Saved source',
    requirement: 'Structure',
    recommendation: 'Refactor',
    sourceExcerpt: 'source',
    references: [ref],
    dispositions: [],
  };
  assert.deepEqual(dispositionBody(issue, 'Retain current architecture for this release'), {
    expectedRevision: 0,
    ownerAuthorized: true,
    rationale: 'Retain current architecture for this release',
  });
  assert.throws(() => dispositionBody({ ...issue, origin: 'QaEngineer' }, 'Not allowed'));
  assert.throws(() => dispositionBody({ ...issue, category: 'Correctness' }, 'Not allowed'));
  assert.throws(() => dispositionBody({ ...issue, state: 'Dispositioned' }, 'Not allowed'));
  assert.throws(() => dispositionBody(issue, ''));
});
