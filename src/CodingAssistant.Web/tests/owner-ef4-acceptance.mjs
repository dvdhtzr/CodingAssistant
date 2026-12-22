// Built product, actual loopback Host and isolated persisted fixture records; no intercepted API responses.
import assert from 'node:assert/strict';
import { writeFile } from 'node:fs/promises';
import { createHash } from 'node:crypto';
import { chromium } from 'playwright';

const [base, reportPath] = process.argv.slice(2);
assert.match(base, /^http:\/\/127\.0\.0\.1:\d+$/);
const fixtureToken = process.env.CA_EF4_FIXTURE_TOKEN;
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
  classification: 'MODEL_FREE_REAL_HOST_EF4_COORDINATION',
  passed: false,
  generatedSourceExecuted: false,
  executionEnabled: false,
};
report.guidedInteraction = {
  scope:
    'Coordinated discovery through independent static reviews; excludes fixture setup and deliberate readback navigation',
  actions: [],
};
const requests = [];
const errors = [];
let phase = 'initial connection';
function step(name) {
  phase = name;
  console.log('EF4 coordination: ' + name);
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
const panel = main.getByRole('region', { name: 'Engineering coordination' });
const exactButton = (name) => button(name, panel);
async function grant(url, phase) {
  const kind = phase === 'planning' ? 'planning' : 'source and review';
  await panel
    .getByText(
      phase === 'planning'
        ? 'Coordinate planning proposals'
        : 'Coordinate source and independent reviews',
      { exact: true },
    )
    .click();
  await journeyClick(
    exactButton('Preview ' + kind + ' authority'),
    'Preview ' + phase + ' grant',
    'authority-preview',
  );
  const preview = (await readUntil(url + '/coordination', (v) => v[phase]?.state === 'Proposed'))[
    phase
  ];
  assert.equal(preview.operations.length, 0);
  await panel.locator('details.ef-grant-details').last().locator('summary').click();
  await panel.getByText(preview.bindingSha256, { exact: true }).waitFor();
  await journeyClick(
    exactButton('Approve coordination grant'),
    'Approve ' + phase + ' grant',
    'exact-authorization',
  );
  const approved = (await readUntil(url + '/coordination', (v) => v[phase]?.state === 'Approved'))[
    phase
  ];
  assert.equal(approved.grantId, preview.grantId);
  assert.equal(approved.bindingSha256, preview.bindingSha256);
  return approved;
}
async function interview(url, track = true) {
  const click = async (name, kind) =>
    track ? journeyClick(button(name), name, kind) : button(name).click();
  await click('Begin discovery', 'interview-start');
  const composer = main.locator('.answer-composer');
  await composer.waitFor();
  await composer.getByLabel('First option', { exact: true }).check();
  await composer.locator('textarea').fill('Just me, on my laptop.');
  let saved = await get(url + '/interview');
  await click('Send answer', 'owner-answer');
  const answers = [
    'One local laptop, offline.',
    'Search by note title and text.',
    'Keep committed edits.',
    'Export plain text.',
    'Keep a simple local workflow.',
  ];
  for (let i = 0; i < 12; i++) {
    const previous = saved.lastSequence;
    saved = await readUntil(url + '/interview', (v) => v.lastSequence > previous);
    if (saved.readyForSpecification) break;
    await main
      .locator('.conversation > article.message.assistant')
      .getByText(saved.messages.at(-1).content, { exact: true })
      .waitFor();
    await composer.locator('textarea').fill(answers[i % answers.length]);
    await click(saved.nextTurnIsFinalAnswer ? 'Save final answer' : 'Send answer', 'owner-answer');
  }
  if (!saved.readyForSpecification) {
    const previous = saved.lastSequence;
    saved = await readUntil(
      url + '/interview',
      (v) => v.lastSequence > previous && v.readyForSpecification,
    );
  }
  assert.equal(saved.readyForSpecification, true);
}
function checkGrant(g, operations) {
  assert.equal(g.state, 'Completed');
  assert.deepEqual(
    g.operations.map((o) => o.operation),
    operations,
  );
  assert.equal(new Set(g.operations.map((o) => o.id)).size, operations.length);
  assert.equal(new Set(g.operations.map((o) => o.jobId)).size, operations.length);
  for (const o of g.operations) {
    assert.equal(o.state, 'Succeeded');
    assert.equal(o.jobState, 'Succeeded');
    assert.equal(o.attempt, 1);
    assert.equal(o.durableSuccessPair, true);
    assert.equal(o.receiptPresent, true);
    assert.match(o.resultSha256, /^[a-f0-9]{64}$/);
  }
  assert.equal(g.executionEnabled, false);
  assert.equal(g.mayReplay, false);
  assert.equal(g.sourceWriteAuthorized, false);
}
try {
  await page.goto(base + '/');
  await connect();
  step('create retained manual project and separate coordinated project');
  const b = await create(
    'EF4 Retained Manual Notes',
    'Build a small static notes page for one owner.',
  );
  const a = await create('EF4 Coordinated Notes', 'Build a small static notes page for one owner.');
  report.projectId = a;
  report.manualProjectId = b;
  const url = '/api/projects/' + a;
  const manualUrl = '/api/projects/' + b;
  assert.equal((await get(url + '/coordination')).planning, null);
  assert.equal((await get(url + '/coordination')).source, null);
  step('approve exact planning grant before discovery');
  await grant(url, 'planning');
  await nav('Conversation').click();
  await interview(url);
  step('Host drafts specification without browser dispatch');
  const drafted = await readUntil(url + '/interview', (v) => v.specification?.status === 'Draft');
  assert.equal(await button('Draft specification').count(), 0);
  const specification = main.locator('#journey-specification');
  await specification.getByText('Exact specification binding', { exact: true }).click();
  await specification.getByText(drafted.specification.sha256, { exact: true }).waitFor();
  await journeyClick(
    button('Approve specification', specification),
    'Approve specification',
    'exact-approval',
  );
  await main
    .getByRole('heading', { name: 'Architecture & implementation plan', exact: true })
    .waitFor();
  step('Host prepares each recommendation; owner decides');
  for (const topic of ['technology-stack', 'architecture-style']) {
    const card = main.locator('#review-' + topic);
    const proposed = await readUntil(url + '/architecture-decisions', (v) =>
      v.decisions?.some((d) => d.topic === topic && d.status === 'Proposed'),
    );
    const exact = proposed.decisions.find((d) => d.topic === topic);
    await card.getByText('Exact proposal binding', { exact: true }).click();
    await card.getByText(exact.proposalSha256, { exact: true }).waitFor();
    assert.equal(await button('Request recommendation', card).count(), 0);
    await journeyClick(
      button('Approve architecture choice', card),
      'Approve ' + topic,
      'exact-approval',
    );
    await main
      .getByRole('navigation', { name: 'Planning decisions' })
      .locator('[data-decision-id="' + topic + '"]')
      .getByText('Approved', { exact: true })
      .waitFor();
  }
  step('Host prepares plan; exact owner approval remains necessary');
  const proposed = await readUntil(
    url + '/implementation-plan',
    (v) => v.plan?.status === 'Proposed',
  );
  const planPanel = main.locator('#review-plan');
  await planPanel.getByText('Exact plan binding', { exact: true }).click();
  await planPanel.getByText('Plan: ' + proposed.plan.planSha256, { exact: true }).waitFor();
  assert.equal(await button('Generate implementation plan').count(), 0);
  await journeyClick(
    button('Approve implementation plan', planPanel),
    'Approve implementation plan',
    'exact-approval',
  );
  report.planning = (
    await readUntil(url + '/coordination', (v) => v.planning?.state === 'Completed')
  ).planning;
  checkGrant(report.planning, [
    'DraftSpecification',
    'RecommendTechnologyStack',
    'RecommendArchitectureStyle',
    'DraftPlan',
  ]);
  step('separate source grant does not start engineering');
  const source = await grant(url, 'source');
  assert.equal(source.operations.length, 0);
  assert.equal((await get(url + '/engineering-runs/latest')).snapshot, null);
  await journeyClick(
    exactButton('Review exact source admission'),
    'Review source admission',
    'authorization-presentation',
  );
  await exactButton('Confirm source-only generation').waitFor();
  assert.equal((await get(url + '/coordination')).source.operations.length, 0);
  assert.equal((await get(url + '/engineering-runs/latest')).snapshot, null);
  await journeyClick(
    exactButton('Confirm source-only generation'),
    'Confirm source-only generation',
    'exact-authorization',
  );
  step('Host completes source and both independent reviews');
  report.source = (
    await readUntil(url + '/coordination', (v) => v.source?.state === 'Completed')
  ).source;
  checkGrant(report.source, ['AdmitInitialSource', 'LeadReview', 'QaReview']);
  const run = (await get(url + '/engineering-runs/latest')).snapshot;
  assert.equal(run.run.state, 'Generated');
  report.runId = run.run.id;
  const file = run.files.find((f) => f.path === 'index.html');
  assert.ok(file);
  report.fileSha256 = file.sha256;
  assert.equal(createHash('sha256').update(file.content, 'utf8').digest('hex'), file.sha256);
  for (const kind of ['lead', 'qa']) {
    const review = (await get(url + '/' + kind + '-reviews/latest')).snapshot;
    assert.equal(review.state, 'Reviewed');
    assert.equal(review.runId, report.runId);
  }
  const delivery = await get(url + '/delivery-evidence');
  for (const key of ['executionEnabled', 'verified', 'productAccepted', 'deliveryAllowed'])
    assert.equal(delivery[key], false);
  await panel
    .getByText('Source preparation completed; independent testing remains required.', {
      exact: true,
    })
    .waitFor();
  step('reload durable outcome; verify no repeated dispatch');
  await page.reload();
  await connect();
  await main.getByRole('heading', { name: 'EF4 Coordinated Notes', exact: true }).waitFor();
  await panel
    .getByText('Source preparation completed; independent testing remains required.', {
      exact: true,
    })
    .waitFor();
  assert.deepEqual((await get(url + '/coordination')).source, report.source);
  await noOverflow();
  step('reopen retained project and verify manual path remains available');
  await chooseProject('EF4 Retained Manual Notes');
  await main.getByRole('heading', { name: 'EF4 Retained Manual Notes', exact: true }).waitFor();
  await nav('Conversation').click();
  await interview(manualUrl, false);
  await button('Draft specification').click();
  await readUntil(manualUrl + '/interview', (v) => v.specification?.status === 'Draft');
  const retained = await get(manualUrl + '/coordination');
  assert.equal(retained.planning, null);
  assert.equal(retained.source, null);
  assert.equal((await get(manualUrl + '/engineering-runs/latest')).snapshot, null);
  const writes = requests
    .filter((r) => r.path.startsWith(url + '/') && r.method !== 'GET')
    .map((r) => r.method + ' ' + r.path.slice(url.length));
  const fixed = [
    'POST /coordination/preview',
    'POST /coordination/approve',
    'POST /interview/approval',
    'POST /architecture-decisions/technology-stack/review',
    'POST /architecture-decisions/architecture-style/review',
    'POST /implementation-plan/approve',
    'POST /coordination/preview',
    'POST /coordination/approve',
    'POST /coordination/source-preview',
    'POST /coordination/source-confirm',
  ];
  assert.deepEqual(
    writes.filter((w) => w !== 'POST /interview/turns'),
    fixed,
  );
  assert.equal(
    writes.filter((w) => w === 'POST /interview/turns').length,
    report.guidedInteraction.actions.filter((a) =>
      ['interview-start', 'owner-answer'].includes(a.kind),
    ).length,
  );
  report.coordinatedBrowserWrites = writes;
  report.manualOrdinaryProposalOrReviewDispatches = 0;
  report.ownerActions = report.guidedInteraction.actions.length;
  assert.equal(
    requests.some((r) => r.queryToken),
    false,
  );
  assert.deepEqual(errors, []);
  report.passed = true;
} finally {
  report.lastPhase = phase;
  await writeFile(reportPath, JSON.stringify(report, null, 2), 'utf8');
  await browser.close();
}
