// The Observatory is a destination in the one shell now, not a second bundle in another
// tab. These tests hold it to that, and hold the inference readback to saying only what
// the host actually recorded.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import { A, delivery, install, savedRun, serve, watch } from '../scripts/ui-fixtures.mjs';

const time = '2026-12-24T20:14:12Z';
const leaseId = 'b'.repeat(32);
const invocationId = 'c'.repeat(32);

// One round the provider answered, with the counts and durations Ollama reports.
const roundStarted = {
  sequence: 1,
  // Without an `operation` field the host only records these for the Software Engineer.
  actor: 'SoftwareEngineer',
  kind: 'ObservatoryInvocationObserved',
  category: 'Engineering',
  label: 'Round started',
  origin: 'HostObservation',
  createdUtc: time,
  model: 'fixture:7b',
  referenceType: 'ObservatoryInvocation',
  referenceId: invocationId,
  payload: {
    schemaVersion: 1,
    stage: 'RoundStarted',
    round: 3,
    attempt: 1,
    leaseId,
    hostMessageCount: 7,
    contextManifest: {
      planSha256: 'a'.repeat(64),
      specificationSha256: 'b'.repeat(64),
      architectureSha256: 'c'.repeat(64),
      launchPreparation: false,
      perFileLimit: 12000,
      totalBudget: 14000,
      categories: [
        'Objective',
        'ApprovedSpecification',
        'ApprovedArchitecture',
        'ApprovedPlan',
        'AssignedTask',
        'IntegrationRequirement',
        'PriorSource',
      ],
      sourceFiles: [
        {
          sha256: 'd'.repeat(64),
          originalCharacters: 16000,
          includedCharacters: 12000,
          reason: 'PerFileLimit',
        },
      ],
    },
  },
};

async function withPane(run) {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage({ viewport: { width: 1500, height: 1000 } });
    watch(page);
    page.setDefaultTimeout(8000);
    const writes = [];
    await install(page, { view: 'home', run: savedRun, delivery: delivery() }, (suffix) => {
      writes.push(suffix);
      return undefined;
    });
    // The fixture leaves the Observatory off, as a Host may; these tests are about the
    // pane, so they turn it on and nothing else.
    await page.route('**/api/features', (route) =>
      route.fulfill({
        json: {
          knowledgeEnabled: false,
          mcpFixtureEnabled: false,
          observatoryEnabled: true,
          observatoryRoleCoverageEnabled: false,
          observatoryProtectedCaptureEnabled: false,
          documentationFetchEnabled: false,
        },
      }),
    );
    await page.route('**/api/projects/' + A + '/activity**', (route) => {
      const after = Number(new URL(route.request().url()).searchParams.get('after')) || 0;
      const events = [roundStarted].filter((e) => e.sequence > after);
      route.fulfill({
        json: { events, nextAfter: events.length ? events.at(-1).sequence : after },
      });
    });
    await page.route('**/api/projects/' + A + '/observatory/live-rounds**', (route) =>
      route.fulfill({ json: { rounds: [] } }),
    );
    await run(page, url, writes);
  } finally {
    await browser.close();
    server.close();
  }
}

test('the Observatory opens inside the shell, keeping the rail, inspector and session log', async () => {
  await withPane(async (page, url, writes) => {
    await page.goto(url + '#project=' + A + '&view=observatory');
    await page.getByRole('region', { name: 'Inference Observatory' }).waitFor();
    // The shell's own regions are still there: this is not a second page.
    await page.getByRole('navigation', { name: 'Project workspace' }).waitFor();
    await page.getByRole('region', { name: 'Diagnostic console' }).waitFor();
    await page.getByRole('region', { name: 'Session log' }).waitFor();
    // The standalone bundle's topbar and project picker stay behind: the shell owns both.
    assert.equal(await page.getByRole('heading', { name: 'Agent Observatory' }).count(), 0);
    // By the selector the page actually uses: an id it never had would pass this
    // whatever the shell drew.
    assert.equal(
      await page.locator('.obs-pane select[aria-labelledby="observatory-project-label"]').count(),
      0,
    );
    assert.deepEqual(writes, [], 'opening the Observatory dispatched work');
  });
});

test('the Observatory pane cannot restyle the shell around it', async () => {
  await withPane(async (page, url) => {
    await page.goto(url + '#project=' + A + '&view=observatory');
    await page.getByRole('region', { name: 'Inference Observatory' }).waitFor();
    // observatory.css carried page-level resets. Scoped to .obs-pane, they must not reach
    // the shell: the rail keeps the product's own base size and the theme still switches.
    const railSize = await page
      .getByRole('navigation', { name: 'Project workspace' })
      .evaluate((el) => getComputedStyle(el).fontSize);
    assert.notEqual(railSize, '13px', 'the pane leaked its base font size into the rail');
    const read = () =>
      page.evaluate(() => getComputedStyle(document.documentElement).backgroundColor);
    const before = await read();
    await page.getByRole('button', { name: /theme/ }).click();
    const after = await read();
    assert.notEqual(before, after, 'the theme no longer switches');
  });
});

test('a selected round reports what was recorded and marks the rest unavailable', async () => {
  await withPane(async (page, url, writes) => {
    await page.goto(url + '#project=' + A + '&view=observatory');
    // The event row in the feed, which names the recorded stage, not the agent card.
    const row = page.locator('.obs-pane .event').filter({ hasText: 'RoundStarted' }).first();
    await row.click();
    const readback = page.getByRole('region', { name: 'Inference round readback' });
    await readback.waitFor();

    const fact = (name) =>
      readback.locator('.round-section dl div').filter({ hasText: name }).first();
    // Recorded facts are shown as recorded.
    assert.match(await fact('Context categories').innerText(), /OBSERVED/);
    assert.match(await fact('Truncated material').innerText(), /1 file cut/);
    assert.match(await fact('Truncated material').innerText(), /per-file limit/);
    // The budget is in characters and says so, and is never called a token count.
    assert.match(await fact('Characters included').innerText(), /DERIVED/);
    assert.match(await fact('Characters included').innerText(), /not tokens/i);

    // What the browser is not told is marked unavailable, with no number beside it.
    for (const [name, status] of [
      ['Temperature', 'UNAVAILABLE'],
      ['Model context window', 'UNAVAILABLE'],
      ['Internal attention weights', 'UNAVAILABLE'],
      ['Quantization', 'UNAVAILABLE'],
      ['Distillation', 'UNAVAILABLE'],
      ['Model confidence', 'UNAVAILABLE'],
      ['Queue wait', 'UNAVAILABLE'],
      ['Fine-tuning', 'NOT APPLICABLE'],
      ['Claim grounding', 'REQUIRES VERIFICATION'],
    ])
      assert.match(await fact(name).innerText(), new RegExp(status), name + ' is mislabelled');

    // This round retrieved nothing, and says so instead of showing an invented score.
    assert.match(await fact('Retrieved passages').innerText(), /Not used/);
    assert.match(await fact('Retrieved passages').innerText(), /NOT APPLICABLE/);

    // No token count is claimed for a round the provider never counted.
    const tokens = await fact('Input tokens').innerText();
    assert.match(tokens, /UNAVAILABLE/);
    assert.ok(!/\d/.test(tokens.replace(/Input tokens/, '')), 'a token count was invented');
    assert.deepEqual(writes, [], 'reading a round dispatched work');
  });
});
