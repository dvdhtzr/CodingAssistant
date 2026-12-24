import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  notStartable,
  partWords,
  progressWords,
  repositoryRunPage,
  resultWords,
  runningRun,
  stepWords,
} from '../src/product/repositoryRunsModel.ts';

const importId = '1'.repeat(32);
const step = (kind: string, status = 'Passed', more: object = {}) => ({
  kind,
  part: kind === 'Safety' ? '' : 'Api',
  status,
  seconds: 2,
  output: '',
  passed: null,
  failed: null,
  skipped: null,
  failedTests: [],
  ...more,
});
const run = (more: object = {}) => ({
  id: 'a'.repeat(32),
  sourceSha256: 'c'.repeat(64),
  state: 'Recorded',
  step: 'Test',
  stepPart: 'Api',
  outcome: 'Passed',
  reason: null,
  containersRemoved: true,
  startedUtc: '2026-12-23T00:00:00Z',
  finishedUtc: '2026-12-23T00:01:00Z',
  steps: [step('Safety')],
  ...more,
});
const page = (more: object = {}, runs: object[] = []) =>
  repositoryRunPage(
    {
      importId,
      sourceRevision: 'd'.repeat(64),
      sourceSha256: 'c'.repeat(64),
      dockerReady: true,
      parts: [{ name: 'Api', build: true, test: false, start: true }],
      runs,
      ...more,
    },
    importId,
  );
const result = (more: object) => resultWords(page({}, [run(more)]).runs[0]!);

test('a run can start only for an allowed version, with parts and a checked Docker', () => {
  assert.equal(notStartable(page()), null);
  assert.match(notStartable(page({ sourceSha256: null }))!, /not allowed/);
  assert.match(notStartable(page({ parts: [] }))!, /no part/);
  assert.match(notStartable(page({ dockerReady: false }))!, /Test-DockerSafety/);
});

test('an answer for another import or with unknown values is refused', () => {
  assert.throws(() => page({ importId: '2'.repeat(32) }));
  assert.throws(() => page({}, [run({ outcome: 'Verified' })]));
  assert.throws(() => page({}, [run({ steps: [step('Deploy')] })]));
});

test('a result separates a broken project from a run that could not be done', () => {
  const tests = (passed: number | null, failed: number | null, status = 'Passed') =>
    step('Test', status, { passed, failed, skipped: passed === null ? null : 0 });
  assert.equal(result({ steps: [step('Safety'), tests(290, 0)] }).text, '290 tests passed.');
  assert.match(result({ steps: [tests(null, null)] }).text, /could not read/);
  assert.match(result({ steps: [step('Build')] }).text, /no tests/);
  assert.deepEqual(result({ outcome: 'Failed', steps: [tests(3, 1, 'Failed')] }), {
    title: 'Some tests fail',
    text: 'The test step of Api failed. 1 of 4 tests failed.',
  });
  assert.deepEqual(
    result({ outcome: 'Failed', steps: [step('Build', 'Failed'), step('Test', 'Skipped')] }),
    { title: 'It does not work yet', text: 'The build of Api failed.' },
  );
  assert.match(
    result({ outcome: 'Blocked', reason: 'ESCAPE_NOT_BLOCKED' }).text,
    /no code of the project ran.*says nothing about the project/,
  );
  assert.equal(result({ state: 'Interrupted', outcome: null }).title, 'The run was stopped');
});

test('a started part is named, and only a JPEG is accepted as its picture', () => {
  const start = (jpeg: string | null, status = 'Passed') =>
    step('Start', status, { page: { status: 200, title: 'Shop', jpeg } });
  assert.equal(partWords(page().parts[0]!), 'Api: build and start');
  assert.equal(result({ steps: [start('/9j/AA==')] }).title, 'It builds and starts');
  assert.throws(() => result({ steps: [start('PHN2Zz4=')] }));
  assert.throws(() => result({ steps: [start('/9j/" onerror="x')] }));
  assert.match(
    result({ outcome: 'Failed', steps: [step('Start', 'TimedOut')] }).text,
    /^The start of Api gave no answer\./,
  );
});

test('progress and steps are in plain words', () => {
  const running = page({}, [run({ state: 'Running', outcome: null, step: 'Build' })]);
  assert.equal(progressWords(runningRun(running)!), 'Building Api.');
  assert.equal(
    stepWords(
      page({}, [run({ steps: [step('Test', 'Failed', { passed: 1, failed: 2, skipped: 0 })] })])
        .runs[0]!.steps[0]!,
    ),
    'Test Api: failed · 1 passed, 2 failed, 0 skipped · 2 s',
  );
});
