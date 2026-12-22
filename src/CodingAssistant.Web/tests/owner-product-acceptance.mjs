// Built product, actual loopback Host and isolated persisted fixture records; no intercepted API responses.
import assert from 'node:assert/strict';
import { writeFile, readFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { dirname, join } from 'node:path';
import { chromium } from 'playwright';

const [base, reportPath] = process.argv.slice(2);
assert.match(base, /^http:\/\/127\.0\.0\.1:\d+$/);
const fixtureToken = process.env.CA_V9_FIXTURE_TOKEN;
assert.match(fixtureToken, /^[a-f0-9]{64}$/);
const browser = await chromium.launch();
const context = await browser.newContext({
  viewport: { width: 1440, height: 900 },
  reducedMotion: 'reduce',
  acceptDownloads: true,
});
const page = await context.newPage();
page.setDefaultTimeout(30_000);
const report = {
  classification: 'MODEL_FREE_REAL_HOST_V9_PRODUCT',
  passed: false,
  generatedSourceExecuted: false,
  executionEnabled: false,
};
report.guidedInteraction = {
  scope:
    'Ordinary discovery through independent reviews; excludes fixture setup, optional evidence inspection and deliberate navigation regressions',
  actions: [],
};
const requests = [];
const errors = [];
let phase = 'initial connection';
function step(name) {
  phase = name;
  console.log('V9 product: ' + name);
}
page.on('pageerror', (error) => errors.push(error.name));
page.on('request', (request) => {
  const url = new URL(request.url());
  if (url.pathname.startsWith('/api/'))
    requests.push({
      method: request.method(),
      path: url.pathname,
      queryToken: url.searchParams.has('access_token'),
    });
});
const main = page.getByRole('main', { name: 'Project workroom' });
const button = (name, scope = main) => scope.getByRole('button', { name, exact: true });
async function journeyClick(control, label, kind) {
  await control.waitFor({ state: 'visible' });
  // Record the actual displayed primary choices at the time of the deliberate action.
  const primaryChoices = await main.locator('button.primary:visible:enabled').allTextContents();
  const isPrimary = await control.evaluate((el) => el.classList.contains('primary'));
  await control.click();
  report.guidedInteraction.actions.push({ label, kind, primaryChoices, isPrimary });
}
const nav = (name) => ({
  click: async () => {
    if (!['Conversation', 'Engineering Floor', 'Source & quality'].includes(name))
      await page.getByRole('button', { name: 'Resources', exact: true }).click();
    await page
      .getByRole('navigation', { name: 'Project workspace' })
      .getByRole('button', { name, exact: true })
      .click();
  },
});
const projects = page.getByRole('navigation', { name: 'Saved projects' });
async function chooseProject(name) {
  await page.getByRole('button', { name: /^Projects ·/ }).click();
  await projects.getByRole('button', { name, exact: true }).click();
}
async function connect() {
  const manual = page.getByLabel('Configured owner token');
  await Promise.race([
    page.getByRole('button', { name: /New project/ }).waitFor(),
    manual.waitFor(),
  ]);
  if (await manual.isVisible()) {
    await manual.fill(fixtureToken);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
  }
  // A real fresh Host has an empty, zero-height saved-project navigation.
  // The New project control only exists after authenticated startup/readback.
  await page.getByRole('button', { name: /New project/ }).waitFor({ state: 'visible' });
  await page.locator('nav[aria-label="Saved projects"]').waitFor({ state: 'attached' });
}
async function create(title, objective) {
  await page.getByRole('button', { name: /New project/ }).click();
  await page.getByLabel('Project objective').fill(objective);
  await page.getByLabel(/Project name/).fill(title);
  await button('Create project').click();
  await main.getByRole('heading', { name: title, exact: true }).waitFor();
  const id = new URLSearchParams(new URL(page.url()).hash.slice(1)).get('project');
  assert.match(id, /^[a-f0-9]{32}$/);
  return id;
}
async function get(path, expected = 200) {
  const response = await context.request.get(base + path, {
    headers: { Authorization: 'Bearer ' + fixtureToken },
  });
  assert.equal(response.status(), expected, path);
  return expected === 200 ? response.json() : null;
}
async function noOverflow() {
  assert.equal(
    await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1),
    true,
  );
}
async function readUntil(path, predicate) {
  for (let i = 0; i < 120; i++) {
    const value = await get(path);
    if (predicate(value)) return value;
    await new Promise((resolve) => setTimeout(resolve, 250));
  }
  throw Error('Timed out waiting for persisted state: ' + path);
}
try {
  await page.goto(base + '/');
  await connect();
  await page.getByRole('button', { name: /^Projects ·/ }).click();
  await page.getByText('No saved projects.', { exact: true }).waitFor();
  await page.getByRole('button', { name: /^Projects ·/ }).click();
  assert.deepEqual(await get('/api/projects?limit=100'), []);
  step('create and reopen two isolated projects');
  const a = await create('V9 Browser Notes', 'Build a small static notes page for one owner.');
  const b = await create('V9 Browser Isolation', 'Separate fixture objective, never in Notes.');
  assert.notEqual(a, b);
  report.projectId = a;
  report.deletedProjectId = b;
  await chooseProject('V9 Browser Notes');
  await main.getByRole('heading', { name: 'V9 Browser Notes', exact: true }).waitFor();
  assert.equal(
    await main.getByText('Separate fixture objective, never in Notes.', { exact: true }).count(),
    0,
  );
  await page.reload();
  await connect();
  await main.getByRole('heading', { name: 'V9 Browser Notes', exact: true }).waitFor();
  assert.equal(
    (await get('/api/projects/' + a)).objective,
    'Build a small static notes page for one owner.',
  );
  report.projectIsolation = true;
  const url = '/api/projects/' + a;
  step('discovery and saved conversation');
  await button('Begin discovery').waitFor();
  assert.equal(new URLSearchParams(new URL(page.url()).hash.slice(1)).get('view'), 'journey');
  report.guidedSavedProjectLanding = true;
  await journeyClick(button('Begin discovery'), 'Begin discovery', 'inference-request');
  const composer = main.locator('.answer-composer');
  await composer.waitFor();
  await composer.getByLabel('First option', { exact: true }).check();
  await composer.locator('textarea').fill('Just me, on my laptop.');
  await nav('Activity').click();
  await nav('Conversation').click();
  assert.equal(await composer.locator('textarea').inputValue(), 'Just me, on my laptop.');
  // The real ScriptedChat fixture reports not-ready until the Host's
  // repeated-question fallback or final-answer boundary. Do not invent readiness.
  let interview = await get(url + '/interview');
  await journeyClick(button('Send answer'), 'Send answer', 'owner-answer');
  const answers = [
    'One local laptop, offline.',
    'Search by note title and text.',
    'Keep committed edits.',
    'Export plain text.',
    'Keep a simple local workflow.',
  ];
  for (let i = 0; i < 12; i++) {
    const previous = interview.lastSequence;
    interview = await readUntil(url + '/interview', (v) => v.lastSequence > previous);
    if (interview.readyForSpecification) break;
    const last = interview.messages.at(-1);
    await main
      .locator('.conversation > article.message.assistant')
      .getByText(last.content, { exact: true })
      .waitFor();
    await composer.locator('textarea').fill(answers[i % answers.length]);
    await journeyClick(
      button(interview.nextTurnIsFinalAnswer ? 'Save final answer' : 'Send answer'),
      interview.nextTurnIsFinalAnswer ? 'Save final answer' : 'Send answer',
      'owner-answer',
    );
  }
  if (!interview.readyForSpecification) {
    const previous = interview.lastSequence;
    interview = await readUntil(
      url + '/interview',
      (v) => v.lastSequence > previous && v.readyForSpecification,
    );
  }
  assert.equal(interview.readyForSpecification, true);
  step('inspect and approve exact specification');
  await journeyClick(button('Draft specification'), 'Draft specification', 'inference-request');
  const drafted = await readUntil(url + '/interview', (v) => v.specification?.status === 'Draft');
  await main.getByText('Exact specification binding', { exact: true }).click();
  await main.getByText(drafted.specification.sha256, { exact: true }).waitFor();
  report.specificationSha256 = drafted.specification.sha256;
  await journeyClick(button('Approve specification'), 'Approve specification', 'exact-approval');
  await page.waitForURL('**#project=' + a + '&view=planning');
  await main
    .getByRole('heading', { name: 'Architecture & implementation plan', exact: true })
    .waitFor();
  report.directSpecificationContinuation = true;
  assert.equal((await get(url + '/interview')).specification.status, 'Approved');
  report.discoveryAndSpecification = true;
  step('architecture recommendations and approvals');
  for (const topic of ['technology-stack', 'architecture-style']) {
    const card = main.locator('#review-' + topic);
    await journeyClick(
      button('Request recommendation', card),
      'Request recommendation: ' + topic,
      'inference-request',
    );
    const proposed = await readUntil(url + '/architecture-decisions', (v) =>
      v.decisions?.some((d) => d.topic === topic && d.status === 'Proposed'),
    );
    const exact = proposed.decisions.find((d) => d.topic === topic);
    await card.getByText('Exact proposal binding', { exact: true }).click();
    await card.getByText(exact.proposalSha256, { exact: true }).waitFor();
    await journeyClick(
      button('Approve architecture choice', card),
      'Approve architecture choice: ' + topic,
      'exact-approval',
    );
    await main
      .getByRole('navigation', { name: 'Planning decisions' })
      .locator('[data-decision-id="' + topic + '"]')
      .getByText('Approved', { exact: true })
      .waitFor();
    await main
      .locator('#review-' + (topic === 'technology-stack' ? 'architecture-style' : 'plan'))
      .waitFor();
    assert.equal(await card.isVisible(), false);
  }
  step('implementation plan approval');
  await journeyClick(
    button('Generate implementation plan'),
    'Generate implementation plan',
    'inference-request',
  );
  const proposedPlan = await readUntil(
    url + '/implementation-plan',
    (v) => v.plan?.status === 'Proposed',
  );
  await main.getByText('Exact plan binding', { exact: true }).click();
  await main.getByText('Plan: ' + proposedPlan.plan.planSha256, { exact: true }).waitFor();
  await journeyClick(
    button('Approve implementation plan'),
    'Approve implementation plan',
    'exact-approval',
  );
  await page.waitForURL('**#project=' + a + '&view=engineering');
  await button('Start source-only engineering').waitFor();
  report.directPlanContinuation = true;
  const plan = (await get(url + '/implementation-plan')).plan;
  assert.equal(plan.status, 'Approved');
  report.planSha256 = plan.planSha256;
  report.approvedPlanning = true;
  step('source-only engineering');
  await journeyClick(
    button('Start source-only engineering'),
    'Start source-only engineering',
    'authorization-presentation',
  );
  await journeyClick(button('Confirm start'), 'Confirm start', 'exact-authorization');
  const saved = await readUntil(
    url + '/engineering-runs/latest',
    (v) => v.snapshot?.run?.state === 'Generated',
  );
  report.runId = saved.snapshot.run.id;
  const file = saved.snapshot.files.find((x) => x.path === 'index.html');
  assert.ok(file);
  report.fileSha256 = file.sha256;
  assert.equal(createHash('sha256').update(file.content, 'utf8').digest('hex'), file.sha256);
  await page.waitForURL('**#project=' + a + '&view=floor');
  const admittedFloor = main.getByRole('region', { name: 'Engineering Floor' });
  await admittedFloor.locator('.ef-station').last().waitFor();
  report.directFloorContinuation = true;
  await admittedFloor.getByRole('button', { name: 'Engineering controls' }).click();
  await main.getByRole('heading', { name: 'Latest run · Generated', exact: true }).waitFor();
  await main.getByText('Inspect engineering board', { exact: true }).click();
  await button('Freeze displayed run').click();
  await button('Return to live readback').click();
  step('source, Atlas and unverified ZIP');
  await nav('Engineering Floor').click();
  const journey = main.getByRole('region', { name: 'Guided engineering journey' });
  await journey
    .getByRole('button', { name: 'Continue to Independent review', exact: true })
    .waitFor();
  assert.equal(new URLSearchParams(new URL(page.url()).hash.slice(1)).get('view'), 'floor');
  await journeyClick(
    journey.getByRole('button', { name: 'Continue to Independent review', exact: true }),
    'Continue to Independent review',
    'contextual-navigation',
  );
  report.guidedReviewContinuation = true;
  await main.getByText('Inspect saved source and ZIP export', { exact: true }).click();
  await main.locator('.source-code').waitFor();
  assert.equal(await main.locator('.source-code').textContent(), file.content);
  assert.equal(await main.locator('.source-code script,.source-code iframe').count(), 0);
  await main
    .getByText('Explore Code Atlas and retained graph checkpoints', { exact: true })
    .click();
  await main.getByRole('heading', { name: 'Code Atlas', exact: true }).waitFor();
  await main.getByText('Committed source changes', { exact: true }).waitFor();
  const downloadPromise = page.waitForEvent('download');
  await button('Download source ZIP').click();
  const download = await downloadPromise;
  assert.match(
    download.suggestedFilename(),
    new RegExp(report.runId + '-source-unverified\\.zip$'),
  );
  const zip = await readFile(await download.path());
  assert.equal(zip.subarray(0, 4).toString('hex'), '504b0304');
  report.zipSha256 = createHash('sha256').update(zip).digest('hex');
  await writeFile(join(dirname(reportPath), 'v9-product-source.zip'), zip, { flag: 'wx' });
  report.sourceAndAtlas = true;
  step('independent Lead and QA reviews');
  for (const kind of ['Lead', 'QA']) {
    await journeyClick(
      button('Start independent ' + kind + ' review'),
      'Start independent ' + kind + ' review',
      'authorization-presentation',
    );
    await journeyClick(button('Confirm start'), 'Confirm start', 'exact-authorization');
    const review = await readUntil(
      url + '/' + kind.toLowerCase() + '-reviews/latest',
      (v) => v.snapshot?.state === 'Reviewed',
    );
    report[kind.toLowerCase() + 'ReviewId'] = review.snapshot.id;
    const title = kind === 'Lead' ? 'Lead Software Engineer' : 'QA Engineer';
    await main.getByRole('heading', { name: title + ' · Reviewed', exact: true }).waitFor();
  }
  const delivery = await get(url + '/delivery-evidence');
  for (const key of ['verified', 'executionEnabled', 'productAccepted', 'deliveryAllowed'])
    assert.equal(delivery[key], false);
  await main
    .getByText(
      'Product acceptance and delivery remain unavailable. Static evidence is not a successful build or functional test.',
      { exact: true },
    )
    .waitFor();
  await nav('Engineering Floor').click();
  const floor = main.getByRole('region', { name: 'Engineering Floor' });
  await floor.locator('.ef-station').last().waitFor();
  assert.equal(await floor.locator('.ef-station').count(), 6);
  await floor.locator('.ef-station').first().click();
  await page
    .getByRole('complementary', { name: 'Contextual inspector' })
    .getByRole('heading', { name: 'Product Owner', exact: true })
    .waitFor();
  report.floorStationInspection = true;
  report.independentReviews = true;
  report.guidedInteraction.counts = Object.fromEntries(
    [...new Set(report.guidedInteraction.actions.map((a) => a.kind))].map((kind) => [
      kind,
      report.guidedInteraction.actions.filter((a) => a.kind === kind).length,
    ]),
  );
  assert.equal(report.guidedInteraction.counts['exact-approval'], 4);
  assert.equal(report.guidedInteraction.counts['exact-authorization'], 3);
  assert.equal(report.guidedInteraction.counts['contextual-navigation'], 1);
  step('exact Observatory invocation handoff');
  await nav('Activity').click();
  await main.getByRole('heading', { name: 'Activity history', exact: true }).waitFor();
  await button('Inspect invocation history').click();
  await main
    .getByRole('button', { name: 'Inspect saved observations', exact: true })
    .first()
    .waitFor();
  await main
    .getByRole('button', { name: 'Inspect saved observations', exact: true })
    .first()
    .click();
  await main.getByRole('heading', { name: /Saved observations at watermark/ }).waitFor();
  const link = main.getByRole('link', { name: /Open in Observatory/ }).first();
  const href = await link.getAttribute('href');
  assert.match(
    href,
    new RegExp('^/observatory\\?project=' + a + '&view=history&invocation=[a-f0-9]{32}$'),
  );
  report.observatoryLink = href;
  const invocation = new URL(href, base).searchParams.get('invocation');
  const popupPromise = context.waitForEvent('page');
  await link.click();
  const observer = await popupPromise;
  try {
    await observer.getByRole('heading', { name: 'Agent Observatory', exact: true }).waitFor();
    const selector = observer.getByRole('combobox', { name: 'Project', exact: true });
    await observer.waitForFunction(
      (id) => document.querySelector('[aria-labelledby="observatory-project-label"]')?.value === id,
      a,
    );
    assert.equal(await selector.inputValue(), a);
    const history = observer.getByRole('region', { name: 'Persistent invocation history' });
    assert.equal(await history.getByLabel('Invocation ID prefix').inputValue(), invocation);
    await history.getByRole('button', { name: 'Read history', exact: true }).click();
    await history.getByRole('button', { name: new RegExp('^' + invocation) }).click();
    const detail = history.getByRole('region', { name: 'Persisted invocation observations' });
    await detail.locator('.debug-step').first().click();
    assert.equal(
      await observer
        .getByRole('link', { name: 'Return to project studio', exact: true })
        .getAttribute('href'),
      '/#project=' + a + '&view=activity',
    );
    report.exactObservatoryReadback = true;
  } finally {
    await observer.close();
  }

  await page.getByRole('button', { name: 'Resources', exact: true }).click();
  assert.equal(
    await page
      .getByRole('navigation', { name: 'Project workspace' })
      .getByRole('button', { name: /Knowledge/ })
      .isDisabled(),
    true,
  );
  assert.equal(
    await page
      .getByRole('navigation', { name: 'Project workspace' })
      .getByRole('button', { name: /Capabilities \(MCP\)/ })
      .isDisabled(),
    true,
  );
  report.disabledFeatureGuards = true;
  await page.getByRole('button', { name: 'Resources', exact: true }).click();
  step('keyboard, theme and responsive layouts');
  await nav('Conversation').click();
  await noOverflow();
  await page.screenshot({ path: join(dirname(reportPath), 'v9-desktop.png') });
  await page.setViewportSize({ width: 390, height: 844 });
  await noOverflow();
  const control = page.getByRole('button', { name: /Switch to .* theme/ });
  await control.focus();
  await page.keyboard.press('Enter');
  assert.equal(await control.evaluate((el) => el === document.activeElement), true);
  assert.equal(
    await page.evaluate(() => matchMedia('(prefers-reduced-motion: reduce)').matches),
    true,
  );
  await noOverflow();
  await page.screenshot({ path: join(dirname(reportPath), 'v9-narrow.png'), fullPage: true });
  report.keyboard = true;
  report.narrowLayout = true;
  report.reducedMotion = true;
  step('delete isolated project and reopen retained source');
  await page.setViewportSize({ width: 1440, height: 900 });
  await chooseProject('V9 Browser Isolation');
  await nav('Project overview').click();
  await button('Delete project').click();
  await button('Cancel').click();
  await button('Delete project').click();
  await button('Confirm deletion').click();
  await main
    .getByRole('heading', { name: 'Build software with your team.', exact: true })
    .waitFor();
  await get('/api/projects/' + b, 404);
  await chooseProject('V9 Browser Notes');
  await main.getByText('Inspect saved source and ZIP export', { exact: true }).waitFor();
  if (!(await main.locator('.source-code').isVisible()))
    await main.getByText('Inspect saved source and ZIP export', { exact: true }).click();
  await main.locator('.source-code').waitFor();
  assert.equal(new URLSearchParams(new URL(page.url()).hash.slice(1)).get('view'), 'journey');
  report.guidedRetainedSourceLanding = true;
  assert.equal(await main.locator('.source-code').textContent(), file.content);
  step('reconnect and verify source and credential boundary');
  await page.getByRole('button', { name: 'Reconnect', exact: true }).click();
  await connect();
  await main.getByText('Inspect saved source and ZIP export', { exact: true }).waitFor();
  if (!(await main.locator('.source-code').isVisible()))
    await main.getByText('Inspect saved source and ZIP export', { exact: true }).click();
  await main.locator('.source-code').waitFor();
  assert.equal(await main.locator('.source-code').textContent(), file.content);
  report.reconnected = true;
  const stored = await page.evaluate(() =>
    JSON.stringify([Object.entries(localStorage), Object.entries(sessionStorage), location.href]),
  );
  assert.equal(stored.includes(fixtureToken), false);
  assert.equal(
    requests.some((r) => r.queryToken),
    false,
  );
  assert.equal(
    requests.some(
      (r) =>
        r.path.startsWith('/api/') &&
        r.method !== 'GET' &&
        /\/(execute|execution|native-pilot|source-smoke|protected-capture)(\/|$)/i.test(r.path),
    ),
    false,
  );
  assert.deepEqual(errors, []);
  report.reopenedSource = true;
  report.credentialsNotPersisted = true;
  report.noExecutionRequests = true;
  report.passed = true;
  await writeFile(reportPath, JSON.stringify(report, null, 2), { flag: 'wx' });
  console.log('V9 real Host browser journey passed.');
} catch (error) {
  // Preserve the first failure phase and stack in stdout/stderr. No fixture
  // token, raw request headers, storage dump or protected payload in evidence.
  console.error('V9 product failed at phase: ' + phase);
  report.failedPhase = phase;
  report.errorType = error?.name ?? 'Error';
  report.passed = false;
  await writeFile(reportPath, JSON.stringify(report, null, 2), { flag: 'wx' });
  throw error;
} finally {
  await browser.close();
}
