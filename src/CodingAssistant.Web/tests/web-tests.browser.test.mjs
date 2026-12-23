// The tests of a simple page, from QA's proposal to the saved result, on the built page with fixture data.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import { A, delivery, install, runId, savedRun, serve } from '../scripts/ui-fixtures.mjs';

const hash = (c) => c.repeat(64),
  id = (c) => c.repeat(32),
  time = '2026-12-23T00:00:00Z';
const tests = [
  ['test-1', 'A bill of 100 is 115', '115.00'],
  ['test-2', 'Three people pay the same', '38.33'],
].map(([key, title, value]) => ({
  id: key,
  title,
  sourceKind: 'requirement',
  requirement: 'The page divides the total',
  steps: [
    { action: 'type', target: 'Bill', value: '100' },
    { action: 'click', target: 'Calculate', value: null },
    { action: 'expect-near', target: 'Total', value },
  ],
}));
const list = (status, shown = tests) => ({
  id: id('b'),
  status,
  errorCode: null,
  testsSha256: status === 'Writing' ? null : hash('d'),
  changedByOwner: false,
  model: 'fixture:7b',
  createdUtc: time,
  tests: status === 'Writing' ? [] : shown,
});
const webRun = (state, stage, rest = {}) => ({
  id: id('e'),
  listId: id('b'),
  sourceSha256: hash('4'),
  state,
  stage,
  status: null,
  reason: null,
  containerId: null,
  containerRemoved: false,
  startedUtc: time,
  finishedUtc: null,
  problems: [],
  results: [],
  ...rest,
});

async function withPage(run) {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  const state = { allowed: true, ready: true, list: null, runs: [], posts: [] };
  try {
    const page = await browser.newPage();
    page.setDefaultTimeout(8000);
    await install(page, () => ({ run: savedRun, delivery: delivery() }));
    await page.route('**/api/projects/' + A + '/web-tests**', async (route) => {
      const request = route.request(),
        path = new URL(request.url()).pathname.split('/web-tests')[1];
      if (request.method() === 'POST') {
        state.posts.push({ path, body: request.postDataJSON() });
        if (path === '/lists') state.list = list('Writing');
        else if (path.endsWith('/approve')) state.list = list('Approved', [tests[0]]);
        else if (path === '/runs') state.runs = [webRun('Running', 'TESTS')];
        else state.runs = [webRun('Recorded', 'TESTS', cancelled)];
      }
      return route.fulfill({
        json: {
          version: {
            runId,
            sourceSha256: hash('4'),
            reviewBindingSha256: hash('7'),
            files: 1,
            allowed: state.allowed,
          },
          dockerReady: state.ready,
          dockerReason: state.ready ? null : 'NODE_CHANGED',
          dockerCheckedUtc: time,
          list: state.list,
          runs: state.runs,
        },
      });
    });
    await page.goto(url + '#project=' + A + '&view=quality');
    await page.getByText('Try the page in Docker').click();
    await run(page, state);
  } finally {
    await browser.close();
    await new Promise((resolve) => server.close(resolve));
  }
}

const cancelled = {
  status: 'VERIFICATION_BLOCKED',
  reason: 'SIMPLE_WEB_RUN_CANCELLED',
  containerId: hash('9'),
  containerRemoved: true,
  finishedUtc: time,
};
async function shot(page, name) {
  if (process.env.CA_SHOTS)
    await page.screenshot({
      path: process.env.CA_SHOTS + '/web-tests-' + name + '.png',
      fullPage: true,
    });
}

test('QA proposes, the owner corrects and approves, one run gives a result', async () => {
  await withPage(async (page, state) => {
    await page.getByRole('button', { name: 'Ask QA for a test list' }).click();
    await page.getByText('QA is writing the test list.').waitFor();
    assert.deepEqual(state.posts[0].body, { runId, sourceSha256: hash('4') });
    state.list = list('Proposed');

    const proposal = page.getByRole('region', { name: 'Test list' });
    await proposal.getByText('Are these the right tests?').waitFor();
    await proposal.getByRole('checkbox', { name: 'Three people pay the same' }).uncheck();
    await proposal.getByText('Correct this test').first().click();
    await proposal.getByLabel('Text in step 3 of A bill of 100 is 115').fill('120.00');
    await proposal.getByText('See “120.00” next to “Total”').waitFor();
    await shot(page, '1-approve');
    await proposal.getByRole('button', { name: 'Approve 1 test' }).click();
    const start = page.getByRole('button', { name: 'Run this version once in Docker' });
    await start.waitFor();
    assert.equal(state.posts[1].path, '/lists/' + id('b') + '/approve');
    assert.equal(state.posts[1].body.testsSha256, hash('d'));
    assert.deepEqual(
      state.posts[1].body.tests.map((t) => t.steps[2].value),
      ['120.00'],
    );

    await shot(page, '2-start');
    await start.click();
    await page.getByText('Doing the tests.').waitFor();
    assert.deepEqual(state.posts[2].body, {
      listId: id('b'),
      testsSha256: hash('d'),
      runId,
      sourceSha256: hash('4'),
      reviewBindingSha256: hash('7'),
      acceptContainerRun: true,
    });
    state.runs = [
      webRun('Recorded', 'COMPLETE', {
        ...cancelled,
        status: 'TESTS_FAILED',
        reason: null,
        results: [
          {
            id: 'test-1',
            title: tests[0].title,
            passed: false,
            step: 3,
            failedStep: tests[0].steps[2],
            reason: 'TEXT_NOT_FOUND',
            seen: 'Total 85.00',
          },
        ],
      }),
    ];
    const result = page.getByRole('region', { name: 'Last result' });
    await result.getByText('1 of 1 tests failed.').waitFor();
    await result.getByText('On the page: Total 85.00').waitFor();
    await shot(page, '3-result');
    assert.equal(state.posts.length, 3);
  });
});

test('a running test can be stopped', async () => {
  await withPage(async (page, state) => {
    state.list = list('Approved');
    await page.reload();
    await page.getByText('Try the page in Docker').click();
    await page.getByRole('button', { name: 'Run this version once in Docker' }).click();
    await page.getByRole('button', { name: 'Stop', exact: true }).click();
    await page.getByText('Code: SIMPLE_WEB_RUN_CANCELLED').waitFor();
    assert.equal(state.posts[1].path, '/' + id('e') + '/cancel');
  });
});

test('a generated version cannot be started', async () => {
  await withPage(async (page, state) => {
    Object.assign(state, { allowed: false, ready: false, list: list('Approved') });
    await page.reload();
    await page.getByText('Try the page in Docker').click();
    await page.getByText('Running generated code is switched off').waitFor();
    await page.getByText('Node.js was updated since the last check').waitFor();
    assert.equal(
      await page.getByRole('button', { name: 'Run this version once in Docker' }).isDisabled(),
      true,
    );
    await shot(page, '4-locked');
  });
});
