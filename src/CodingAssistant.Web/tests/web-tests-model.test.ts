import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  approvedTests,
  busyWork,
  changeStep,
  conditions,
  draftOf,
  failureWords,
  reasonWords,
  runWords,
  stepWords,
  webTestPage,
} from '../src/product/webTestsModel.ts';

const hash = (c: string) => c.repeat(64),
  id = (c: string) => c.repeat(32);
const tests = [
  {
    id: 'test-1',
    title: 'A bill of 100 is 115',
    sourceKind: 'requirement',
    requirement: 'The page adds the tip',
    steps: [
      { action: 'type', target: 'Bill', value: '100' },
      { action: 'expect-near', target: 'Total', value: '115.00' },
    ],
  },
  {
    id: 'test-2',
    title: 'The bill can be emptied',
    sourceKind: 'requirement',
    requirement: 'The bill can be emptied',
    steps: [{ action: 'expect-field', target: 'Bill', value: '' }],
  },
];
const run = (change: object = {}) => ({
  id: id('a'),
  listId: id('b'),
  sourceSha256: hash('c'),
  state: 'Recorded',
  stage: 'COMPLETE',
  status: 'TESTS_FAILED',
  reason: null,
  containerId: hash('d'),
  containerRemoved: true,
  startedUtc: '2026-12-23T00:00:00Z',
  finishedUtc: '2026-12-23T00:01:00Z',
  problems: [],
  results: [
    {
      id: 'test-1',
      title: 'A bill of 100 is 115',
      passed: false,
      step: 2,
      failedStep: tests[0].steps[1],
      reason: 'TEXT_NOT_FOUND',
      seen: 'Total 85.00',
    },
  ],
  ...change,
});
const raw = (change: object = {}) => ({
  version: {
    runId: id('e'),
    sourceSha256: hash('c'),
    reviewBindingSha256: hash('f'),
    files: 3,
    allowed: false,
  },
  dockerReady: false,
  dockerReason: 'DOCKER_CHANGED',
  dockerCheckedUtc: '2026-12-23T00:00:00Z',
  list: {
    id: id('b'),
    status: 'Approved',
    errorCode: null,
    testsSha256: hash('1'),
    changedByOwner: false,
    model: 'fixture:7b',
    createdUtc: '2026-12-23T00:00:00Z',
    tests,
  },
  runs: [run()],
  ...change,
});

test('a page with an unknown state, action or result is refused', () => {
  assert.equal(webTestPage(raw()).list?.tests.length, 2);
  assert.throws(() => webTestPage(raw({ runs: [run({ state: 'Verified' })] })));
  assert.throws(() => webTestPage(raw({ runs: [run({ status: 'VERIFIED' })] })));
  assert.throws(() =>
    webTestPage(
      raw({
        list: {
          ...raw().list,
          tests: [{ ...tests[0], steps: [{ action: 'eval', target: null, value: 'x' }] }],
        },
      }),
    ),
  );
});

test('a run needs the approved tests, the Docker check and an allowed version', () => {
  const page = webTestPage(raw());
  assert.deepEqual(
    conditions(page).map((c) => c.done),
    [true, false, false],
  );
  assert.match(conditions(page)[1].note, /Docker was updated.*Test-DockerSafety\.ps1/);
  assert.match(conditions(page)[2].note, /switched off/);
});

test('what is busy is read again until it ends', () => {
  assert.equal(busyWork(webTestPage(raw())), null);
  assert.equal(busyWork(webTestPage(raw({ runs: [run({ state: 'Running' })] }))), id('a'));
  assert.equal(
    busyWork(webTestPage(raw({ list: { ...raw().list, status: 'Writing', tests: [] } }))),
    id('b'),
  );
});

test('results never say more than was seen', () => {
  const words = (change: object) => runWords(webTestPage(raw({ runs: [run(change)] })).runs[0]);
  assert.equal(words({}), '1 of 1 tests failed.');
  assert.match(
    words({ status: 'CHECKS_PASSED_NOT_VERIFIED' }),
    /not that the project has no other/,
  );
  assert.match(
    words({ status: 'VERIFICATION_BLOCKED', reason: 'SIMPLE_WEB_RUNNER_STUCK', results: [] }),
    /says nothing about the project.*SIMPLE_WEB_RUNNER_STUCK/,
  );
  assert.match(
    words({ status: 'VERIFICATION_BLOCKED', containerRemoved: false, results: [] }),
    /may still exist.*--recover/,
  );
  assert.match(words({ state: 'Interrupted', status: null }), /no result/);
});

test('the owner approves the included tests with the corrected steps', () => {
  const draft = draftOf(webTestPage(raw()).list!.tests);
  draft[1].included = false;
  draft[0].test = changeStep(draft[0].test, 1, { value: '120.00' });
  assert.deepEqual(approvedTests(draft), [
    {
      id: 'test-1',
      title: 'A bill of 100 is 115',
      source: { kind: 'requirement', reference: 'The page adds the tip' },
      steps: [tests[0].steps[0], { action: 'expect-near', target: 'Total', value: '120.00' }],
    },
  ]);
});

test('steps and codes are said in words', () => {
  const page = webTestPage(raw());
  assert.equal(stepWords(page.list!.tests[0].steps[0]), 'Type “100” in “Bill”');
  assert.equal(stepWords(page.list!.tests[1].steps[0]), '“Bill” is empty');
  assert.equal(failureWords('TEXT_NOT_FOUND'), 'The text was not there.');
  assert.match(failureWords('SOMETHING_NEW'), /SOMETHING_NEW/);
  assert.match(reasonWords('DOCKER_CHECK_REQUIRED'), /safety check/);
});
