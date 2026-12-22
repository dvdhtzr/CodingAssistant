// Explicit owner-local qualification only. Real built SPA and Kestrel, no intercepted
// APIs. Fixture producer is the test assembly over private stdin/stdout, not a web route.
import assert from 'node:assert/strict';
import { createInterface } from 'node:readline';
import { writeFile } from 'node:fs/promises';
import { chromium } from 'playwright';

const [base, project, reportFile] = process.argv.slice(2);
assert.match(base, /^http:\/\/127\.0\.0\.1:\d+$/);
const replies = createInterface({ input: process.stdin, crlfDelay: Infinity })[
  Symbol.asyncIterator
]();
async function command(action, extra = {}) {
  process.stdout.write(JSON.stringify({ action, ...extra }) + '\n');
  const reply = await replies.next();
  assert.equal(reply.done, false, 'Fixture process disconnected');
  return JSON.parse(reply.value);
}

const percentile = (samples, q) =>
  [...samples].sort((a, b) => a - b)[Math.ceil(samples.length * q) - 1];
const median = (values) => percentile(values, 0.5); // five samples per condition
const result = {
  classification: 'MODEL_FREE_REAL_HOST_BROWSER_FIXTURE',
  limits: {
    liveP95Ms: 1000,
    catchupMs: 5000,
    first100Ms: 2000,
    interactionP95Ms: 500,
    overheadPercent: 5,
    overheadFloorMs: 100,
  },
};
const browser = await chromium.launch();
const context = await browser.newContext({ viewport: { width: 1920, height: 1080 } });
const page = await context.newPage();
const live = () =>
  page
    .getByText('Live', { exact: true })
    .and(page.getByRole('status'))
    .waitFor({ timeout: 20_000 });
const cursor = (seq) =>
  page.waitForFunction(
    (n) => document.querySelector('footer')?.textContent.includes('Cursor #' + n + ' ·'),
    seq,
    { timeout: 20_000 },
  );
const ids = () =>
  page
    .locator('.event-seq')
    .evaluateAll((rows) => rows.map((row) => Number(row.textContent.slice(1))));
async function visibleAt(sequence) {
  await page.waitForFunction((n) => window.__ao1Visible?.[n] !== undefined, sequence, {
    timeout: 10_000,
  });
  return page.evaluate((n) => window.__ao1Visible[n], sequence);
}
async function allRows(expected) {
  const observed = [];
  for (let i = 0; i < Math.ceil(expected.length / 100); i++) {
    const current = await ids();
    observed.push(...current);
    if (i + 1 < Math.ceil(expected.length / 100)) {
      await page.getByRole('button', { name: 'Older', exact: true }).click();
      await page
        .getByText('Page ' + (i + 2) + ' / ' + Math.ceil(expected.length / 100), { exact: true })
        .waitFor();
    }
  }
  assert.deepEqual(
    observed,
    [...expected].reverse(),
    'Exact durable rows must appear once and in sequence',
  );
  await page.getByRole('button', { name: 'Return live' }).click();
}
try {
  await page.goto(base + '/observatory');
  await live();
  assert.equal(
    await page.getByRole('combobox', { name: 'Project', exact: true }).inputValue(),
    project,
  );
  await page.evaluate(() => {
    window.__ao1Visible = {};
    const record = () => {
      for (const row of document.querySelectorAll('.event-seq')) {
        const sequence = Number(row.textContent.slice(1));
        window.__ao1Visible[sequence] ??= Date.now();
      }
    };
    new MutationObserver(record).observe(document.body, {
      subtree: true,
      childList: true,
      characterData: true,
    });
    record();
  });
  const sequences = [],
    latency = [];
  for (let i = 0; i < 100; i++) {
    const { sequence, committedMs } = await command('append');
    sequences.push(sequence);
    latency.push(Math.max(0, (await visibleAt(sequence)) - committedMs));
  }
  result.live = { samples: latency, p95Ms: percentile(latency, 0.95), maxMs: Math.max(...latency) };
  console.error('AO1 live visibility p95: ' + result.live.p95Ms + ' ms');
  await cursor(sequences.at(-1));
  assert.deepEqual(await ids(), [...sequences].reverse());

  // A separate window/context must observe the same persisted history, without sharing
  // browser session or presentation state. Close it before timing the reconnect.
  const second = await browser.newContext({ viewport: { width: 1920, height: 1080 } });
  try {
    const window2 = await second.newPage();
    await window2.goto(base + '/observatory');
    await window2
      .getByText('Live', { exact: true })
      .and(window2.getByRole('status'))
      .waitFor({ timeout: 20_000 });
    assert.deepEqual(
      await window2
        .locator('.event-seq')
        .evaluateAll((rows) => rows.map((row) => Number(row.textContent.slice(1)))),
      [...sequences].reverse(),
    );
    await window2.getByRole('button', { name: 'Pause display' }).click();
    assert.equal(await page.getByRole('button', { name: 'Pause display' }).count(), 1);
  } finally {
    await second.close();
  }
  result.secondWindowIndependent = true;

  // Cut all browser networking, observe stale state, then fill the same project while offline.
  await context.setOffline(true);
  await page
    .getByText('Stale', { exact: true })
    .and(page.getByRole('status'))
    .waitFor({ timeout: 20_000 });
  const backlog = (await command('backlog')).sequences;
  const reconnectStarted = performance.now();
  await context.setOffline(false);
  await cursor(backlog.at(-1));
  await live();
  result.reconnect = { count: backlog.length, ms: performance.now() - reconnectStarted };
  await allRows([...sequences, ...backlog]);
  console.error('AO1 reconnect: ' + result.reconnect.ms.toFixed(1) + ' ms');

  // Warm browser and server, separate 10k project. The first full page can render before all
  // later cursor pages finish; measure first 100 separately from complete catch-up.
  const large = await command('large');
  const firstStarted = performance.now();
  await page.reload();
  await page.waitForFunction(
    () => document.querySelectorAll('.event-seq').length === 100,
    undefined,
    { timeout: 20_000 },
  );
  result.first100Ms = performance.now() - firstStarted;
  await cursor(large.sequences.at(-1));
  await live();
  assert.equal(
    await page.getByRole('combobox', { name: 'Project', exact: true }).inputValue(),
    large.projectId,
  );
  assert.deepEqual(await ids(), large.sequences.slice(-100).reverse());
  await page.getByText('10000 matching / 10000 retained in view', { exact: true }).waitFor();
  assert.equal(
    await page.evaluate(
      () =>
        document.documentElement.scrollHeight <= innerHeight &&
        document.documentElement.scrollWidth <= innerWidth,
    ),
    true,
  );
  const search = page.getByRole('textbox', { name: 'Search' });
  const actions = [];
  for (let i = 0; i < 20; i++) {
    const start = performance.now();
    const empty = i % 2 === 0;
    await search.fill(empty ? 'not-a-fixture-match' : '');
    await page
      .getByText(
        empty ? '0 matching / 10000 retained in view' : '10000 matching / 10000 retained in view',
        { exact: true },
      )
      .waitFor();
    actions.push(performance.now() - start);
  }
  result.interactions = { samples: actions, p95Ms: percentile(actions, 0.95) };

  // Return to the actual workload project; leave the Operational observer connected.
  await page.getByRole('combobox', { name: 'Project', exact: true }).selectOption(project);
  await live();
  await cursor(backlog.at(-1));
  await command('workload', { enabled: false });
  const warm = await command('workload', { enabled: true });
  await cursor(warm.lastSequence);
  await live();
  const off = [],
    on = [],
    workloadRequests = [];
  let readRequests = 0;
  page.on('request', (request) => {
    if (
      /\/api\/projects\/[^/]+\/(activity|inference-leases|agent-models)$/.test(
        new URL(request.url()).pathname,
      )
    )
      readRequests++;
  });
  for (let i = 0; i < 5; i++) {
    for (const enabled of i % 2 === 0 ? [false, true] : [true, false]) {
      const before = readRequests;
      const { ms, lastSequence } = await command('workload', { enabled });
      (enabled ? on : off).push(ms);
      if (enabled) {
        await cursor(lastSequence);
        await live();
        workloadRequests.push(readRequests - before);
      }
    }
  }
  const allowed = Math.max(100, median(off) * 0.05);
  result.overhead = {
    off,
    on,
    workloadRequests,
    matchedPreload: true,
    offMedianMs: median(off),
    onMedianMs: median(on),
    allowedMs: allowed,
    addedMs: median(on) - median(off),
  };

  result.gates = {
    live: result.live.p95Ms <= 1000,
    reconnect: result.reconnect.ms <= 5000,
    first100: result.first100Ms <= 2000,
    interaction: result.interactions.p95Ms <= 500,
    overhead: result.overhead.addedMs <= allowed,
  };
  result.passed = Object.values(result.gates).every(Boolean);
  assert.equal(result.passed, true, 'One or more quantitative AO1 budgets failed; inspect report');
} catch (error) {
  result.passed = false;
  result.error = String(error);
  console.error(error);
  process.exitCode = 1;
} finally {
  await writeFile(reportFile, JSON.stringify(result, null, 2) + '\n', { flag: 'wx' });
  await browser.close();
  await replies.return?.();
  process.stdin.destroy();
}
