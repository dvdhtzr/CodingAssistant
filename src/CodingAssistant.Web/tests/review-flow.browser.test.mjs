// The owner's path from two finished reviews to a checked repair, on the built page with fixture data.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import {
  A,
  cycle,
  cycleId,
  delivery,
  file,
  install,
  leadId,
  leadList,
  plan,
  recheck,
  runId,
  savedRun,
  serve,
  toDecide,
} from '../scripts/ui-fixtures.mjs';

const hash = (c) => c.repeat(64);
const time = '2026-12-12T00:00:00Z';
const sessionId = '7'.repeat(32);
const { sourceSha256, lineageSha256 } = toDecide.lead;

async function withPage(run) {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage();
    page.setDefaultTimeout(8000);
    await run(page, url + '#project=' + A + '&view=quality');
  } finally {
    await browser.close();
    await new Promise((resolve) => server.close(resolve));
  }
}

test('one click per approval, from the findings to the checked repair', async () => {
  await withPage(async (page, url) => {
    const writes = [];
    let answers = null,
      state = toDecide;
    const read = () => ({ ...state, proposal: answers && leadList(answers) });
    await install(page, read, (suffix, body) => {
      writes.push({ suffix, body });
      if (suffix === '/repair-proposals') {
        answers ??= [];
        return leadList(answers);
      }
      if (/^\/repair-proposals\/c{32}\/.*$/.test(suffix)) {
        answers = [...answers, body.classification];
        return leadList(answers);
      }
      if (suffix === '/repair-cycles') {
        answers = null;
        state = { run: savedRun, delivery: delivery(), cycles: [cycle('Succeeded', 'Generated')] };
        return state.cycles[0];
      }
      if (suffix === '/repair-cycles/' + cycleId + '/recheck') {
        state = { ...state, recheck: recheck('Addressed') };
        return state.recheck;
      }
      return undefined;
    });
    await page.goto(url);
    const next = page.getByRole('region', { name: 'Next step' });
    await next.getByRole('heading', { name: 'Which findings should be fixed?' }).waitFor();
    // The next options stand next to the step, and only one button is the main one.
    for (const name of [
      'Decide on the QA findings',
      'Run the Lead review again',
      'Run the QA review again',
      'Read the full review reports',
    ])
      assert.equal(await next.getByRole('button', { name, exact: true }).isVisible(), true, name);
    assert.equal(await next.locator('button.primary').count(), 1);
    const save = next.getByRole('button', { name: 'Save decisions' });
    assert.equal(await save.isDisabled(), true);
    const findings = next.locator('.flow-finding');
    assert.equal(await findings.count(), 2);
    await findings.nth(0).getByRole('button', { name: 'Fix it' }).click();
    // No finding is answered by default, and one answer is not enough.
    assert.equal(await findings.nth(1).locator('[aria-pressed="true"]').count(), 0);
    assert.equal(await save.isDisabled(), true);
    await findings.nth(1).getByRole('button', { name: 'Not a problem' }).click();
    await next.getByText('This saves your answers: 1 × Fix it, 1 × Not a problem.').waitFor();
    // Looking at the other list keeps the draft.
    await next.getByRole('button', { name: 'Decide on the QA findings' }).click();
    await next
      .getByText(/refuse a bill with zero people/)
      .first()
      .waitFor();
    await next.getByRole('button', { name: 'Go back' }).click();
    assert.equal(writes.length, 0);
    await save.click();
    await next.getByRole('heading', { name: 'Approve this repair?' }).waitFor();
    assert.deepEqual(writes[0].body, { qaReviewId: null, leadReviewId: leadId });
    assert.deepEqual(
      writes.slice(1).map((w) => [w.body.expectedRevision, w.body.index, w.body.classification]),
      [
        [0, 0, 'ImplementationDefect'],
        [1, 1, 'NonBlockingImprovement'],
      ],
    );
    assert.equal(writes.length, 3);
    await next.getByText(/will fix 1 finding from the Lead review/).waitFor();
    const list = leadList(['ImplementationDefect', 'NonBlockingImprovement']);
    // The approval reads the list again; the fixture answers with what is saved.
    state = { ...state, reads: { ['/repair-proposals/' + list.id + '/triage']: list } };
    await next.getByRole('button', { name: 'Approve repair' }).click();
    await next.getByRole('heading', { name: 'The repair is saved. Check it now?' }).waitFor();
    assert.deepEqual(writes[3], {
      suffix: '/repair-cycles',
      body: {
        proposalId: list.id,
        proposalSha256: list.proposalSha256,
        triageSha256: list.triageSha256,
        triageRevision: 2,
        paths: [file.path],
        ownerAuthorized: true,
        strategy: 'Primary',
      },
    });
    await next.getByRole('button', { name: 'Approve the check' }).click();
    await next.getByRole('heading', { name: 'Start the Lead review' }).waitFor();
    await next.getByText(/Round 1 has been rechecked/).waitFor();
    assert.deepEqual(writes[4].body, { ownerAuthorized: true });
    assert.equal(writes.length, 5);
  });
});

test('a repair that changed after it was shown is not sent', async () => {
  await withPage(async (page, url) => {
    const writes = [];
    const shown = leadList(['ImplementationDefect', 'NonBlockingImprovement']);
    const changed = { ...shown, triageSha256: hash('0') };
    await install(
      page,
      () => ({
        ...toDecide,
        proposal: shown,
        reads: { ['/repair-proposals/' + shown.id + '/triage']: changed },
      }),
      (suffix) => void writes.push(suffix),
    );
    await page.goto(url);
    const next = page.getByRole('region', { name: 'Next step' });
    await next.getByRole('button', { name: 'Approve repair' }).click();
    await page.getByRole('alert').first().waitFor();
    assert.deepEqual(writes, []);
  });
});

test('one click allows and asks the Technical Lead, and nothing more', async () => {
  await withPage(async (page, url) => {
    const writes = [];
    let policy = null,
      session = null,
      asked = false,
      working = false;
    const binding = {
      projectId: { value: A },
      runId,
      planSha256: plan.planSha256,
      sourceSha256,
      lineageSha256,
      policyRevision: 1,
      policySha256: hash('e'),
    };
    const closed = { executionEnabled: false, repairAuthorized: false, verified: false };
    const decision = () => ({
      ...closed,
      id: '8'.repeat(32),
      sessionId,
      sessionRevision: 1,
      assignmentSequence: 4,
      requestId: '6'.repeat(32),
      jobState: working ? 'Running' : 'Succeeded',
      messageSequence: working ? null : 1,
      outcome: working ? 'Running' : 'DecisionCommitted',
      reviewDispatchState: 'NotRequested',
      reviewId: null,
      errorCode: null,
    });
    const reads = () => ({
      '/engineering-delegation': { policy },
      '/collaboration/latest': { session },
      '/collaboration/preview': { ...closed, binding, bindingSha256: hash('f') },
      ['/collaboration/' + sessionId + '/decisions']: { decisions: asked ? [decision()] : [] },
      '/engineering-messages': {
        messages: [
          {
            sequence: 4,
            projectId: A,
            runId,
            workItemId: 'page',
            kind: 'TaskAssignment',
            fromAgent: 'TechnicalLead',
            toAgent: 'SoftwareEngineer',
            planSha256: plan.planSha256,
            sourceSha256,
            createdUtc: time,
          },
        ],
      },
      '/agent-communications': {
        messages: asked
          ? [
              {
                sequence: 1,
                projectId: A,
                sessionId,
                sessionRevision: 1,
                runId,
                workItemId: 'page',
                sourceSha256,
                planSha256: plan.planSha256,
                policyRevision: 1,
                policySha256: hash('e'),
                assignmentSequence: 4,
                kind: 'BlockerRaised',
                fromAgent: 'TechnicalLead',
                toAgent: 'ProductOwner',
                summary: 'Fix the shown amount first.',
                leaseId: '9'.repeat(32),
                messageId: '6'.repeat(32),
                hostReason: null,
                createdUtc: time,
                authorityGranted: false,
              },
            ]
          : [],
      },
    });
    await install(
      page,
      () => ({ ...toDecide, reads: reads() }),
      (suffix, body) => {
        writes.push({ suffix, body });
        if (suffix === '/engineering-delegation/propose') {
          policy = {
            projectId: A,
            revision: 1,
            planRevision: 1,
            planSha256: plan.planSha256,
            specificationVersion: 1,
            specificationSha256: plan.specificationSha256,
            architectureSha256: plan.architectureSha256,
            operations: [...body.operations].sort(),
            policySha256: hash('e'),
            status: 'Proposed',
            effectiveStatus: 'Proposed',
            current: true,
            createdUtc: time,
            approvedUtc: null,
          };
          return policy;
        }
        if (suffix === '/engineering-delegation/approve') {
          policy = {
            ...policy,
            status: 'Approved',
            effectiveStatus: 'Approved',
            approvedUtc: time,
          };
          return policy;
        }
        if (suffix === '/collaboration') {
          session = {
            ...closed,
            id: sessionId,
            revision: 1,
            binding,
            bindingSha256: hash('f'),
            state: 'AwaitingDecision',
            current: true,
            createdUtc: time,
            updatedUtc: time,
          };
          return session;
        }
        if (suffix === '/collaboration/' + sessionId + '/decisions') {
          asked = true;
          return decision();
        }
        return undefined;
      },
    );
    await page.goto(url);
    const next = page.getByRole('region', { name: 'Next step' });
    await next.getByRole('button', { name: 'Ask the Technical Lead first' }).click();
    await next.getByText(/does not allow it to/).waitFor();
    await next.getByText('Show exactly what this click approves').click();
    await next.getByText(/SendMessage, ScheduleWork, ReviewCode, ReviewAcceptance/).waitFor();
    await next.getByText('Plan: ' + plan.planSha256).waitFor();
    await next.getByText('Code: ' + sourceSha256).waitFor();
    assert.equal(writes.length, 0);
    await next.getByRole('button', { name: 'Allow and ask' }).click();
    const advice = next.getByLabel('Advice from the Technical Lead');
    await advice.getByText('The Technical Lead says this needs your decision.').waitFor();
    await advice.getByText('Fix the shown amount first.').waitFor();
    // The owner is still at the same decision, with the findings in front of them.
    await next.getByRole('heading', { name: 'Which findings should be fixed?' }).waitFor();
    assert.deepEqual(
      writes.map((w) => w.suffix),
      [
        '/engineering-delegation/propose',
        '/engineering-delegation/approve',
        '/collaboration',
        '/collaboration/' + sessionId + '/decisions',
      ],
    );
    assert.deepEqual(writes[0].body.operations, [
      'SendMessage',
      'ScheduleWork',
      'ReviewCode',
      'ReviewAcceptance',
    ]);
    assert.equal(writes[1].body.confirmation, 'APPROVE ' + hash('e'));
    assert.equal(writes[2].body.confirmation, 'START ' + hash('f'));
    assert.equal(writes[3].body.assignmentSequence, 4);
    // While the Technical Lead works, the page says so.
    working = true;
    await page.reload();
    await advice.getByText('The Technical Lead is reading the reviews.').waitFor();
    working = false;
    // A restart closes the session and raises its revision. The saved answer stays readable.
    session = { ...session, state: 'Interrupted', revision: 2, current: false };
    await page.reload();
    await next.getByRole('heading', { name: 'Which findings should be fixed?' }).waitFor();
    await advice.getByText('Fix the shown amount first.').waitFor();
  });
});
