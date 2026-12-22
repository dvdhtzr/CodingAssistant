import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { chromium } from 'playwright';

const [base, project, invocation, first, last, report] = process.argv.slice(2);
assert.match(base, /^http:\/\/127\.0\.0\.1:\d+$/);
assert.match(project, /^[a-f0-9]{32}$/);
assert.match(invocation, /^[a-f0-9]{32}$/);
const browser = await chromium.launch();
const result = { passed: false };
try {
  const context = await browser.newContext({ viewport: { width: 1920, height: 1080 } });
  const page = await context.newPage();
  await page.goto(base + '/observatory');
  const select = page.getByRole('combobox', { name: 'Project', exact: true });
  await select.locator('option[value="' + project + '"]').waitFor({ state: 'attached' });
  await select.selectOption(project);
  await page
    .getByRole('status')
    .and(page.getByText('Live', { exact: true }))
    .waitFor({ timeout: 30_000 });
  await page
    .getByText('10000 matching / 10000 retained in view', { exact: true })
    .waitFor({ timeout: 30_000 });
  await page
    .locator('footer')
    .getByText('Cursor #' + last + ' · 1002 older events outside client window', { exact: true })
    .waitFor();
  assert.equal(
    await page.evaluate(
      () =>
        document.documentElement.scrollHeight <= innerHeight &&
        document.documentElement.scrollWidth <= innerWidth,
    ),
    true,
  );
  result.clientWindow = 10000;
  result.outsideClientWindow = 1002;
  await page.getByRole('button', { name: 'Debugger', exact: true }).click();
  const debuggerPanel = page.getByRole('region', { name: 'Agent debugger' });
  const search = debuggerPanel.getByRole('textbox', { name: 'Search invocations' });
  const samples = [];
  for (let i = 0; i < 20; i++) {
    const empty = i % 2 === 0;
    const started = performance.now();
    await search.fill(empty ? invocation : '');
    await debuggerPanel
      .getByText(
        empty
          ? 'No matching invocation observations in this window.'
          : '10000 observed invocations',
        { exact: true },
      )
      .waitFor();
    samples.push(performance.now() - started);
  }
  result.debuggerSamplesMs = samples;
  result.debuggerP95Ms = [...samples].sort((a, b) => a - b)[18];
  await search.fill(invocation);
  await debuggerPanel.getByText('No matching invocation observations in this window.').waitFor();
  await page.getByRole('button', { name: 'History', exact: true }).click();
  const history = page.getByRole('region', { name: 'Persistent invocation history' });
  await history.getByRole('textbox', { name: 'Invocation ID prefix' }).fill(invocation);
  const started = performance.now();
  await history.getByRole('button', { name: 'Read history' }).click();
  await history.getByRole('button', { name: new RegExp(invocation) }).click();
  await history
    .getByRole('button', { name: new RegExp('#' + first + ' · InvocationStarted') })
    .click();
  const inspector = page.getByRole('region', { name: 'Event inspector' });
  const field = (name) =>
    inspector
      .locator('dl > div')
      .filter({ has: page.getByText(name, { exact: true }) })
      .locator('dd');
  assert.equal(await field('Sequence').textContent(), first);
  assert.equal(await field('Invocation ID').textContent(), invocation);
  result.oldHistoryReadMs = performance.now() - started;
  result.oldObservationReadback = true;
  result.passed = result.debuggerP95Ms <= 500;
  assert.equal(
    result.passed,
    true,
    'Debugger p95 exceeded the existing 500 ms interaction budget.',
  );
} finally {
  await writeFile(report, JSON.stringify(result, null, 2));
  await browser.close();
}
