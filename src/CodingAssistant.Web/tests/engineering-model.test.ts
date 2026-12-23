import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  runView,
  boundRun,
  resumable,
  messagePage,
  matchingAssignment,
  sourcePath,
  deliveryView,
  sameSource,
  delegationReview,
  policyView,
  policyCurrent,
  runDiagnosis,
} from '../src/product/engineeringModel.ts';
import { reviewView, currentReview } from '../src/product/qualityModel.ts';
const project = 'a'.repeat(32),
  rid = 'b'.repeat(32),
  hash = 'c'.repeat(64),
  lineage = 'd'.repeat(64),
  time = '2026-12-12T00:00:00Z';
const file = {
  path: 'index.html',
  purpose: 'Saved HTML',
  content: '<script>bad()</script>\n',
  sha256: hash,
  lastWorkItemId: 'one',
  updatedUtc: time,
};
const task = (id: string, ordinal: number, state: string) => ({
  id,
  ordinal,
  title: id,
  state,
  summary: state === 'Completed' ? 'Saved' : null,
  startedUtc: time,
  completedUtc: state === 'Completed' ? time : null,
});
const plan = {
  projectId: project,
  revision: 1,
  specificationVersion: 1,
  specificationSha256: hash,
  architectureSha256: hash,
  model: 'fixture:7b',
  outline: { summary: 'Plan', tasks: [], testStrategy: [], risks: [] },
  planSha256: hash,
  status: 'Approved',
  effectiveStatus: 'Approved',
  createdUtc: time,
  approvedUtc: time,
  current: true,
};
const raw = {
  run: {
    id: rid,
    projectId: project,
    planRevision: 1,
    planSha256: hash,
    specificationVersion: 1,
    specificationSha256: hash,
    architectureSha256: hash,
    model: 'fixture:7b',
    state: 'Interrupted',
    phase: 'Interrupted',
    errorCode: null,
    createdUtc: time,
    updatedUtc: time,
  },
  tasks: [task('one', 0, 'Completed'), task('two', 1, 'Interrupted')],
  events: [],
  files: [file],
};
test('source-only run readback validates project, file identity, task order and resumable prefix', () => {
  const run = runView(raw, project);
  assert.equal(boundRun(run, plan), true);
  assert.equal(resumable(run, plan), true);
  assert.equal(resumable({ ...run, run: { ...run.run, phase: 'RepairInterrupted' } }, plan), false);
  assert.equal(boundRun(run, { ...plan, revision: 2 }), false);
  assert.throws(() => runView(raw, '0'.repeat(32)));
  assert.throws(() => runView({ ...raw, tasks: [...raw.tasks].reverse() }, project));
  assert.throws(() => runView({ ...raw, files: [{ ...file, path: '../file.html' }] }, project));
  assert.throws(() => sourcePath('node_modules/app.js'));
});
test('stopped engineering runs receive bounded human-readable diagnoses without exposing model output', () => {
  const rejected = runView(
    { ...raw, run: { ...raw.run, state: 'Failed', errorCode: 'MODEL_OUTPUT_REJECTED' } },
    project,
  );
  const diagnosis = runDiagnosis(rejected);
  assert.match(diagnosis?.title ?? '', /not usable code/);
  assert.doesNotMatch(JSON.stringify(diagnosis), /bad\(\)/);
  const aborted = runView(
    { ...raw, run: { ...raw.run, state: 'Failed', errorCode: 'MODEL_OUTPUT_ABORTED' } },
    project,
  );
  assert.match(runDiagnosis(aborted)?.title ?? '', /repeating itself/);
  const scope = runView(
    {
      ...raw,
      run: { ...raw.run, state: 'Failed', errorCode: 'MODEL_OUTPUT_REJECTED' },
      events: [{ sequence: 1, kind: 'TaskRejected', detail: 'WORK_SCOPE', createdUtc: time }],
    },
    project,
  );
  assert.match(runDiagnosis(scope)?.title ?? '', /outside the approved task/);
  assert.match(
    runDiagnosis(
      runView(
        { ...raw, run: { ...raw.run, state: 'Interrupted', errorCode: 'REQUEST_CANCELLED' } },
        project,
      ),
    )?.title ?? '',
    /stopped/,
  );
  assert.equal(
    runDiagnosis(runView({ ...raw, run: { ...raw.run, state: 'Generated' } }, project)),
    null,
  );
});
test('assignment authority is never inferred from unrelated or arbitrary agent messages', () => {
  const run = runView(raw, project);
  const msg = {
    sequence: 1,
    projectId: project,
    runId: rid,
    workItemId: 'one',
    kind: 'TaskAssignment',
    fromAgent: 'TechnicalLead',
    toAgent: 'SoftwareEngineer',
    planSha256: hash,
    sourceSha256: hash,
    createdUtc: time,
  };
  const page = messagePage({ messages: [msg] }, project, false);
  assert.equal(matchingAssignment('one', run, page)?.toAgent, 'SoftwareEngineer');
  assert.equal(matchingAssignment('two', run, page), undefined);
  assert.equal(
    matchingAssignment(
      'one',
      run,
      messagePage({ messages: [{ ...msg, runId: '0'.repeat(32) }] }, project, false),
    ),
    undefined,
  );
  assert.throws(() => messagePage({ messages: [msg, msg] }, project, false));
  assert.throws(() =>
    messagePage({ messages: [{ ...msg, authorityGranted: true }] }, project, true),
  );
});
test('delivery and independent review bindings reject false verification and wrong source', () => {
  const delivery = {
    projectId: project,
    runId: rid,
    sourceSha256: hash,
    lineageSha256: lineage,
    planSha256: hash,
    specificationSha256: hash,
    architectureSha256: hash,
    currentSource: true,
    implementationComplete: true,
    blockers: [],
    requiredVerification: [],
    plannedRisks: [],
    artifacts: [{ path: file.path, sha256: file.sha256 }],
    verification: {
      staticReviewStatus: 'INCOMPLETE',
      buildStatus: 'NOT_VERIFIED',
      functionalStatus: 'NOT_VERIFIED',
      runtimeProfileId: null,
      runtimeQualificationStatus: 'NO_QUALIFIED_PROFILE',
      mandatoryRuntimeChecks: [],
      stage: 'SOURCE_GENERATED',
    },
    executionEnabled: false,
    verified: false,
    productAccepted: false,
    deliveryAllowed: false,
    engineeringComplete: false,
  };
  const run = runView({ ...raw, run: { ...raw.run, state: 'Generated' } }, project);
  const d = deliveryView(delivery, project);
  assert.equal(sameSource(run, d), true);
  assert.equal(sameSource(run, { ...d, artifacts: [{ path: file.path, sha256: lineage }] }), false);
  assert.throws(() => deliveryView({ ...delivery, verified: true }, project));
  const review = {
    id: 'e'.repeat(32),
    projectId: project,
    runId: rid,
    planSha256: hash,
    sourceSha256: hash,
    lineageSha256: lineage,
    bindingSha256: hash,
    model: 'fixture:7b',
    modelDigest: hash,
    state: 'Reviewed',
    disposition: 'Accepted',
    errorCode: null,
    current: true,
    executionEnabled: false,
    verified: false,
    reports: [
      {
        path: file.path,
        sourceSha256: hash,
        leaseId: 'f'.repeat(32),
        responseSha256: hash,
        assessment: {
          summary: 'Static review',
          disposition: 'Accepted',
          findings: [],
          verified: false,
        },
      },
    ],
  };
  const parsed = reviewView(review, project, 'lead');
  assert.equal(currentReview(parsed, run, d), true);
  assert.equal(currentReview({ ...parsed, lineageSha256: hash }, run, d), false);
  assert.throws(() => reviewView({ ...review, verified: true }, project, 'lead'));
});
test('delegation confirmation is bound to exact policy and approved plan', () => {
  const policy = policyView(
    {
      projectId: project,
      revision: 1,
      planRevision: 1,
      planSha256: hash,
      specificationVersion: 1,
      specificationSha256: hash,
      architectureSha256: hash,
      operations: ['SendMessage'],
      policySha256: hash,
      status: 'Proposed',
      createdUtc: time,
      approvedUtc: null,
      current: true,
      effectiveStatus: 'Proposed',
    },
    project,
  );
  assert.equal(policyCurrent(policy, plan), true);
  assert.equal(policyCurrent(policy, { ...plan, revision: 2 }), false);
  assert.deepEqual(delegationReview(policy, 'APPROVE'), {
    revision: 1,
    policySha256: hash,
    confirmation: 'APPROVE ' + hash,
  });
  assert.throws(() => delegationReview({ ...policy, current: false }, 'APPROVE'));
});
