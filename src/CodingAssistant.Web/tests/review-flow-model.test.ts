import { test } from 'node:test';
import assert from 'node:assert/strict';
import type { JourneyState } from '../src/product/journeyModel.ts';
import type { Policy } from '../src/product/engineeringModel.ts';
import type { Plan } from '../src/product/planningModel.ts';
import type { Review } from '../src/product/qualityModel.ts';
import type { Proposal } from '../src/product/repairReadback.ts';
import {
  draftStatus,
  exactPolicy,
  findingRows,
  firstSentence,
  firstUndecided,
  flowStage,
  flowSteps,
  questionAllowed,
  questionOperations,
  refusal,
} from '../src/product/reviewFlowModel.ts';

const journey = (values: Partial<JourneyState>): JourneyState => ({
  stage: 'review',
  status: 'owner-action',
  destination: 'quality',
  role: 'Lead Software Engineer',
  reason: 'Reason.',
  action: null,
  ...values,
});
const review = (id: string, severities: string[]) =>
  ({
    id,
    state: 'Reviewed',
    reports: [
      {
        path: 'index.html',
        findings: severities.map((severity, i) => ({
          severity,
          description: 'Correctness · line ' + (i + 3) + ': Problem ' + i,
          evidence: 'Evidence',
          recommendation: 'Fix',
          verification: null,
        })),
      },
    ],
  }) as unknown as Review;
const list = (reviewId: string, total: number, decided: number[]) =>
  ({
    reviewId,
    findings: Array.from({ length: total }, () => ({})),
    decisions: decided.map((index) => ({
      path: 'index.html',
      index,
      classification: 'ImplementationDefect',
      rationale: 'A saved reason.',
    })),
  }) as unknown as Proposal;

test('the four steps follow the saved journey', () => {
  const stage = (v: Partial<JourneyState>) => flowStage(journey(v));
  assert.equal(stage({ action: 'start-qa-review' }), 'review');
  assert.equal(stage({ action: 'prepare-finding-proposal' }), 'decide');
  assert.equal(stage({ action: 'review-repair' }), 'repair');
  assert.equal(
    stage({ stage: 'recovery', status: 'running', role: 'Software Engineer' }),
    'repair',
  );
  assert.equal(stage({ action: 'review-recheck' }), 'check');
  assert.equal(stage({ status: 'source-only-complete' }), 'done');
  assert.equal(stage({ status: 'uncertain', action: 'refresh' }), null);
  assert.deepEqual(
    flowSteps('repair', false).map((s) => s.state),
    ['Finished', 'Finished', 'Now', 'Later'],
  );
  assert.deepEqual(
    flowSteps('done', false).map((s) => s.state),
    ['Finished', 'Not needed', 'Not needed', 'Not needed'],
  );
});

test('a draft can be saved only when every open finding has an answer and a reason', () => {
  const rows = findingRows(review('one', ['Major', 'Minor']), list('one', 2, [0]));
  assert.equal(rows[0].title, 'Problem 0');
  assert.equal(rows[0].where, 'index.html, line 3');
  assert.equal(rows[0].decision?.classification, 'ImplementationDefect');
  assert.equal(draftStatus(rows, {}).complete, false);
  const short = draftStatus(rows, { 'index.html:1': { choice: 'fine', reason: 'No.' } });
  assert.equal(short.complete, false);
  assert.match(short.problem!, /at least 12/);
  const good = draftStatus(rows, {
    'index.html:1': { choice: 'fine', reason: 'This is not a problem.' },
  });
  assert.deepEqual(good, { total: 2, decided: 2, problem: null, complete: true });
  // A list saved for another review says nothing about this one.
  assert.equal(findingRows(review('one', ['Major']), list('two', 1, [0]))[0].decision, null);
});

test('a long finding is headed by its first sentence', () => {
  assert.equal(
    firstSentence('The amount shown is wrong. A second sentence.'),
    'The amount shown is wrong.',
  );
  assert.equal(
    firstSentence('The regex `/^1.5$/` lets 1.5 pass. It should not.'),
    'The regex `/^1.5$/` lets 1.5 pass.',
  );
  assert.equal(firstSentence('No full stop here'), 'No full stop here');
});

test('the list with the most to decide comes first', () => {
  const lead = review('one', ['Minor']),
    qa = review('two', ['Major']);
  assert.equal(firstUndecided({ lead, qa }, []), 'qa');
  assert.equal(firstUndecided({ lead, qa: review('two', ['Minor']) }, []), 'lead');
  assert.equal(firstUndecided({ lead, qa }, [list('two', 1, [0])]), 'lead');
});

test('a question never needs, or accepts as its own, permission to write code', () => {
  const hash = 'a'.repeat(64);
  const bound = {
    current: true,
    planSha256: hash,
    specificationSha256: hash,
    architectureSha256: hash,
    specificationVersion: 1,
  };
  const plan = { ...bound, status: 'Approved', revision: 1 } as unknown as Plan;
  const policy = (operations: string[], status = 'Approved') =>
    ({ ...bound, status, planRevision: 1, operations }) as unknown as Policy;
  assert.ok(!questionOperations.some((o) => /Write|Repair/.test(o)));
  assert.equal(questionAllowed(policy([...questionOperations]), plan), true);
  assert.equal(questionAllowed(policy([...questionOperations], 'Proposed'), plan), false);
  assert.equal(questionAllowed(policy(['SendMessage', 'ScheduleWork']), plan), false);
  assert.equal(
    exactPolicy(policy([...questionOperations], 'Proposed'), plan, questionOperations),
    true,
  );
  assert.equal(
    exactPolicy(policy([...questionOperations, 'WriteSource']), plan, questionOperations),
    false,
  );
});

test('a refusal is explained and keeps its code', () => {
  assert.match(refusal('BUILD_BUSY'), /still running.*\(BUILD_BUSY\)/);
  assert.match(refusal('NEW_CODE'), /refused this step \(NEW_CODE\)/);
  assert.equal(refusal('Plain words.'), 'Plain words.');
});
