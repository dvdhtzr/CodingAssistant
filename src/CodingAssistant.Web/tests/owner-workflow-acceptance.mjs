// Explicit owner-local qualification. Expected evidence comes from actual persisted
// source-only Host fixture workflows, not from fabricated browser responses.
import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { chromium } from 'playwright';

const [base, expectedFile, reportFile] = process.argv.slice(2);
assert.match(base, /^http:\/\/127\.0\.0\.1:\d+$/);
const expected = JSON.parse(await readFile(expectedFile, 'utf8'));
const report = {
  classification: 'MODEL_FREE_REAL_HOST_AO5_WORKFLOW',
  passed: false,
  executionEnabled: false,
  generatedSourceExecuted: false,
  handoffs: [],
  retries: [],
};
const browser = await chromium.launch();
const context = await browser.newContext({
  viewport: { width: 1920, height: 1080 },
  reducedMotion: 'reduce',
});
const page = await context.newPage();
const unexpected = [];
page.on('request', (request) => {
  const path = new URL(request.url()).pathname;
  if (
    path.startsWith('/api/') &&
    request.method() !== 'GET' &&
    path !== '/api/local-session' &&
    !path.startsWith('/api/activity-hub')
  )
    unexpected.push(path);
});
const workflow = page.getByRole('region', { name: 'Workflow Explorer' });
const inspector = page.getByRole('region', { name: 'Event inspector' });
const button = (sequence) => workflow.locator('[data-workflow-sequence="' + sequence + '"]');
const selected = (sequence) => button(sequence).getAttribute('aria-pressed');
const field = (name) =>
  inspector
    .locator('dl > div')
    .filter({ has: page.getByText(name, { exact: true }) })
    .locator('dd')
    .first();
const mode = async (name) => workflow.getByRole('button', { name, exact: true }).click();
async function selectProject(id) {
  await page.getByRole('combobox', { name: 'Project', exact: true }).selectOption(id);
  await page.getByRole('button', { name: 'Workflow', exact: true }).click();
}
const modes = ['Timeline', 'Flow diagram', 'Sequence diagram'];
async function verifyRenderedEdges(rows) {
  const bySequence = new Map(rows.map((row) => [row.sequence, row]));
  const rendered = await workflow.locator('[data-workflow-sequence]').evaluateAll((buttons) =>
    buttons.map((b) => ({
      sequence: Number(b.dataset.workflowSequence),
      from: b.dataset.workflowFrom,
      to: b.dataset.workflowTo,
      classification: b.dataset.workflowEdge,
    })),
  );
  assert.equal(new Set(rendered.map((row) => row.sequence)).size, rendered.length);
  for (const entry of rendered) {
    const actual = bySequence.get(entry.sequence);
    assert.ok(actual, 'Rendered event outside project evidence: ' + entry.sequence);
    if (!entry.classification) {
      assert.equal(entry.from, undefined);
      assert.equal(entry.to, undefined);
      continue;
    }
    assert.equal(entry.from, actual.actor);
    assert.equal(entry.to, actual.to);
    assert.ok(actual.referenceType && actual.referenceId);
    assert.equal(
      entry.classification,
      actual.origin === 'HostObservation' ? 'recorded-handoff' : 'recorded-proposal',
    );
  }
  return rendered.filter((row) => row.classification).length;
}
try {
  await page.goto(base + '/observatory');
  await page
    .getByRole('combobox', { name: 'Project', exact: true })
    .locator('option[value="' + expected.project + '"]')
    .waitFor({ state: 'attached' });
  await selectProject(expected.project);
  for (const edge of expected.handoffs) {
    for (const name of modes) {
      await mode(name);
      await button(edge.sequence).waitFor();
      assert.equal(await button(edge.sequence).getAttribute('data-workflow-from'), edge.from);
      assert.equal(await button(edge.sequence).getAttribute('data-workflow-to'), edge.to);
      assert.equal(
        await button(edge.sequence).getAttribute('data-workflow-edge'),
        edge.classification,
      );
      if (name === 'Sequence diagram')
        assert.equal(
          await workflow.locator('[data-workflow-recipient="' + edge.sequence + '"]').count(),
          1,
        );
      await button(edge.sequence).click();
      assert.equal(await selected(edge.sequence), 'true');
      assert.equal(await field('Sequence').textContent(), String(edge.sequence));
      assert.equal(await field('Reference ID').textContent(), edge.referenceId);
      assert.equal(await field('Reference type').textContent(), edge.referenceType);
      assert.equal(await field('Actor').textContent(), edge.from);
      assert.equal(await field('Recipient').textContent(), edge.to);
    }
    report.handoffs.push(edge.sequence);
  }
  const final = expected.handoffs.at(-1).sequence;
  const edgesByMode = [];
  for (const name of modes) {
    await mode(name);
    edgesByMode.push(await verifyRenderedEdges(expected.projectRows));
  }
  assert.ok(edgesByMode[0] >= expected.handoffs.length);
  assert.ok(edgesByMode.every((count) => count === edgesByMode[0]));
  report.renderedEdges = edgesByMode[0];
  for (const name of modes) {
    await mode(name);
    assert.equal(await selected(final), 'true');
    assert.equal(await field('Sequence').textContent(), String(final));
  }
  await page.getByRole('button', { name: 'Live', exact: true }).click();
  assert.equal(await field('Sequence').textContent(), String(final));
  await page.getByRole('button', { name: 'Workflow', exact: true }).click();
  assert.equal(await selected(final), 'true');

  await selectProject(expected.retryProject);
  const stopped = expected.stoppedSequence;
  await button(stopped).waitFor();
  assert.equal(await button(final).count(), 0);
  await button(stopped).focus();
  await page.keyboard.press('Enter');
  for (const name of modes) {
    await mode(name);
    assert.equal(await selected(stopped), 'true');
    assert.equal(await field('Sequence').textContent(), String(stopped));
    assert.equal(await field('Observed stage').textContent(), 'InvocationStopped');
    await verifyRenderedEdges(expected.retryRows);
    for (const step of expected.retry) {
      assert.match(await button(step.sequence).textContent(), new RegExp(step.stage));
      assert.equal(await button(step.sequence).getAttribute('data-workflow-edge'), null);
    }
  }
  report.retries = expected.retry;
  await page.getByRole('button', { name: 'Debugger', exact: true }).click();
  assert.equal(await field('Sequence').textContent(), String(stopped));
  await page.getByRole('button', { name: 'Workflow', exact: true }).click();
  await page.getByRole('button', { name: 'Maximize inspector', exact: true }).click();
  assert.equal(await workflow.isVisible(), false);
  await page.getByRole('button', { name: 'Restore inspector', exact: true }).click();
  assert.equal(await workflow.isVisible(), true);
  await page.getByRole('button', { name: 'Maximize inspector', exact: true }).click();
  await page.reload();
  await page.getByRole('button', { name: 'Restore inspector', exact: true }).waitFor();
  await page.getByRole('button', { name: 'Restore inspector', exact: true }).click();
  report.layoutPersisted = true;

  const firstStarted = performance.now();
  await selectProject(expected.largeProject);
  await page.waitForFunction(
    () => document.querySelectorAll('[data-workflow-sequence]').length === 100,
    undefined,
    { timeout: 20_000 },
  );
  report.first100Ms = performance.now() - firstStarted;
  assert.ok(report.first100Ms <= 2000, 'AO5 first 100 events exceeds 2s');

  await page.waitForFunction(
    (sequence) =>
      document.querySelector('footer')?.textContent.includes('Cursor #' + sequence + ' ·'),
    expected.largeLastSequence,
    { timeout: 30_000 },
  );
  await workflow.getByText('10000 recorded events', { exact: true }).waitFor();
  const actions = [];
  for (let i = 0; i < 20; i++) {
    const name = modes[i % modes.length];
    const start = performance.now();
    await mode(name);
    await workflow
      .getByRole('button', { name, exact: true })
      .getAttribute('aria-pressed')
      .then((value) => assert.equal(value, 'true'));
    assert.equal(await workflow.locator('[data-workflow-sequence]').count(), 100);
    actions.push(performance.now() - start);
    assert.equal(
      await page.evaluate(
        () =>
          document.documentElement.scrollHeight <= innerHeight &&
          document.documentElement.scrollWidth <= innerWidth,
      ),
      true,
    );
  }
  report.interactions = { samples: actions, p95Ms: [...actions].sort((a, b) => a - b)[18] };
  assert.ok(report.interactions.p95Ms <= 500, 'AO5 view-switch p95 exceeds 500 ms');
  assert.equal(await workflow.locator('[data-workflow-edge]').count(), 0);
  await workflow.getByRole('combobox', { name: 'Workflow actor' }).selectOption('QaEngineer');
  await workflow.getByText('0 recorded events', { exact: true }).waitFor();
  assert.equal(await workflow.locator('[data-workflow-sequence]').count(), 0);
  await workflow.getByRole('combobox', { name: 'Workflow actor' }).selectOption('Host');
  await workflow.getByText('10000 recorded events', { exact: true }).waitFor();
  assert.equal(await workflow.locator('[data-workflow-sequence]').count(), 100);
  await workflow.getByRole('combobox', { name: 'Workflow actor' }).selectOption('');
  await page.getByRole('button', { name: 'Pause display' }).click();
  await workflow.getByRole('button', { name: 'Older workflow events' }).click();
  assert.equal(await workflow.locator('[data-workflow-sequence]').count(), 100);
  await page.getByRole('button', { name: 'Return live' }).click();
  assert.deepEqual(unexpected, []);
  report.projectIsolation = true;
  report.keyboard = true;
  report.reducedMotion = true;
  report.boundedWindow = true;
  report.noMutationRequests = true;
  report.passed = true;
} catch (error) {
  report.error = String(error);
  console.error(error);
  process.exitCode = 1;
} finally {
  await writeFile(reportFile, JSON.stringify(report, null, 2) + '\n', { flag: 'wx' });
  await browser.close();
}
