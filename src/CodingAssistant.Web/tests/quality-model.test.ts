import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  evidenceLabel,
  qualityStep,
  verificationLabels,
  type Review,
} from '../src/product/qualityModel.ts';
import type { JourneyState } from '../src/product/journeyModel.ts';

test('quality presentation keeps verification boundaries human-readable', () => {
  assert.equal(verificationLabels.buildStatus, 'Build');
  assert.equal(verificationLabels.staticReviewStatus, 'Static review');
  assert.equal(evidenceLabel('NOT_VERIFIED'), 'Not Verified');
  assert.equal(evidenceLabel('NO_QUALIFIED_PROFILE'), 'No Qualified Profile');
  assert.equal(evidenceLabel(null), 'Unavailable');
});

test('the quality page names one next step and where its control is', () => {
  const journey = (values: Partial<JourneyState>): JourneyState => ({
    stage: 'review',
    status: 'owner-action',
    destination: 'quality',
    role: 'Lead Software Engineer',
    reason: 'Host reason.',
    action: null,
    ...values,
  });
  const none = { lead: null, qa: null };
  const failed = { state: 'Failed', errorCode: 'LOCAL_MODEL_UNAVAILABLE' } as Review;
  const running = { state: 'Running', errorCode: null } as Review;

  assert.equal(qualityStep(journey({ action: 'start-lead-review' }), none).target, 'lead');
  assert.equal(
    qualityStep(journey({ action: 'start-qa-review', role: 'QA Engineer' }), none).target,
    'qa',
  );
  const again = qualityStep(journey({ action: 'inspect-review', status: 'failed' }), {
    lead: failed,
    qa: null,
  });
  assert.equal(again.title, 'Run the Lead review again');
  assert.equal(again.target, 'lead');
  assert.match(again.body, /did not get a complete answer from the local model/);

  for (const [errorCode, words] of [
    ['LOCAL_MODEL_NOT_LOADED', /could not be loaded.*too little memory was free/],
    ['MODEL_OUTPUT_REJECTED', /answers did not pass CodingAssistant's checks/],
    ['MODEL_OUTPUT_ABORTED', /kept repeating itself, so Ollama stopped the answer/],
    ['MODEL_OUTPUT_TRUNCATED', /cut off because it became too long/],
    ['MODEL_THINKING_ONLY', /gave no result/],
  ] as const) {
    const step = qualityStep(journey({ action: 'inspect-review', status: 'failed' }), {
      lead: { state: 'Failed', errorCode } as Review,
      qa: null,
    });
    assert.match(step.body, words);
    assert.doesNotMatch(step.body, /MODEL_/);
  }

  const busy = qualityStep(journey({ status: 'running' }), { lead: running, qa: null });
  assert.equal(busy.title, 'The Lead review is running');
  assert.equal(busy.target, null);

  assert.equal(
    qualityStep(journey({ stage: 'recovery', action: 'review-triage' }), none).target,
    'decide',
  );
  assert.equal(
    qualityStep(journey({ stage: 'recovery', status: 'running', role: 'Software Engineer' }), none)
      .title,
    'The repair is running',
  );
  assert.equal(
    qualityStep(journey({ stage: 'recovery', status: 'running', role: 'QA Engineer' }), none).title,
    'The check is running',
  );
  assert.equal(
    qualityStep(journey({ status: 'uncertain', action: 'refresh' }), none).target,
    'refresh',
  );
  assert.equal(
    qualityStep(journey({ destination: 'engineering', action: 'start-source' }), none).target,
    'engineering',
  );
  const done = qualityStep(
    journey({ stage: 'delivery', status: 'source-only-complete', action: 'inspect-delivery' }),
    none,
  );
  assert.equal(done.target, 'source');
  assert.match(done.body, /not verified/);
});
