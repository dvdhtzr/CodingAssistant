// The pages before the reviews, on the built product with fixture data: one main button each.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import {
  A,
  delivery,
  install,
  journeyStates,
  plan,
  runId,
  savedRun,
  serve,
} from '../scripts/ui-fixtures.mjs';

const hash = (c) => c.repeat(64);
const time = '2026-12-12T00:00:00Z';

async function withPage(run) {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage();
    page.setDefaultTimeout(8000);
    await run(page, (view) => url + '#project=' + A + '&view=' + view);
  } finally {
    await browser.close();
    await new Promise((resolve) => server.close(resolve));
  }
}

test('every step has at most one main button and starts nothing by itself', async () => {
  for (const [name, state] of Object.entries(journeyStates))
    await withPage(async (page, url) => {
      const writes = [];
      await install(page, state, (suffix) => void writes.push(suffix));
      await page.goto(url(state.view));
      const next = page.getByRole('region', { name: 'Next step' });
      await next.first().waitFor();
      await page.waitForLoadState('networkidle');
      const main = page.locator('main button.primary:visible');
      assert.equal(await main.count(), name === 'writing' ? 0 : 1, name);
      assert.deepEqual(writes, [], name);
    });
});

test('writing the code is one click for the exact plan, and a stop goes on from what is saved', async () => {
  await withPage(async (page, url) => {
    const writes = [];
    let state = journeyStates['write-code'];
    const exact = { planRevision: 1, planSha256: plan.planSha256 };
    await install(
      page,
      () => state,
      (suffix, body) => {
        writes.push({ suffix, body });
        state = suffix.endsWith('/cancel')
          ? journeyStates['writing-stopped']
          : journeyStates.writing;
        return state.run;
      },
    );
    await page.goto(url('engineering'));
    const next = page.getByRole('region', { name: 'Next step' });
    await next.getByText('Show exactly what this click approves').click();
    await next.getByText('Plan: ' + plan.planSha256).waitFor();
    assert.equal(writes.length, 0);
    await next.getByRole('button', { name: 'Write the code', exact: true }).click();
    await next
      .getByRole('heading', { name: 'The Software Engineer is writing the code' })
      .waitFor();
    await next.getByText('1 of 3 tasks written').waitFor();
    await next.getByRole('button', { name: 'Stop writing' }).click();
    await next.getByRole('heading', { name: 'Writing stopped. Go on where it stopped?' }).waitFor();
    await next.getByText(/ended too early/).waitFor();
    // Writing everything again replaces the current code, so it explains itself first.
    await next.getByRole('button', { name: 'Write all the code again' }).click();
    await next.getByRole('heading', { name: 'Write all the code again?' }).waitFor();
    await next.getByRole('button', { name: 'Go back' }).click();
    assert.equal(writes.length, 2);
    await next.getByRole('button', { name: 'Go on writing' }).click();
    await next
      .getByRole('heading', { name: 'The Software Engineer is writing the code' })
      .waitFor();
    assert.deepEqual(
      [writes[0].body, writes[2].body],
      [
        { ...exact, resumeRunId: null },
        { ...exact, resumeRunId: runId },
      ],
    );
  });
});

test('after a repair the tasks and a new start stay within reach', async () => {
  await withPage(async (page, url) => {
    const repaired = { ...savedRun, run: { ...savedRun.run, phase: 'RepairGenerated' } };
    await install(page, { run: repaired, delivery: delivery() }, () => assert.fail('no write'));
    await page.goto(url('engineering'));
    const next = page.getByRole('region', { name: 'Next step' });
    await next.getByRole('button', { name: 'Look at the tasks' }).waitFor();
    await next.getByRole('button', { name: 'Write all the code again' }).click();
    await next.getByRole('heading', { name: 'Write all the code again?' }).waitFor();
  });
});

test('reading again keeps the step in place, but its button waits', async () => {
  await withPage(async (page, url) => {
    await install(page, journeyStates['write-code']);
    await page.goto(url('engineering'));
    const next = page.getByRole('region', { name: 'Next step' });
    await next.locator('button.primary:enabled').waitFor();
    await page.route('**/api/projects/**', async (route) => {
      await new Promise((resolve) => setTimeout(resolve, 300));
      await route.fallback();
    });
    await page.evaluate(() => {
      const card = document.querySelector('.quality-next');
      window.shownSteps = new Set([card.querySelector('h3').textContent]);
      new MutationObserver(() =>
        window.shownSteps.add(document.querySelector('.quality-next h3').textContent),
      ).observe(card, { childList: true, subtree: true, characterData: true });
    });
    await page.getByRole('button', { name: 'Refresh saved state' }).click();
    await next.locator('button.primary:disabled').waitFor();
    await next.locator('button.primary:enabled').waitFor();
    await page.waitForTimeout(700);
    assert.deepEqual(await page.evaluate(() => [...window.shownSteps]), ['Write the code?']);
  });
});

test('a team permission is one click for exactly the ticked operations', async () => {
  await withPage(async (page, url) => {
    const writes = [];
    let policy = null;
    await install(
      page,
      () => ({
        run: savedRun,
        delivery: delivery(),
        reads: { '/engineering-delegation': { policy } },
      }),
      (suffix, body) => {
        writes.push({ suffix, body });
        if (suffix === '/engineering-delegation/propose')
          policy = {
            projectId: A,
            revision: 1,
            planRevision: 1,
            planSha256: plan.planSha256,
            specificationVersion: 1,
            specificationSha256: plan.specificationSha256,
            architectureSha256: plan.architectureSha256,
            operations: body.operations,
            policySha256: hash('e'),
            status: 'Proposed',
            effectiveStatus: 'Proposed',
            current: true,
            createdUtc: time,
            approvedUtc: null,
          };
        else if (suffix === '/engineering-delegation/approve')
          policy = {
            ...policy,
            status: 'Approved',
            effectiveStatus: 'Approved',
            approvedUtc: time,
          };
        else if (suffix === '/engineering-delegation/revoke')
          policy = {
            ...policy,
            status: 'Revoked',
            effectiveStatus: 'Revoked',
            current: false,
          };
        else return undefined;
        return policy;
      },
    );
    await page.goto(url('engineering'));
    await page.getByText('Tasks, history, messages and team permissions').click();
    await page.getByText('What the team may do on its own').click();
    await page.getByText('Give the team a permission').click();
    await page.getByLabel('Send advice and messages').check();
    assert.equal(writes.length, 0);
    await page.getByRole('button', { name: 'Allow only these' }).click();
    await page.getByRole('heading', { name: 'The team may do this now' }).waitFor();
    assert.deepEqual(writes[0].body, {
      expectedRevision: 0,
      planSha256: plan.planSha256,
      operations: ['SendMessage'],
    });
    assert.deepEqual(writes[1].body, {
      revision: 1,
      policySha256: hash('e'),
      confirmation: 'APPROVE ' + hash('e'),
    });
    await page.getByRole('button', { name: 'Withdraw this permission' }).click();
    await page.getByText('The team has no permission now.').waitFor();
    assert.equal(writes.length, 3);
    assert.equal(writes[2].body.confirmation, 'REVOKE ' + hash('e'));
  });
});
