import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  composeAnswer,
  interviewView,
  decisionReview,
  planApproval,
  currentDecision,
  decisionView,
} from '../src/product/planningModel.ts';
const id = 'a'.repeat(32),
  hash = 'b'.repeat(64),
  time = '2026-12-12T00:00:00Z';
test('actual interview choice text preserves multiple and custom answers with bounds', () => {
  const choice = { kind: 'multiple', options: ['A', 'B', 'C'] };
  assert.equal(composeAnswer(choice, ['A', 'C'], ' details '), 'A; C\ndetails');
  assert.equal(composeAnswer(choice, [], 'custom'), 'custom');
  assert.throws(() => composeAnswer(choice, ['D'], ''));
  assert.throws(() => composeAnswer({ ...choice, kind: 'single' }, ['A', 'B'], ''));
  assert.throws(() => composeAnswer(null, [], ' '.repeat(5)));
  assert.throws(() => composeAnswer(null, [], 'x'.repeat(2401)));
});
test('transcript and exact specification binding reject cross-project and invalid sequence', () => {
  const raw = {
    projectId: id,
    model: 'fixture:7b',
    lastSequence: '1',
    readyForSpecification: false,
    nextTurnIsFinalAnswer: false,
    messages: [
      { sequence: 1, role: 'assistant', content: 'Question', createdUtc: time, choice: null },
    ],
    specification: null,
  };
  assert.equal(interviewView(raw, id).lastSequence, 1);
  assert.throws(() => interviewView(raw, 'c'.repeat(32)));
  assert.throws(() => interviewView({ ...raw, lastSequence: 2 }, id));
});
test('architecture and plan confirmation strings bind exact saved revisions, not inferred approval', () => {
  const spec = {
    version: 1,
    sha256: hash,
    model: 'fixture:7b',
    content: 'requirements',
    status: 'Approved',
    createdUtc: time,
    approvedUtc: time,
  };
  const raw = {
    projectId: id,
    topic: 'technology-stack',
    revision: 2,
    schemaVersion: 1,
    specificationVersion: 1,
    specificationSha256: hash,
    recommendedOptionId: 'first',
    selectedOptionId: null,
    proposalSha256: hash,
    rationale: 'rationale',
    options: [
      {
        id: 'first',
        label: 'First',
        benefit: 'benefit',
        tradeoff: 'tradeoff',
        runtimeProfileId: null,
      },
      {
        id: 'second',
        label: 'Second',
        benefit: 'benefit',
        tradeoff: 'tradeoff',
        runtimeProfileId: null,
      },
    ],
    status: 'Proposed',
    effectiveStatus: 'Proposed',
    specificationCurrent: true,
    proposedUtc: time,
    reviewedUtc: null,
  };
  const d = decisionView(raw, id);
  assert.equal(currentDecision(d, spec), true);
  assert.equal(currentDecision(d, { ...spec, version: 2 }), false);
  assert.deepEqual(decisionReview(d, 'Approve', 'second'), {
    schemaVersion: 1,
    expectedRevision: 2,
    proposalSha256: hash,
    action: 'Approve',
    selectedOptionId: 'second',
    confirmation: 'APPROVE ' + hash,
  });
  assert.throws(() => decisionReview({ ...d, specificationCurrent: false }, 'Approve', 'second'));
  const p = {
    projectId: id,
    revision: 3,
    specificationVersion: 1,
    specificationSha256: hash,
    architectureSha256: hash,
    planSha256: hash,
    status: 'Proposed',
    effectiveStatus: 'Proposed',
    current: true,
    createdUtc: time,
    approvedUtc: null,
    model: 'fixture:7b',
    outline: { summary: 'plan', tasks: [], testStrategy: [], risks: [] },
  };
  assert.equal(planApproval(p).confirmation, 'APPROVE ' + hash);
  assert.throws(() => planApproval({ ...p, current: false }));
});
