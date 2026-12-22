import assert from 'node:assert/strict';
import { readFile, writeFile } from 'node:fs/promises';
import { chromium } from 'playwright';

const [base, input, report] = process.argv.slice(2);
assert.match(base, /^http:\/\/127\.0\.0\.1:\d+$/);
const expected = JSON.parse(await readFile(input, 'utf8'));
for (const name of ['project', 'invocation', 'runId', 'jobId', 'leaseId'])
  assert.match(expected[name], /^[a-f0-9]{32}$/);
assert.match(expected.digest, /^[a-f0-9]{64}$/);
const browser = await chromium.launch();
try {
  const context = await browser.newContext({ viewport: { width: 1920, height: 1080 } });
  const page = await context.newPage();
  async function selectProject() {
    const select = page.getByRole('combobox', { name: 'Project', exact: true });
    await select.locator('option[value="' + expected.project + '"]').waitFor({ state: 'attached' });
    await select.selectOption(expected.project);
    await page
      .getByRole('status')
      .and(page.getByText('Live', { exact: true }))
      .waitFor({ timeout: 20_000 });
  }
  async function verifyInspector() {
    const inspector = page.getByRole('region', { name: 'Event inspector' });
    const field = (name) =>
      inspector
        .locator('dl > div')
        .filter({ has: page.getByText(name, { exact: true }) })
        .locator('dd');
    await field('Invocation ID').waitFor();
    for (const [name, value] of Object.entries({
      Sequence: expected.sequence,
      Actor: 'SoftwareEngineer',
      'Invocation ID': expected.invocation,
      'Explicit run ID': expected.runId,
      'Assigned work item': 'notes-page',
      'Durable job ID': expected.jobId,
      'Linked lease ID': expected.leaseId,
      'Model round': expected.round,
      Model: expected.model,
      'Observed stage': 'ProviderObserved',
    }))
      assert.equal(await field(name).textContent(), String(value), name);
    const provider = page.getByRole('region', { name: 'Local provider metadata' });
    const completion = expected.provider.completion;
    for (const [name, value] of Object.entries({
      'Request bytes (UTF-8)': expected.provider.requestBytes,
      'Transport outcome': expected.provider.outcome,
      'HTTP status': expected.provider.httpStatus,
      done: completion.done,
      done_reason: completion.doneReason,
      prompt_eval_count: completion.promptEvalCount,
      eval_count: completion.evalCount,
      'total_duration (ns)': completion.totalDuration,
      'load_duration (ns)': completion.loadDuration,
      'prompt_eval_duration (ns)': completion.promptEvalDuration,
      'eval_duration (ns)': completion.evalDuration,
    })) {
      const cell = provider
        .locator('dl > div')
        .filter({ has: page.getByText(name, { exact: true }) })
        .locator('dd');
      assert.equal(await cell.textContent(), value == null ? 'Unavailable' : String(value), name);
    }
    assert.deepEqual(
      await provider.locator('ol li').allTextContents(),
      expected.provider.messages.map((m) => m.role + ' · ' + m.characters + ' characters'),
    );
  }
  await page.goto(base + '/observatory');
  await selectProject();
  await page.getByRole('button', { name: 'Debugger', exact: true }).click();
  const debuggerPanel = page.getByRole('region', { name: 'Agent debugger' });
  await debuggerPanel
    .getByRole('button', { name: new RegExp('#' + expected.sequence + ' · ProviderObserved') })
    .click({ timeout: 20_000 });
  await verifyInspector();
  await page.reload();
  await selectProject();
  await page.getByRole('button', { name: 'History', exact: true }).click();
  const history = page.getByRole('region', { name: 'Persistent invocation history' });
  await history.getByRole('textbox', { name: 'Invocation ID prefix' }).fill(expected.invocation);
  await history.getByRole('button', { name: 'Read history' }).click();
  await history.getByRole('button', { name: new RegExp(expected.invocation) }).click();
  await history
    .getByRole('button', { name: new RegExp('#' + expected.sequence + ' · ProviderObserved') })
    .click();
  await verifyInspector();
  let protectedReadback = false;
  if (expected.protectedLevel && expected.protectedLevel !== 'Operational') {
    assert.match(expected.captureId, /^[a-f0-9]{32}$/);
    await page.getByRole('button', { name: 'Recording', exact: true }).click();
    const panel = page.getByRole('region', { name: 'Protected content inspector' });
    await panel.getByLabel('Exact invocation ID').fill(expected.invocation);
    await panel.getByRole('button', { name: 'Read capture metadata' }).click();
    await panel.getByRole('button').filter({ hasText: expected.captureId }).click();
    const detail = page.getByRole('region', { name: 'Protected capture detail' });
    await detail.locator('pre').waitFor();
    // Compare the exact selected scope, but never serialize text to reports, screenshots or errors.
    assert.equal(
      await detail.getByRole('heading').textContent(),
      'Response · round ' + expected.round,
    );
    await detail.getByRole('button', { name: 'Close protected content' }).click();
    assert.equal(await detail.count(), 0);
    protectedReadback = true;
  }
  // No runtime IDs, prompts, response text, screenshots, credentials or generated source in the report.
  await writeFile(
    report,
    JSON.stringify(
      {
        passed: true,
        model: expected.model,
        digest: expected.digest,
        sourceOutcome: expected.state,
        terminal: expected.terminal,
        doneReason: expected.provider.completion.doneReason,
        promptEvalCount: expected.provider.completion.promptEvalCount,
        evalCount: expected.provider.completion.evalCount,
        debuggerCorrelation: true,
        historyAfterRefreshCorrelation: true,
        protectedReadback,
      },
      null,
      2,
    ),
  );
} finally {
  await browser.close();
}
