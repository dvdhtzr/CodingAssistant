import { test } from 'node:test';
import assert from 'node:assert/strict';
import { engineeringStep } from '../src/product/engineeringStep.ts';
import { overviewStep, projectSteps } from '../src/product/journeyPresentation.ts';
import type { JourneyState } from '../src/product/journeyModel.ts';
import type { Run } from '../src/product/engineeringModel.ts';
import type { Plan } from '../src/product/planningModel.ts';
import { plan as savedPlan, savedRun } from '../scripts/ui-fixtures.mjs';

const plan = savedPlan as unknown as Plan;
const run = savedRun as unknown as Run;
const journey = (change: Partial<JourneyState> = {}): JourneyState => ({
  stage: 'implementation',
  status: 'owner-action',
  destination: 'engineering',
  role: 'Software Engineer',
  reason: 'Saved reason.',
  action: 'start-source',
  ...change,
});
const stopped = (tasks: string[], phase = 'Implementing') =>
  ({
    ...run,
    run: { ...run.run, state: 'Failed', phase, errorCode: 'MODEL_OUTPUT_TRUNCATED' },
    tasks: tasks.map((state, i) => ({ ...run.tasks[0], id: 'task-' + i, state })),
    files: tasks[0] === 'Completed' ? [{ ...run.files[0], lastWorkItemId: 'task-0' }] : [],
  }) as unknown as Run;
const target = (...args: Parameters<typeof engineeringStep>) => engineeringStep(...args).target;

test('Engineering asks for one thing in every saved state', () => {
  assert.equal(target(journey(), null, null, false, false), 'plan');
  assert.equal(target(journey(), null, plan, true, false), 'start');
  assert.equal(target(journey(), run, plan, true, false), 'quality');
  const old = { ...run, run: { ...run.run, planSha256: '0'.repeat(64) } };
  assert.equal(target(journey(), old, plan, true, false), 'again');
  assert.equal(target(journey(), stopped(['Completed', 'Failed']), plan, true, false), 'resume');
  assert.equal(target(journey(), stopped(['Failed', 'Pending']), plan, true, false), 'again');
  assert.equal(
    target(journey({ status: 'uncertain', action: 'refresh' }), null, plan, true, false),
    'refresh',
  );
});

test('running work, repairs and an approved coordination are never offered a new start', () => {
  const active = { ...run, run: { ...run.run, state: 'Running', phase: 'Implementing' } };
  assert.equal(target(journey(), active, plan, true, false), 'running');
  assert.equal(target(journey(), active, plan, true, true), 'running');
  assert.equal(target(journey(), null, plan, true, true), 'team');
  const repair = stopped(['Completed', 'Failed'], 'RepairFailed');
  assert.equal(target(journey(), repair, plan, true, false), 'quality');
});

test('a stopped run says why, in words', () => {
  const step = engineeringStep(journey(), stopped(['Completed', 'Failed']), plan, true, false);
  assert.match(step.body, /1 of 2 tasks/);
  assert.match(step.why ?? '', /ended too early/);
});

test('the Overview names the step and marks the phase only when it is proven', () => {
  const step = overviewStep(journey());
  assert.equal(step.target, 'step');
  assert.equal(step.title, 'Let the code be written');
  assert.equal(step.why, undefined);
  assert.equal(overviewStep(journey({ status: 'failed' })).why, 'Saved reason.');
  assert.deepEqual(
    projectSteps(journey()).map((s) => s.state),
    ['Finished', 'Finished', 'Now', 'Later'],
  );
  const unknown = journey({ stage: 'discovery', status: 'uncertain', destination: 'home' });
  assert.equal(overviewStep(unknown).target, 'refresh');
  assert.ok(projectSteps(unknown).every((s) => s.state === 'Later'));
  const done = journey({ stage: 'delivery', status: 'source-only-complete' });
  assert.ok(projectSteps(done).every((s) => s.state === 'Finished'));
  // Proposed team authority has no journey action. It is decided on the Team page.
  assert.equal(overviewStep(journey({ action: null })).target, 'team');
});
