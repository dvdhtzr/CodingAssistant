import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  allowed,
  coordinationStatus,
  coordinationGrant,
  coordinationDecision,
  matchingSourcePreview,
  sourcePreview,
  sourceAdmission,
} from '../src/product/coordinationGrantModel.ts';
const project = 'a'.repeat(32),
  grantId = 'b'.repeat(32),
  digest = '1'.repeat(64);
const baseline = {
  projectRevision: 1,
  objectiveSha256: digest,
  interviewSequence: 1,
  specification: { revision: 1, sha256: digest },
  technologyRevision: 1,
  architectureRevision: 1,
  technologyChoice: { revision: 1, proposalSha256: digest, selectedOptionId: 'static-site' },
  architectureChoice: { revision: 1, proposalSha256: digest, selectedOptionId: 'static-site' },
  architectureSha256: digest,
  plan: { revision: 1, sha256: digest },
  runId: null,
  technologyProposalSha256: digest,
  architectureProposalSha256: digest,
};
const grant = {
  projectId: project,
  grantId,
  revision: 1,
  phase: 'SourceAndReview',
  bindingSha256: digest,
  state: 'Approved',
  stopReason: null,
  createdUtc: '2026-12-13T00:00:00Z',
  expiresUtc: '2026-12-13T01:00:00Z',
  baseline,
  allowedOperations: allowed.SourceAndReview,
  models: ['SoftwareEngineer', 'LeadSoftwareEngineer', 'QaEngineer'].map((role) => ({
    role,
    name: 'local:7b',
    digest,
  })),
  operations: [],
  mayReplay: false,
  executionEnabled: false,
  sourceWriteAuthorized: false,
};
test('scope, exact grant and separate source confirmation stay bound', () => {
  const g = coordinationGrant(grant, project, 'SourceAndReview');
  const status = coordinationStatus(
    { projectId: project, planning: null, source: grant, executionEnabled: false },
    project,
  );
  assert.deepEqual(status.source, g);
  assert.equal(coordinationDecision(g, 'APPROVE').confirmation, 'APPROVE COORDINATION ' + digest);
  const preview = sourcePreview(
    {
      projectId: project,
      grantId,
      revision: 1,
      bindingSha256: digest,
      planRevision: 1,
      planSha256: digest,
      admissionSha256: digest,
      confirmation: 'ADMIT COORDINATED SOURCE ' + digest,
    },
    project,
    grantId,
  );
  assert.equal(matchingSourcePreview(g, preview), true);
  assert.equal(matchingSourcePreview({ ...g, revision: 2 }, preview), false);
  assert.equal(matchingSourcePreview({ ...g, state: 'Revoked' }, preview), false);
  assert.throws(() =>
    sourceAdmission(
      {
        projectId: project,
        grantId,
        runId: grantId,
        jobId: project,
        created: true,
        executionEnabled: true,
      },
      project,
      grantId,
    ),
  );
});
test('reject wrong project, roster, operation budget, duplicate job and implied authority', () => {
  for (const raw of [
    { ...grant, projectId: grantId },
    { ...grant, mayReplay: true },
    { ...grant, executionEnabled: true },
    { ...grant, sourceWriteAuthorized: true },
    { ...grant, allowedOperations: ['AdmitInitialSource'] },
    { ...grant, models: grant.models.slice().reverse() },
  ])
    assert.throws(() => coordinationGrant(raw, project, 'SourceAndReview'));
  const op = {
    id: project,
    jobId: grantId,
    operation: 'LeadReview',
    state: 'Succeeded',
    jobState: 'Succeeded',
    attempt: 1,
    resultSha256: digest,
    jobBindingSha256: digest,
    stopReason: null,
    durableSuccessPair: true,
    receiptPresent: true,
  };
  assert.throws(() =>
    coordinationGrant(
      { ...grant, operations: [op, { ...op, operation: 'QaReview' }] },
      project,
      'SourceAndReview',
    ),
  );
  assert.throws(() =>
    coordinationGrant(
      { ...grant, operations: [{ ...op, jobState: 'Running' }] },
      project,
      'SourceAndReview',
    ),
  );
});
