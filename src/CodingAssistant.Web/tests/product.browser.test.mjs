// Test-only built-product fixture. Real Host contracts and auth are tested separately.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';

const root = fileURLToPath(new URL('../../CodingAssistant.Host/wwwroot/product/', import.meta.url));
const A = 'a'.repeat(32),
  B = 'b'.repeat(32),
  C = 'c'.repeat(32);
const time = '2026-12-12T00:00:00Z';
const project = (id, title, objective) => ({ id, title, objective, createdUtc: time, revision: 1 });
const featureFlags = {
  documentationFetchEnabled: false,
  knowledgeEnabled: false,
  mcpFixtureEnabled: false,
  observatoryEnabled: false,
  observatoryRoleCoverageEnabled: false,
  observatoryProtectedCaptureEnabled: false,
};

const roleKeys = [
  'ProductOwner',
  'SolutionArchitect',
  'TechnicalLead',
  'SoftwareEngineer',
  'LeadSoftwareEngineer',
  'QaEngineer',
];
const roleTitles = [
  'Product Owner',
  'Solution Architect',
  'Technical Lead',
  'Software Engineer',
  'Lead Software Engineer',
  'QA Engineer',
];
const fixtureRoster = {
  engine: 'Microsoft Agent Framework',
  agents: roleKeys.map((role, i) => ({
    role,
    title: roleTitles[i],
    goal: 'Fixture goal',
    backstory: 'Fixture identity',
    workingStyle: 'Fixture',
    allowedSkillScopes: [],
    canExecuteCode: false,
  })),
};
const fixtureModels = {
  agents: roleKeys.map((role) => ({
    role,
    model: 'fixture:7b',
    overridden: false,
    source: 'HostConfiguration',
  })),
};

// The journey reads the same validated endpoints even from overview. Explicitly
// model an empty saved workflow; do not suppress unexpected endpoint assertions.
function emptyJourneyRead(id, suffix, plan = null) {
  const approved = plan?.status === 'Approved' ? plan : null;
  if (suffix === '/coordination')
    return { projectId: id, planning: null, source: null, executionEnabled: false };
  if (suffix === '/atlas-imports') return []; // Nothing was opened from GitHub.
  if (suffix === '/interview')
    return {
      projectId: id,
      model: null,
      lastSequence: 0,
      readyForSpecification: false,
      nextTurnIsFinalAnswer: false,
      messages: [],
      specification: null,
    };
  if (suffix === '/architecture-decisions') return { schemaVersion: 1, decisions: [] };
  if (suffix === '/implementation-plan')
    return {
      schemaVersion: 1,
      plan: null,
      history: [],
      architecture: {
        status: 'Incomplete',
        readyForSourceGeneration: false,
        architectureSha256: null,
        blockingTopics: ['technology-stack', 'architecture-style'],
        approvedChoices: [],
      },
    };
  if (
    [
      '/engineering-runs/latest',
      '/lead-reviews/latest',
      '/qa-reviews/latest',
      '/repair-proposals/latest',
    ].includes(suffix)
  )
    return { snapshot: null };
  if (suffix === '/engineering-delegation') return { policy: null };
  if (suffix === '/collaboration/latest') return { session: null };
  if (suffix === '/repair-cycles') return { cycles: [] };
  if (suffix === '/adaptive-work-plan')
    return {
      projectId: id,
      planSha256: approved?.planSha256 ?? null,
      runId: null,
      sourceSha256: null,
      operationalGraph: null,
      session: null,
      remediationPlans: [],
      approvedPlanChanged: false,
      planChangeAuthorized: false,
      sourceWriteAuthorized: false,
      executionEnabled: false,
      verified: false,
    };
  if (suffix === '/delivery-evidence')
    return {
      projectId: id,
      runId: null,
      sourceSha256: null,
      lineageSha256: null,
      planSha256: approved?.planSha256 ?? null,
      specificationSha256: approved?.specificationSha256 ?? null,
      architectureSha256: approved?.architectureSha256 ?? null,
      currentSource: false,
      implementationComplete: false,
      blockers: ['NO_SOURCE_RUN', 'IMPLEMENTATION_INCOMPLETE', 'INDEPENDENT_REVIEWS_REQUIRED'],
      artifacts: [],
      requiredVerification: [],
      plannedRisks: [],
      smoke: [],
      verification: {
        staticReviewStatus: 'INCOMPLETE',
        buildStatus: 'NOT_VERIFIED',
        functionalStatus: 'NOT_VERIFIED',
        runtimeProfileId: null,
        runtimeQualificationStatus: 'NO_QUALIFIED_PROFILE',
        mandatoryRuntimeChecks: [],
        stage: 'NOT_STARTED',
      },
      independentReviews: [],
      repairLineage: null,
      behavioralReview: null,
      behavioralCoverage: null,
      acceptancePreparation: null,
      executionEnabled: false,
      verified: false,
      engineeringComplete: false,
      productAccepted: false,
      deliveryAllowed: false,
    };
}

async function withBrowser(run) {
  const server = createServer(async (req, res) => {
    const path = new URL(req.url, 'http://127.0.0.1').pathname;
    const asset = /^\/product\/assets\/([A-Za-z0-9_-]+\.(?:js|css))$/.exec(path);
    const file = path === '/' ? 'product.html' : asset ? join('assets', asset[1]) : null;
    if (!file) {
      res.writeHead(404).end();
      return;
    }
    try {
      const body = await readFile(join(root, file));
      res
        .writeHead(200, {
          'Content-Type': file.endsWith('.js')
            ? 'text/javascript'
            : file.endsWith('.css')
              ? 'text/css'
              : 'text/html',
          'Content-Security-Policy':
            "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'",
          'Cache-Control': 'no-store',
        })
        .end(body);
    } catch {
      res.writeHead(404).end();
    }
  });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  let browser;
  try {
    browser = await chromium.launch();
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    await run(page, 'http://127.0.0.1:' + server.address().port + '/');
  } finally {
    await browser?.close();
    await new Promise((resolve) => server.close(resolve));
  }
}

test(
  'built studio creates, switches, reloads and deletes exact projects without cross-project or payload leakage',
  { timeout: 60_000 },
  async () => {
    await withBrowser(async (page, url) => {
      const records = new Map([
        [A, project(A, 'Fixture A', 'Objective A')],
        [B, project(B, 'Fixture B', 'Objective B')],
      ]);
      const writes = [],
        unexpected = [];
      let busyDelete = true,
        loseCreateResponse = true,
        slowA = false;
      let pendingA;
      const aStarted = new Promise((resolve) => {
        pendingA = resolve;
      });
      await page.route('**/api/**', async (route) => {
        const request = route.request(),
          u = new URL(request.url()),
          path = u.pathname,
          method = request.method();
        const json = (value, status = 200) => route.fulfill({ json: value, status });
        if (path === '/api/local-session')
          return json({ sessionToken: 'd'.repeat(64), lifetimeSeconds: 3600 });
        assert.equal(request.headers().authorization, 'Bearer ' + 'd'.repeat(64));
        assert.equal(u.searchParams.has('access_token'), false);
        if (path.startsWith('/api/activity-hub')) return route.fulfill({ status: 503 });
        if (path === '/api/status')
          return json({
            product: 'CodingAssistant',
            generation: 'v2',
            localOnly: true,
            executionEnabled: false,
          });
        if (path === '/api/features') return json(featureFlags);
        if (path === '/api/agents/roster') return json(fixtureRoster);
        if (/^\/api\/projects\/[a-f0-9]{32}\/agent-models$/.test(path)) return json(fixtureModels);
        if (/^\/api\/projects\/[a-f0-9]{32}\/inference-leases$/.test(path))
          return json({ leases: [] });
        if (path === '/api/projects' && method === 'GET') return json([...records.values()]);
        if (path === '/api/projects' && method === 'POST') {
          const body = request.postDataJSON();
          writes.push(body);
          assert.match(body.requestId, /^[a-f0-9]{32}$/);
          const saved = project(C, body.title, body.objective);
          records.set(C, saved);
          if (loseCreateResponse) {
            loseCreateResponse = false;
            return route.abort('failed');
          }
          return json(saved, 201);
        }
        const scoped = /^\/api\/projects\/([a-f0-9]{32})(\/.*)$/.exec(path);
        if (scoped && method === 'GET' && records.has(scoped[1])) {
          const value = emptyJourneyRead(scoped[1], scoped[2]);
          if (value !== undefined) return json(value);
        }
        const match = /^\/api\/projects\/([a-f0-9]{32})(\/activity)?$/.exec(path);
        if (match) {
          const [, id, activity] = match;
          const saved = records.get(id);
          if (!saved) return json({ error: 'NOT_FOUND' }, 404);
          if (activity) {
            const after = Number(u.searchParams.get('after'));
            const events =
              after < 2
                ? [
                    {
                      sequence: 2,
                      label: 'Saved activity ' + saved.title,
                      kind: 'JobSucceeded',
                      actor: 'Host',
                      category: 'Engineering',
                      origin: 'HostObservation',
                      createdUtc: time,
                      payload: { private: 'secret-canary' },
                    },
                  ]
                : [];
            if (id === A && after < 3)
              events.push({
                sequence: 3,
                label: 'Recorded specification handoff',
                kind: 'SpecificationHandoff',
                actor: 'ProductOwner',
                toActor: 'SolutionArchitect',
                category: 'Engineering',
                origin: 'HostObservation',
                referenceType: 'Specification',
                referenceId: 'a'.repeat(32),
                createdUtc: time,
              });
            return json({ events, nextAfter: events.length ? events.at(-1).sequence : after });
          }
          if (method === 'DELETE') {
            if (busyDelete) return json({ error: 'PROJECT_BUSY' }, 409);
            records.delete(id);
            return route.fulfill({ status: 204 });
          }
          if (method === 'GET') {
            if (id === A && slowA) {
              pendingA();
              await new Promise((resolve) => setTimeout(resolve, 1000));
              try {
                return await json(saved);
              } catch {
                return;
              }
            }
            return json(saved);
          }
        }
        unexpected.push(method + ' ' + path);
        return route.fulfill({ status: 404 });
      });
      await page.goto(url);
      const chooseProject = async (name) => {
        await page.getByRole('button', { name: /^Projects ·/ }).click();
        await page
          .getByRole('navigation', { name: 'Saved projects' })
          .getByRole('button', { name, exact: true })
          .click();
      };
      await page.getByRole('heading', { name: 'Build software with your team.' }).waitFor();
      const resources = page.getByRole('button', { name: 'Resources', exact: true });
      await resources.click();
      await page.getByText('Observatory not enabled').waitFor();
      await page.keyboard.press('Escape');
      assert.equal(await resources.getAttribute('aria-expanded'), 'false');
      assert.equal(await resources.evaluate((el) => el === document.activeElement), true);
      await chooseProject('Fixture A');
      await page.getByRole('heading', { name: 'Fixture A', exact: true }).waitFor();
      await chooseProject('Fixture B');
      await page.getByRole('heading', { name: 'Fixture B', exact: true }).waitFor();
      slowA = true;
      await chooseProject('Fixture A');
      await aStarted;
      await chooseProject('Fixture B');
      await page.getByRole('heading', { name: 'Fixture B', exact: true }).waitFor();
      await page.waitForTimeout(1200);
      assert.equal(await page.getByText('Objective A', { exact: true }).count(), 0);
      await page.getByRole('button', { name: 'Start the questions', exact: true }).waitFor();
      assert.equal(new URLSearchParams(new URL(page.url()).hash.slice(1)).get('view'), 'journey');
      await page.getByRole('button', { name: 'History', exact: true }).click();
      const history = page.getByRole('main', { name: 'Project workroom' });
      // The saved ledger list, not the event topology above it, which draws the same labels.
      const entry = (label) => history.getByRole('button', { name: label, exact: true });
      await entry('Saved activity Fixture B').waitFor();
      const inspector = page.getByRole('complementary', { name: 'Contextual inspector' });
      await entry('Saved activity Fixture B').click();
      await inspector.getByRole('heading', { name: 'Saved activity Fixture B' }).waitFor();
      await chooseProject('Fixture A');
      await page.getByRole('heading', { name: 'Fixture A', exact: true }).waitFor();
      await page.getByRole('button', { name: 'History', exact: true }).click();
      await entry('Saved activity Fixture A').waitFor();
      assert.equal(
        await inspector.getByRole('heading', { name: 'Saved activity Fixture B' }).count(),
        0,
      );
      await page.getByRole('button', { name: 'Resources', exact: true }).click();
      await page.getByRole('button', { name: 'Engineering Floor', exact: true }).click();
      await page
        .getByRole('region', { name: 'Coordinator-mediated collaboration' })
        .getByRole('button', { name: /ProductOwner SpecificationHandoff.*SolutionArchitect/ })
        .click();
      await inspector.getByRole('heading', { name: 'Recorded specification handoff' }).waitFor();
      // Scoped to the selected object's own evidence inside the one inspector.
      const evidence = inspector.getByRole('region', { name: 'Selected evidence' });
      assert.equal(await evidence.getByText('SolutionArchitect', { exact: true }).count(), 1);
      assert.equal(writes.length, 0);
      await chooseProject('Fixture B');
      await page.getByRole('heading', { name: 'Fixture B', exact: true }).waitFor();
      assert.equal(await page.getByText('secret-canary').count(), 0);
      await page.reload();
      await page.getByRole('heading', { name: 'Fixture B', exact: true }).waitFor();
      if (await page.getByRole('button', { name: 'Switch to light theme' }).count())
        await page.getByRole('button', { name: 'Switch to light theme' }).click();
      else await page.getByRole('button', { name: 'Switch to dark theme' }).click();
      const theme = await page.locator('html').getAttribute('data-theme');
      await page.reload();
      await page.getByRole('heading', { name: 'Fixture B', exact: true }).waitFor();
      assert.equal(await page.locator('html').getAttribute('data-theme'), theme);
      assert.deepEqual(await page.evaluate(() => Object.keys(localStorage)), ['ca-v9-theme']);

      await page.getByRole('button', { name: /New project/ }).click();
      await page.getByLabel('Project objective').fill('Build a fixture tool');
      await page.getByRole('button', { name: 'Create project', exact: true }).click();
      await page.getByRole('button', { name: 'Retry same request' }).waitFor();
      assert.equal(writes.length, 1);
      await page.getByRole('button', { name: 'Retry same request' }).click();
      await page.getByRole('heading', { name: 'Build a fixture tool', exact: true }).waitFor();
      assert.deepEqual(writes[0], writes[1]);
      assert.equal(
        new URLSearchParams(new URL(page.url()).hash.slice(1)).get('view'),
        'conversation',
      );
      await page.getByRole('button', { name: 'Resources', exact: true }).click();
      await page.getByRole('button', { name: 'Overview', exact: true }).click();
      await page.getByText('Manage this project').click();
      await page.getByRole('button', { name: 'Delete project', exact: true }).click();
      await page.getByRole('button', { name: 'Cancel', exact: true }).click();
      assert.equal(records.has(C), true);
      await page.getByRole('button', { name: 'Delete project', exact: true }).click();
      await page.getByRole('button', { name: 'Confirm deletion' }).click();
      await page.getByText(/PROJECT_BUSY/).waitFor();
      assert.equal(records.has(C), true);
      busyDelete = false;
      await page.getByRole('button', { name: 'Delete project', exact: true }).click();
      await page.getByRole('button', { name: 'Confirm deletion' }).click();
      await page.getByRole('heading', { name: 'Build software with your team.' }).waitFor();
      assert.equal(records.has(C), false);
      await page.setViewportSize({ width: 390, height: 844 });
      assert.equal(
        await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth),
        true,
      );
      assert.deepEqual(unexpected, []);
    });
  },
);

test(
  'manual owner token uses only Authorization and is not persisted',
  { timeout: 45_000 },
  async () => {
    await withBrowser(async (page, url) => {
      const token = 'e'.repeat(64);
      let authenticated = 0;
      await page.route('**/api/**', async (route) => {
        const req = route.request(),
          u = new URL(req.url());
        if (u.pathname === '/api/local-session') return route.fulfill({ status: 404 });
        assert.equal(req.headers().authorization, 'Bearer ' + token);
        assert.equal(req.url().includes(token), false);
        authenticated++;
        if (u.pathname === '/api/status')
          return route.fulfill({
            json: {
              product: 'CodingAssistant',
              generation: 'v2',
              localOnly: true,
              executionEnabled: false,
            },
          });
        if (u.pathname === '/api/features') return route.fulfill({ json: featureFlags });
        if (u.pathname === '/api/projects') return route.fulfill({ json: [] });
        return route.fulfill({ status: 503 });
      });
      await page.goto(url);
      await page.getByLabel('Configured owner token').fill(token);
      await page.getByRole('button', { name: 'Connect', exact: true }).click();
      await page.getByRole('heading', { name: 'Build software with your team.' }).waitFor();
      assert.equal(authenticated, 3);
      assert.equal(
        await page.evaluate(
          (t) =>
            JSON.stringify(localStorage).includes(t) || JSON.stringify(sessionStorage).includes(t),
          token,
        ),
        false,
      );
      await page.reload();
      await page.getByLabel('Configured owner token').waitFor();
    });
  },
);

test(
  'saved discovery, exact owner review, architecture decisions and plan approval are connected',
  { timeout: 60_000 },
  async () => {
    await withBrowser(async (page, url) => {
      const h = 'f'.repeat(64),
        stackHash = '1'.repeat(64),
        styleHash = '2'.repeat(64),
        archHash = '3'.repeat(64),
        planHash = '4'.repeat(64);
      const saved = project(A, 'Planning fixture', 'Build an offline calculator');
      let interview = {
        projectId: A,
        model: null,
        lastSequence: 0,
        readyForSpecification: false,
        nextTurnIsFinalAnswer: false,
        messages: [],
        specification: null,
      };
      const decisions = new Map();
      let plan = null;
      const writes = [];
      const unexpected = [];
      let staleOnce = true;
      const readiness = () => ({
        status:
          decisions.size === 2 && [...decisions.values()].every((d) => d.status === 'Approved')
            ? 'Ready'
            : 'Incomplete',
        readyForSourceGeneration:
          decisions.size === 2 && [...decisions.values()].every((d) => d.status === 'Approved'),
        architectureSha256:
          decisions.size === 2 && [...decisions.values()].every((d) => d.status === 'Approved')
            ? archHash
            : null,
        blockingTopics: ['technology-stack', 'architecture-style'].filter(
          (t) => decisions.get(t)?.status !== 'Approved',
        ),
        approvedChoices: [...decisions.values()]
          .filter((d) => d.status === 'Approved')
          .map((d) => ({
            topic: d.topic,
            revision: d.revision,
            proposalSha256: d.proposalSha256,
            selectedOptionId: d.selectedOptionId,
            label: d.options[0].label,
            benefit: d.options[0].benefit,
            tradeoff: d.options[0].tradeoff,
            runtimeProfileId: null,
          })),
      });
      const message = (sequence, role, content, choice = null) => ({
        sequence,
        role,
        content,
        createdUtc: time,
        choice,
      });
      await page.route('**/api/**', async (route) => {
        const req = route.request(),
          u = new URL(req.url()),
          path = u.pathname,
          method = req.method();
        const json = (value, status = 200) => route.fulfill({ json: value, status });
        if (path === '/api/local-session')
          return json({ sessionToken: 'd'.repeat(64), lifetimeSeconds: 3600 });
        assert.equal(req.headers().authorization, 'Bearer ' + 'd'.repeat(64));
        if (path.startsWith('/api/activity-hub')) return route.fulfill({ status: 503 });
        if (path === '/api/status')
          return json({
            product: 'CodingAssistant',
            generation: 'v2',
            localOnly: true,
            executionEnabled: false,
          });
        if (path === '/api/features') return json(featureFlags);
        if (path === '/api/projects') return json([saved]);
        if (path === '/api/agents/roster') return json(fixtureRoster);
        if (!path.startsWith('/api/projects/' + A)) {
          unexpected.push(path);
          return route.fulfill({ status: 404 });
        }
        const suffix = path.slice(14 + A.length);
        if (suffix === '') return json(saved);
        if (suffix === '/activity')
          return json({ events: [], nextAfter: Number(u.searchParams.get('after')) });
        if (suffix === '/agent-models') return json(fixtureModels);
        if (suffix === '/inference-leases') return json({ leases: [] });
        if (method === 'GET') {
          if (suffix === '/interview') return json(interview);
          if (suffix === '/architecture-decisions')
            return json({ schemaVersion: 1, decisions: [...decisions.values()] });
          if (suffix === '/implementation-plan')
            return json({
              schemaVersion: 1,
              plan,
              history: plan ? [plan] : [],
              architecture: readiness(),
            });
          if (suffix.endsWith('/history'))
            return json({
              schemaVersion: 1,
              decisions: [decisions.get(suffix.split('/')[2])].filter(Boolean),
            });
          const extra = emptyJourneyRead(A, suffix, plan);
          if (extra !== undefined) return json(extra);
        }
        if (method === 'POST') {
          const body = req.postDataJSON();
          writes.push({ suffix, body });
          if (suffix === '/interview/turns') {
            assert.equal(body.expectedSequence, interview.lastSequence);
            if (interview.lastSequence === 0) {
              assert.equal(body.message, null);
              assert.equal(body.model, null);
              interview = {
                ...interview,
                model: 'fixture:7b',
                lastSequence: 1,
                messages: [
                  message(1, 'assistant', 'Which operations do you need?', {
                    kind: 'multiple',
                    options: ['Add', 'Subtract', 'Multiply'],
                  }),
                ],
              };
            } else {
              assert.equal(body.model, 'fixture:7b');
              assert.equal(body.message, 'Add; Multiply\nKeep history');
              interview = {
                ...interview,
                lastSequence: 3,
                readyForSpecification: true,
                messages: [
                  ...interview.messages,
                  message(2, 'owner', body.message),
                  message(3, 'assistant', 'Requirements are ready for review.'),
                ],
              };
            }
            return json(interview);
          }
          if (suffix === '/interview/specifications') {
            assert.equal(body.expectedSequence, 3);
            interview = {
              ...interview,
              specification: {
                version: 1,
                model: 'fixture:7b',
                content:
                  'Saved requirements: offline calculator with history. <img src=x onerror=alert(1)>',
                sha256: h,
                status: 'Draft',
                createdUtc: time,
                approvedUtc: null,
              },
            };
            return json(interview);
          }
          if (suffix === '/interview/approval') {
            assert.deepEqual(body, { version: 1, sha256: h });
            if (staleOnce) {
              staleOnce = false;
              return json({ error: 'SPECIFICATION_CONFLICT' }, 409);
            }
            interview = {
              ...interview,
              specification: { ...interview.specification, status: 'Approved', approvedUtc: time },
            };
            return json(interview);
          }
          if (suffix === '/architecture-decisions/recommend') {
            assert.equal(body.specificationVersion, 1);
            assert.equal(body.specificationSha256, h);
            assert.equal(body.expectedRevision, 0);
            const topic = body.topic,
              digest = topic === 'technology-stack' ? stackHash : styleHash;
            const d = {
              schemaVersion: 1,
              projectId: A,
              topic,
              revision: 1,
              specificationVersion: 1,
              specificationSha256: h,
              recommendedOptionId: 'first',
              rationale: 'Fixture recommendation',
              options: [
                {
                  id: 'first',
                  label: 'First option',
                  benefit: 'Simple',
                  tradeoff: 'Limited',
                  runtimeProfileId: null,
                },
                {
                  id: 'second',
                  label: 'Second option',
                  benefit: 'Flexible',
                  tradeoff: 'Complex',
                  runtimeProfileId: null,
                },
              ],
              proposalSha256: digest,
              status: 'Proposed',
              selectedOptionId: null,
              proposedUtc: time,
              reviewedUtc: null,
              specificationCurrent: true,
              effectiveStatus: 'Proposed',
            };
            decisions.set(topic, d);
            return json(d, 201);
          }
          if (suffix.endsWith('/review')) {
            const topic = suffix.split('/')[2],
              d = decisions.get(topic);
            assert.deepEqual(body, {
              schemaVersion: 1,
              expectedRevision: 1,
              proposalSha256: d.proposalSha256,
              action: 'Approve',
              selectedOptionId: 'first',
              confirmation: 'APPROVE ' + d.proposalSha256,
            });
            const approved = {
              ...d,
              status: 'Approved',
              effectiveStatus: 'Approved',
              selectedOptionId: 'first',
              reviewedUtc: time,
            };
            decisions.set(topic, approved);
            return json(approved);
          }
          if (suffix === '/implementation-plan/generate') {
            assert.equal(body.architectureSha256, archHash);
            assert.equal(body.specificationSha256, h);
            assert.equal(body.expectedRevision, 0);
            plan = {
              projectId: A,
              revision: 1,
              specificationVersion: 1,
              specificationSha256: h,
              architectureSha256: archHash,
              model: 'fixture:7b',
              outline: {
                summary: 'Fixture implementation outline',
                tasks: [
                  {
                    id: 'calculator',
                    title: 'Calculator',
                    description: 'Implement the calculator',
                    dependsOn: [],
                    acceptanceCriteria: ['Adds two numbers'],
                  },
                ],
                testStrategy: ['Check arithmetic'],
                risks: [],
              },
              planSha256: planHash,
              status: 'Proposed',
              effectiveStatus: 'Proposed',
              createdUtc: time,
              approvedUtc: null,
              current: true,
            };
            return json(plan, 201);
          }
          if (suffix === '/implementation-plan/approve') {
            assert.deepEqual(body, {
              schemaVersion: 1,
              expectedRevision: 1,
              planSha256: planHash,
              confirmation: 'APPROVE ' + planHash,
            });
            plan = { ...plan, status: 'Approved', effectiveStatus: 'Approved', approvedUtc: time };
            return json(plan);
          }
        }
        unexpected.push(method + ' ' + path);
        return route.fulfill({ status: 404 });
      });
      await page.goto(url + '#project=' + A + '&view=conversation');
      await page.getByRole('button', { name: 'Start the questions' }).click();
      await page.getByLabel('Add', { exact: true }).check();
      await page.getByLabel('Multiply', { exact: true }).check();
      await page.getByLabel('Your own answer, or more details').fill('Keep history');
      await page.getByRole('button', { name: 'Resources', exact: true }).click();
      await page.getByRole('button', { name: 'History', exact: true }).click();
      await page.getByRole('button', { name: 'Product Owner', exact: true }).click();
      assert.equal(
        await page.getByLabel('Your own answer, or more details').inputValue(),
        'Keep history',
      );
      await page.getByRole('button', { name: 'Send answer' }).click();
      await page.getByRole('button', { name: 'Write the requirements', exact: true }).click();
      await page.getByRole('button', { name: 'Approve the requirements', exact: true }).click();
      await page.getByText(/refused this step \(SPECIFICATION_CONFLICT\)/).waitFor();
      assert.equal(writes.filter((x) => x.suffix === '/interview/approval').length, 1);
      await page.getByRole('button', { name: 'Approve the requirements', exact: true }).click();
      await page.waitForURL('**#project=' + A + '&view=planning');
      const decisionRail = page.getByRole('navigation', { name: 'Planning decisions' });
      assert.equal(
        await page
          .locator('#review-plan button')
          .filter({ hasText: 'Write the plan' })
          .isDisabled(),
        true,
      );
      assert.equal(await page.locator('#review-plan').isVisible(), false);
      for (const topic of ['technology-stack', 'architecture-style']) {
        const section = page.locator('#review-' + topic);
        await section
          .getByRole('button', { name: 'Ask for a recommendation', exact: true })
          .click();
        const recommended = section.locator('.journey-recommended-option');
        await recommended.waitFor();
        assert.equal(await recommended.getByRole('radio').isChecked(), true);
        const alternative = section.getByLabel('Second option', { exact: true });
        assert.equal(await alternative.isVisible(), false);
        const beforeChoice = writes.length;
        await section.getByText('Other options (1)', { exact: true }).click();
        await alternative.check();
        await section.getByRole('button', { name: 'Approve: Second option' }).waitFor();
        await recommended.getByRole('radio').check();
        assert.equal(writes.length, beforeChoice);
        // Deliberate inspection does not submit or replace the current choice.
        await decisionRail.locator('[data-decision-id="specification"]').click();
        await page.locator('#review-specification').waitFor();
        assert.equal(await section.isVisible(), false);
        await page.getByRole('button', { name: 'Go to the current step', exact: true }).click();
        await recommended.waitFor();
        assert.equal(await recommended.getByRole('radio').isChecked(), true);
        assert.equal(writes.length, beforeChoice);
        await section.getByRole('button', { name: 'Approve: First option' }).click();
        await decisionRail
          .locator('[data-decision-id="' + topic + '"]')
          .getByText('Approved', { exact: true })
          .waitFor();
        await page
          .locator('#review-' + (topic === 'technology-stack' ? 'architecture-style' : 'plan'))
          .waitFor();
        assert.equal(await section.isVisible(), false);
      }
      await page.getByRole('button', { name: 'Write the plan', exact: true }).click();
      await page.getByRole('button', { name: 'Approve the plan' }).click();
      await page.waitForURL('**#project=' + A + '&view=engineering');
      await page.getByRole('button', { name: 'Write the code', exact: true }).waitFor();
      assert.equal(writes.filter((w) => w.suffix === '/engineering-runs').length, 0);
      assert.equal(plan.status, 'Approved');
      assert.deepEqual(unexpected, []);
      assert.equal(await page.locator('.saved-text img').count(), 0);
    });
  },
);

test(
  'source-only engineering and independent review are explicit, saved and never executable',
  { timeout: 60_000 },
  async () => {
    await withBrowser(async (page, url) => {
      const specHash = '1'.repeat(64),
        archHash = '2'.repeat(64),
        planHash = '3'.repeat(64),
        sourceHash = '4'.repeat(64),
        lineageHash = '5'.repeat(64),
        fileHash = '6'.repeat(64),
        bindingHash = '7'.repeat(64);
      const run1 = '1'.repeat(32),
        run2 = '2'.repeat(32),
        reviewId = '3'.repeat(32);
      const saved = project(A, 'Engineering fixture', 'Build a source-only tool');
      const plan = {
        projectId: A,
        revision: 1,
        specificationVersion: 1,
        specificationSha256: specHash,
        architectureSha256: archHash,
        model: 'fixture:7b',
        outline: {
          summary: 'Implement the requested tool',
          tasks: [
            {
              id: 'tool',
              title: 'Implement tool',
              description: 'Write the tool source',
              dependsOn: [],
              acceptanceCriteria: ['Source present'],
            },
          ],
          testStrategy: ['Check behavior'],
          risks: [],
        },
        planSha256: planHash,
        status: 'Approved',
        effectiveStatus: 'Approved',
        createdUtc: time,
        approvedUtc: time,
        current: true,
      };
      const spec = {
        version: 1,
        sha256: specHash,
        model: 'fixture:7b',
        content: 'Source-only tool',
        status: 'Approved',
        createdUtc: time,
        approvedUtc: time,
      };
      const decisions = ['technology-stack', 'architecture-style'].map((topic, i) => ({
        schemaVersion: 1,
        projectId: A,
        topic,
        revision: 1,
        specificationVersion: 1,
        specificationSha256: specHash,
        proposalSha256: String(i + 8).repeat(64),
        recommendedOptionId: 'first',
        selectedOptionId: 'first',
        status: 'Approved',
        effectiveStatus: 'Approved',
        specificationCurrent: true,
        rationale: 'Fixture decision',
        options: [
          {
            id: 'first',
            label: 'First',
            benefit: 'Simple',
            tradeoff: 'Limited',
            runtimeProfileId: null,
          },
          {
            id: 'second',
            label: 'Second',
            benefit: 'Flexible',
            tradeoff: 'Complex',
            runtimeProfileId: null,
          },
        ],
        proposedUtc: time,
        reviewedUtc: time,
      }));
      const architecture = {
        status: 'Ready',
        readyForSourceGeneration: true,
        architectureSha256: archHash,
        blockingTopics: [],
        approvedChoices: decisions.map((d) => ({
          topic: d.topic,
          revision: d.revision,
          proposalSha256: d.proposalSha256,
          selectedOptionId: d.selectedOptionId,
          ...d.options[0],
        })),
      };
      const task = (state) => ({
        id: 'tool',
        ordinal: 0,
        title: 'Implement tool',
        state,
        summary: state === 'Completed' ? 'Saved source' : null,
        startedUtc: state === 'Pending' ? null : time,
        completedUtc: state === 'Completed' ? time : null,
      });
      const file = {
        path: 'index.html',
        purpose: 'Source-only tool',
        content: '<script>window.generatedExecuted=true</script>\n',
        sha256: fileHash,
        lastWorkItemId: 'tool',
        updatedUtc: time,
      };
      const run = (id, state, files = []) => ({
        run: {
          id,
          projectId: A,
          planRevision: 1,
          planSha256: planHash,
          specificationVersion: 1,
          specificationSha256: specHash,
          architectureSha256: archHash,
          model: 'fixture:7b',
          state,
          phase: state === 'Generated' ? 'SourceOnlyGenerated' : state,
          createdUtc: time,
          updatedUtc: time,
          errorCode: null,
        },
        tasks: [
          task(
            state === 'Generated'
              ? 'Completed'
              : state === 'Interrupted'
                ? 'Interrupted'
                : 'Running',
          ),
        ],
        events: [{ sequence: 1, kind: 'SavedRun', detail: 'Fixture event', createdUtc: time }],
        files,
      });
      let latest = null,
        lead = null,
        starts = 0,
        mismatch = true,
        cycles = [],
        badPreview = true,
        previewReads = 0,
        readDelay = 0,
        activityFails = false;
      const events = [];
      const writes = [],
        unexpected = [];
      const failedId = 'a'.repeat(32),
        failedChild = 'b'.repeat(32),
        proposalId = 'c'.repeat(32),
        successorId = 'd'.repeat(32),
        successorChild = 'e'.repeat(32),
        recheckId = 'f'.repeat(32);
      const repairCycle = (id, runId, current, jobState, runStatus, stagedProtocol = null) => ({
        id,
        projectId: A,
        runId,
        parentRunId: run2,
        proposalId,
        model: 'fixture:7b',
        paths: ['app.js', 'index.html'],
        parentSourceSha256: sourceHash,
        sourceSha256: sourceHash,
        bindingSha256: bindingHash,
        jobState,
        runStatus,
        phase: runStatus,
        errorCode: jobState === 'Failed' ? 'MODEL_OUTPUT_REJECTED' : null,
        current,
        createdUtc: time,
        stagedProtocol,
        grantId: null,
        executionEnabled: false,
        verified: false,
      });
      const failedCycle = repairCycle(failedId, failedChild, true, 'Failed', 'Failed');
      const successCycle = repairCycle(
        successorId,
        successorChild,
        true,
        'Succeeded',
        'Generated',
        'static-web-staged-repair-v1',
      );
      const preview = {
        projectId: A,
        failedCycleId: failedId,
        failedChildRunId: failedChild,
        failedBindingSha256: bindingHash,
        failedEvidenceSha256: 'a'.repeat(64),
        parentRunId: run2,
        parentSourceSha256: sourceHash,
        proposalId,
        proposalSha256: 'b'.repeat(64),
        triageSha256: 'c'.repeat(64),
        triageRevision: 2,
        paths: ['app.js', 'index.html'],
        model: 'fixture:7b',
        modelDigest: 'd'.repeat(64),
        confirmation: 'AUTHORIZE STAGED REPAIR SUCCESSOR ' + 'e'.repeat(64),
      };
      const recheck = {
        id: recheckId,
        cycleId: successorId,
        state: 'Succeeded',
        createdUtc: time,
        findings: [],
      };
      const delivery = () => ({
        projectId: A,
        runId: latest?.run.id ?? null,
        sourceSha256: latest?.run.state === 'Generated' ? sourceHash : null,
        lineageSha256: latest?.run.state === 'Generated' ? lineageHash : null,
        planSha256: planHash,
        specificationSha256: specHash,
        architectureSha256: archHash,
        currentSource: latest?.run.state === 'Generated',
        implementationComplete: latest?.run.state === 'Generated',
        blockers: ['QUALIFIED_VERIFICATION_REQUIRED', 'PRODUCT_ACCEPTANCE_REQUIRED'],
        work: [],
        smoke: [],
        decisions: [],
        requiredVerification: ['Behavioral test'],
        plannedRisks: [],
        verification: {
          staticReviewStatus: 'INCOMPLETE',
          buildStatus: 'NOT_VERIFIED',
          functionalStatus: 'NOT_VERIFIED',
          runtimeProfileId: null,
          runtimeQualificationStatus: 'NO_QUALIFIED_PROFILE',
          mandatoryRuntimeChecks: [],
          stage: 'SOURCE_GENERATED',
        },
        artifacts:
          latest?.files.map((f) => ({
            path: f.path,
            sha256: mismatch ? '0'.repeat(64) : f.sha256,
          })) ?? [],
        independentReviews: [],
        repairLineage: null,
        behavioralReview: null,
        behavioralCoverage: null,
        acceptancePreparation: null,
        engineeringComplete: false,
        productAccepted: false,
        deliveryAllowed: false,
        executionEnabled: false,
        verified: false,
      });
      await page.route('**/api/**', async (route) => {
        const req = route.request(),
          u = new URL(req.url()),
          path = u.pathname,
          method = req.method();
        const json = (value, status = 200) => route.fulfill({ json: value, status });
        if (path === '/api/local-session')
          return json({ sessionToken: 'd'.repeat(64), lifetimeSeconds: 3600 });
        assert.equal(req.headers().authorization, 'Bearer ' + 'd'.repeat(64));
        if (path.startsWith('/api/activity-hub')) return route.fulfill({ status: 503 });
        if (path === '/api/status')
          return json({
            product: 'CodingAssistant',
            generation: 'v2',
            localOnly: true,
            executionEnabled: false,
          });
        if (path === '/api/features') return json(featureFlags);
        if (path === '/api/projects') return json([saved]);
        if (path === '/api/agents/roster') return json(fixtureRoster);
        if (!path.startsWith('/api/projects/' + A)) {
          unexpected.push(path);
          return route.fulfill({ status: 404 });
        }
        const suffix = path.slice(14 + A.length);
        if (method === 'GET') {
          if (suffix === '/activity') {
            if (activityFails) return route.fulfill({ status: 500 });
            const after = Number(u.searchParams.get('after'));
            const rows = events.filter((e) => e.sequence > after);
            return json({ events: rows, nextAfter: rows.at(-1)?.sequence ?? after });
          }
          if (readDelay) await new Promise((resolve) => setTimeout(resolve, readDelay));
          if (suffix === '') return json(saved);
          if (suffix === '/agent-models') return json(fixtureModels);
          if (suffix === '/inference-leases') return json({ leases: [] });
          if (['/coordination', '/atlas-imports'].includes(suffix))
            return json(emptyJourneyRead(A, suffix));
          if (suffix === '/interview')
            return json({ ...emptyJourneyRead(A, '/interview'), specification: spec });
          if (suffix === '/architecture-decisions') return json({ schemaVersion: 1, decisions });
          if (suffix === '/implementation-plan')
            return json({ schemaVersion: 1, plan, history: [plan], architecture });
          if (suffix === '/engineering-runs/latest') return json({ snapshot: latest });
          if (suffix === '/engineering-runs/' + run2 + '/atlas/replay')
            return json({
              runId: run2,
              frames: [
                { sequence: 1, workItemId: 'tool', sourceRevision: archHash, createdUtc: time },
              ],
            });
          if (suffix === '/engineering-runs/' + run2 + '/atlas/replay/1')
            return json({
              sequence: 1,
              workItemId: 'tool',
              sourceRevision: archHash,
              graph: {
                runId: run2,
                sourceRevision: archHash,
                coverage: 'Fixture',
                nodes: [
                  {
                    id: 'file',
                    kind: 'File',
                    name: 'index.html',
                    qualifiedName: 'index.html',
                    path: 'index.html',
                    line: null,
                  },
                ],
                edges: [],
                diagnostics: [],
              },
            });
          if (suffix === '/engineering-messages')
            return json({
              messages: latest
                ? [
                    {
                      sequence: 1,
                      projectId: A,
                      runId: latest.run.id,
                      workItemId: 'tool',
                      kind: 'TaskAssignment',
                      fromAgent: 'TechnicalLead',
                      toAgent: 'SoftwareEngineer',
                      planRevision: 1,
                      planSha256: planHash,
                      specificationVersion: 1,
                      specificationSha256: specHash,
                      architectureSha256: archHash,
                      sourceSha256: sourceHash,
                      createdUtc: time,
                    },
                  ]
                : [],
            });
          if (suffix === '/agent-communications') return json({ messages: [] });
          if (suffix === '/engineering-delegation') return json({ policy: null });
          if (suffix === '/collaboration/latest') return json({ session: null });
          if (suffix === '/adaptive-work-plan')
            return json({
              projectId: A,
              planSha256: planHash,
              runId: latest?.run.id ?? null,
              sourceSha256: null,
              operationalGraph: null,
              session: null,
              remediationPlans: [],
              approvedPlanChanged: false,
              planChangeAuthorized: false,
              sourceWriteAuthorized: false,
              executionEnabled: false,
              verified: false,
            });
          if (suffix === '/delivery-evidence') return json(delivery());
          if (suffix === '/lead-reviews/latest') return json({ snapshot: lead });
          if (suffix === '/qa-reviews/latest') return json({ snapshot: null });
          if (suffix === '/repair-proposals/latest') return json({ snapshot: null });
          if (suffix === '/repair-cycles') return json({ cycles });
          if (suffix === '/repair-proposals/' + proposalId + '/recovery')
            return json({
              outcomes: [],
              cycleInFlight: false,
              alternateStrategyUsed: false,
              decision: { action: 'Continue', reason: 'None' },
              stopped: null,
              latestRunId: latest?.run.id ?? null,
              latestSourceSha256: latest ? sourceHash : null,
            });
          if (suffix === '/repair-cycles/' + failedId + '/staged-successor-preview') {
            previewReads++;
            return json(badPreview ? { ...preview, failedCycleId: successorId } : preview);
          }
          if (suffix === '/repair-cycles/' + successorId + '/recheck/latest') return json(recheck);
          if (suffix === '/repair-cycles/' + successorId + '/recheck/' + recheckId)
            return json(recheck);
          if (suffix === '/engineering-issues')
            return json({
              projectId: A,
              runId: latest.run.id,
              sourceSha256: sourceHash,
              planSha256: planHash,
              currentSource: true,
              issues: [],
              verified: false,
            });
        }
        if (method === 'POST') {
          const body = req.postDataJSON();
          writes.push({ suffix, body });
          if (suffix === '/engineering-runs') {
            assert.deepEqual(body, { planRevision: 1, planSha256: planHash, resumeRunId: null });
            starts++;
            latest = starts === 1 ? run(run1, 'Running') : run(run2, 'Generated', [file]);
            return json(latest, 202);
          }
          if (suffix === '/engineering-runs/' + run1 + '/cancel') {
            latest = run(run1, 'Interrupted');
            return json(latest);
          }
          if (suffix === '/repair-cycles') {
            assert.deepEqual(body, {
              proposalId,
              proposalSha256: preview.proposalSha256,
              triageSha256: preview.triageSha256,
              triageRevision: 2,
              paths: preview.paths,
              ownerAuthorized: true,
              strategy: 'Primary',
              stagedProtocol: 'static-web-staged-repair-v1',
              failedCycleId: failedId,
              successorConfirmation: preview.confirmation,
            });
            cycles = [{ ...failedCycle, current: false }, successCycle];
            return json(successCycle);
          }
          if (suffix === '/lead-reviews') {
            assert.deepEqual(body, { runId: run2, sourceSha256: sourceHash });
            assert.equal(mismatch, false);
            lead = {
              id: reviewId,
              projectId: A,
              runId: run2,
              model: 'fixture:7b',
              modelDigest: '8'.repeat(64),
              sourceSha256: sourceHash,
              planSha256: planHash,
              lineageSha256: lineageHash,
              bindingSha256: bindingHash,
              state: 'Reviewed',
              errorCode: null,
              createdUtc: time,
              updatedUtc: time,
              current: true,
              disposition: 'Accepted',
              reports: [
                {
                  path: file.path,
                  sourceSha256: fileHash,
                  leaseId: '9'.repeat(32),
                  responseSha256: '9'.repeat(64),
                  assessment: {
                    disposition: 'Accepted',
                    summary: 'Static assessment fixture',
                    findings: [],
                    verified: false,
                  },
                },
              ],
              executionEnabled: false,
              verified: false,
            };
            return json(lead, 202);
          }
        }
        unexpected.push(method + ' ' + path);
        return route.fulfill({ status: 404 });
      });
      await page.goto(url + '#project=' + A + '&view=engineering');
      const main = page.getByRole('main', { name: 'Project workroom' });
      const inspector = page.getByRole('complementary', { name: 'Contextual inspector' });
      await page.getByRole('button', { name: 'Resources', exact: true }).click();
      await page.getByRole('button', { name: 'Engineering Floor', exact: true }).click();
      const plannedFloor = main.getByRole('region', { name: 'Engineering Floor' });
      const work = page.getByRole('region', { name: 'Implementation work' }),
        collaboration = page.getByRole('region', { name: 'Coordinator-mediated collaboration' });
      await work.getByRole('button', { name: 'Implement tool Planned' }).click();
      const planned = inspector.getByRole('region', { name: 'Selected saved plan item' });
      await planned.getByText(planHash, { exact: true }).waitFor();
      await planned.getByText('Source present', { exact: true }).waitFor();
      assert.equal(writes.length, 0);
      await plannedFloor.getByRole('button', { name: 'Engineering controls' }).click();
      await main.getByRole('button', { name: 'Write the code', exact: true }).click();
      const step = main.getByRole('region', { name: 'Next step' });
      await step
        .getByRole('heading', { name: 'The Software Engineer is writing the code' })
        .waitFor();
      await step.getByRole('button', { name: 'Watch the team at work' }).click();
      await page.waitForURL('**#project=' + A + '&view=floor');
      const floor = main.getByRole('region', { name: 'Engineering Floor' });
      await floor.locator('.ef-station').last().waitFor();
      assert.equal(await floor.locator('.ef-station').count(), 6);
      await collaboration.getByRole('button', { name: /TechnicalLead TaskAssignment/ }).waitFor();
      await collaboration.getByRole('button', { name: /TechnicalLead TaskAssignment/ }).click();
      await page
        .getByRole('complementary', { name: 'Contextual inspector' })
        .getByRole('heading', { name: 'TaskAssignment', exact: true })
        .waitFor();
      assert.equal(writes.filter((w) => w.suffix === '/engineering-runs').length, 1);
      await work.getByRole('button', { name: 'Implement tool Running' }).click();
      const inspected = inspector.getByRole('region', { name: 'Selected saved task' });
      await inspected.getByText(run1, { exact: true }).waitFor();
      await inspected.getByText(planHash, { exact: true }).waitFor();
      assert.equal(writes.length, 1, 'Inspection must not dispatch work');
      // Updates that change nothing on the floor must not redraw it, even when they arrive faster
      // than the reads they cause.
      await floor.getByText('Work in progress', { exact: true }).waitFor();
      await page.waitForLoadState('networkidle');
      readDelay = 150;
      await page.evaluate(() => {
        const shown = () =>
          document.querySelector('.ef-floor').innerText +
          document.querySelector('.ef-side').innerText;
        window.floorTexts = new Set([shown()]);
        window.floorObserver = new MutationObserver(() => window.floorTexts.add(shown()));
        window.floorObserver.observe(document.body, {
          subtree: true,
          childList: true,
          characterData: true,
        });
      });
      for (let sequence = 1; sequence <= 5; sequence++) {
        events.push({
          sequence,
          label: 'Update ' + sequence,
          kind: 'JobProgress',
          actor: 'Host',
          category: 'Engineering',
          origin: 'HostObservation',
          createdUtc: time,
        });
        await page.evaluate(() => window.dispatchEvent(new Event('online')));
        await page.getByText('Update ' + sequence, { exact: true }).waitFor();
      }
      await page.waitForTimeout(600);
      const texts = await page.evaluate(() => {
        window.floorObserver.disconnect();
        return [...window.floorTexts];
      });
      assert.equal(texts.length, 1, 'The floor redrew during updates:\n' + texts.join('\n---\n'));
      readDelay = 0;
      // Holding the last result must not hide a lost connection.
      activityFails = true;
      await page.evaluate(() => window.dispatchEvent(new Event('online')));
      await floor.getByText('Reading / unavailable').first().waitFor();
      activityFails = false;
      await page.evaluate(() => window.dispatchEvent(new Event('online')));
      await work.getByRole('button', { name: 'Implement tool Running' }).waitFor();
      // Side panels collapse one by one or together, and a selection reopens the inspector.
      await work.getByRole('button', { name: /^Implementation work/ }).click();
      assert.equal(await work.getByRole('button', { name: 'Implement tool Running' }).count(), 0);
      await work.getByRole('button', { name: /^Implementation work/ }).click();
      // Hiding the floor's side panel hides the floor's own panels. The inspector is the
      // shell's, not the floor's, so it stays put and keeps its own control.
      await page.getByRole('button', { name: 'Hide side panel' }).click();
      assert.equal(await work.count(), 0);
      assert.equal(await collaboration.count(), 0);
      assert.equal(await inspector.count(), 1);
      await floor.locator('.ef-station').first().click();
      await inspector.getByRole('heading', { name: 'Product Owner', exact: true }).waitFor();
      await work.getByRole('button', { name: 'Implement tool Running' }).click();
      await inspected.getByText(run1, { exact: true }).waitFor();
      assert.equal(writes.length, 1);
      await floor.getByRole('button', { name: 'Engineering controls' }).click();
      await main.locator('.engineering-workroom .quality-details > summary').click();
      await main.getByText(/Given to: SoftwareEngineer/).waitFor();
      await step.getByRole('button', { name: 'Stop writing' }).click();
      await step.getByRole('heading', { name: 'Writing stopped. Start again?' }).waitFor();
      await step.getByRole('button', { name: 'Write the code', exact: true }).click();
      await step.getByRole('heading', { name: 'The code is written' }).waitFor();
      await page.getByRole('button', { name: 'Resources', exact: true }).click();
      await page.getByRole('button', { name: 'Engineering Floor', exact: true }).click();
      await inspected.getByText(run1, { exact: true }).waitFor();
      const beforeInspect = writes.length;
      await work.getByRole('button', { name: 'Implement tool Source saved' }).click();
      await inspected.getByText(run2, { exact: true }).waitFor();
      await inspected.getByText('index.html', { exact: true }).click();
      assert.match(
        await inspected.locator('.source-code').textContent(),
        /window\.generatedExecuted=true/,
      );
      assert.equal(await inspected.locator('.source-code script').count(), 0);
      assert.equal(await page.evaluate(() => window.generatedExecuted), undefined);
      assert.equal(writes.length, beforeInspect);
      await inspected.getByText('Code Atlas checkpoints', { exact: true }).click();
      await inspected.getByLabel('Graph checkpoint').selectOption('1:' + archHash + ':tool');
      await inspected.getByRole('heading', { name: 'Historical graph #1' }).waitFor();
      await inspected.getByRole('button', { name: 'File · index.html', exact: true }).click();
      await inspected.getByRole('heading', { name: 'index.html', exact: true }).waitFor();
      assert.equal(writes.length, beforeInspect);
      await inspected.getByText('Code Atlas checkpoints', { exact: true }).click();
      await main
        .getByRole('region', { name: 'Engineering Floor' })
        .getByRole('button', { name: 'Engineering controls' })
        .click();
      await step.getByRole('heading', { name: 'The code is written' }).waitFor();
      assert.equal(
        new URLSearchParams(new URL(page.url()).hash.slice(1)).get('view'),
        'engineering',
      );
      await main.getByRole('button', { name: 'Go to Quality & Delivery', exact: true }).click();
      // Everything but the current step and the two reviews now sits in one closed fold.
      const details = main.locator('#quality-details > summary');
      await details.waitFor();
      assert.equal(
        await main.getByText('Inspect saved source and ZIP export', { exact: true }).isVisible(),
        false,
      );
      assert.equal(
        await main.getByRole('heading', { name: 'Delivery evidence', exact: true }).isVisible(),
        false,
      );
      await details.click();
      await main.getByText('Inspect saved source and ZIP export', { exact: true }).click();
      await main.locator('.source-code').waitFor();
      assert.match(
        await main.locator('.source-code').textContent(),
        /window\.generatedExecuted=true/,
      );
      assert.equal(await page.evaluate(() => window.generatedExecuted), undefined);
      await main.getByRole('heading', { name: 'Delivery evidence', exact: true }).waitFor();
      const next = main.getByRole('region', { name: 'Next step' });
      await next.getByRole('heading', { name: 'Refresh the saved state' }).waitFor();
      assert.equal(await main.getByRole('button', { name: /^Start the Lead review/ }).count(), 0);
      mismatch = false;
      // A failed review is explained in words, and its retry is the one next step.
      lead = {
        id: reviewId,
        projectId: A,
        runId: run2,
        model: 'fixture:7b',
        modelDigest: '8'.repeat(64),
        sourceSha256: sourceHash,
        planSha256: planHash,
        lineageSha256: lineageHash,
        bindingSha256: bindingHash,
        state: 'Failed',
        errorCode: 'LOCAL_MODEL_UNAVAILABLE',
        createdUtc: time,
        updatedUtc: time,
        current: false,
        disposition: 'NotCurrentOrIncomplete',
        reports: [],
        executionEnabled: false,
        verified: false,
      };
      await main.getByRole('button', { name: 'Refresh saved evidence' }).click();
      await next.getByRole('heading', { name: 'Run the Lead review again' }).waitFor();
      await next.getByText(/did not get a complete answer from the local model/).waitFor();
      assert.equal(await main.getByText(/0 findings/).count(), 0);
      // A model that could not be loaded says so, and says what the owner can do about it.
      lead = { ...lead, errorCode: 'LOCAL_MODEL_NOT_LOADED' };
      await main.getByRole('button', { name: 'Refresh saved evidence' }).click();
      await next.getByText(/could not be loaded/).waitFor();
      await next.getByText(/too little memory was free/).waitFor();
      await next.getByText(/Close other programs, or unload another model/).waitFor();
      // The saved code stays, but out of the way.
      assert.equal(await main.getByText('LOCAL_MODEL_NOT_LOADED', { exact: true }).count(), 1);
      assert.equal(
        await main.getByText('LOCAL_MODEL_NOT_LOADED', { exact: true }).isVisible(),
        false,
      );
      lead = { ...lead, errorCode: 'LOCAL_MODEL_UNAVAILABLE' };
      await main.getByRole('button', { name: 'Refresh saved evidence' }).click();
      await next.getByText(/did not get a complete answer from the local model/).waitFor();
      // A review that failed after saving one file never reads as "0 findings".
      const failedLead = lead;
      lead = {
        ...failedLead,
        errorCode: 'MODEL_OUTPUT_ABORTED',
        reports: [
          {
            path: file.path,
            sourceSha256: fileHash,
            leaseId: '9'.repeat(32),
            responseSha256: '9'.repeat(64),
            assessment: {
              disposition: 'Accepted',
              summary: 'Saved before the failure',
              findings: [],
              verified: false,
            },
          },
        ],
      };
      await main.getByRole('button', { name: 'Refresh saved evidence' }).click();
      await next.getByText(/kept repeating itself, so Ollama stopped the answer/).waitFor();
      await main.getByText('Files saved before the review ended', { exact: true }).click();
      await main.getByText(/no findings in this file; the review is not complete/).waitFor();
      assert.equal(await main.getByText(/0 findings/).count(), 0);
      lead = failedLead;
      await main.getByRole('button', { name: 'Refresh saved evidence' }).click();
      await next.getByText(/did not get a complete answer from the local model/).waitFor();
      // Reading again keeps the last known step in place, but its button waits for the answer.
      const slowReads = async (route) => {
        await new Promise((resolve) => setTimeout(resolve, 300));
        await route.fallback();
      };
      await page.route('**/api/projects/**', slowReads);
      await page.evaluate(() => {
        const card = document.querySelector('[data-page="quality"] .quality-next');
        window.shownSteps = new Set([card.querySelector('h3').textContent]);
        window.stepWatch = new MutationObserver(() =>
          window.shownSteps.add(
            document.querySelector('[data-page="quality"] .quality-next h3').textContent,
          ),
        );
        window.stepWatch.observe(card, { childList: true, subtree: true, characterData: true });
      });
      const startLead = next.getByRole('button', { name: 'Start the Lead review' });
      await main.getByRole('button', { name: 'Refresh saved evidence' }).click();
      await next.locator('button.primary:disabled').waitFor();
      await next.locator('button.primary:enabled').waitFor();
      await page.waitForTimeout(700);
      assert.deepEqual(await page.evaluate(() => [...window.shownSteps]), [
        'Run the Lead review again',
      ]);
      await page.evaluate(() => window.stepWatch.disconnect());
      await page.unroute('**/api/projects/**', slowReads);
      await startLead.click();
      await main.getByText('Lead Software Engineer · Reviewed', { exact: true }).waitFor();
      await next.getByRole('heading', { name: 'Start the QA review' }).waitFor();
      assert.equal(await main.getByRole('button', { name: 'Start the QA review' }).count(), 1);
      assert.equal(writes.filter((w) => w.suffix === '/lead-reviews').length, 1);
      const beforeReviewInspect = writes.length;
      await main.getByRole('heading', { name: 'Independent reviews', exact: true }).waitFor();
      await main.getByText('Review findings and evidence', { exact: true }).click();
      await main.getByText('index.html · 0 findings', { exact: true }).waitFor();
      await main.getByText('Static assessment fixture', { exact: true }).waitFor();
      assert.equal(writes.length, beforeReviewInspect);
      // The same caution, now said once and in plain words.
      await main
        .getByText('Nothing here is a build or a test run. The code has only been read.', {
          exact: true,
        })
        .waitFor();
      assert.deepEqual(unexpected, []);
      assert.equal(await page.locator('iframe').count(), 0);
      // Exact successor preview is read-only and refuses a mismatched failed-cycle ID.
      cycles = [failedCycle];
      latest = run(failedChild, 'Failed', [file]);
      await main.getByRole('button', { name: 'Refresh saved evidence' }).click();
      await next.getByRole('button', { name: 'Show the repair details' }).click();
      await main.getByRole('button', { name: 'Inspect staged successor eligibility' }).click();
      await main.getByText(/No successor authority established/).waitFor();
      assert.equal(
        await main.getByRole('button', { name: 'Authorize exact staged successor' }).count(),
        0,
      );
      await main.getByRole('button', { name: 'Close successor preview' }).click();
      const rejectedPreviewReads = previewReads;
      badPreview = false;
      await main.getByRole('button', { name: 'Inspect staged successor eligibility' }).click();
      const confirm = main.getByRole('button', { name: 'Authorize exact staged successor' });
      await confirm.waitFor();
      assert.equal(await confirm.isDisabled(), true);
      assert.ok(
        previewReads > rejectedPreviewReads,
        'Explicit reopening must fetch fresh preview evidence',
      );
      assert.equal(writes.filter((w) => w.suffix === '/repair-cycles').length, 0);
      await main.getByLabel('I authorize this exact staged successor only.').check();
      assert.equal(writes.filter((w) => w.suffix === '/repair-cycles').length, 0);
      await confirm.click();
      await main.getByText('Repair cycle · Succeeded · Generated', { exact: true }).waitFor();
      assert.equal(writes.filter((w) => w.suffix === '/repair-cycles').length, 1);
      const completed = main.locator('article.planning-card').filter({
        has: page.getByRole('heading', {
          name: 'Repair cycle · Succeeded · Generated',
          exact: true,
        }),
      });
      await completed.getByText('Succeeded · Recheck ' + recheckId, { exact: true }).waitFor();
      assert.deepEqual(unexpected, []);
    });
  },
);

test(
  'product capability navigation respects disabled flags and selected project',
  { timeout: 60_000 },
  async () => {
    await withBrowser(async (page, url) => {
      let enabled = false;
      const calls = [],
        writes = [];
      const saved = project(A, 'Capability fixture', 'Inspect local capabilities');
      await page.route('**/api/**', async (route) => {
        const req = route.request(),
          u = new URL(req.url()),
          path = u.pathname;
        const json = (value, status = 200) => route.fulfill({ json: value, status });
        if (path === '/api/local-session')
          return json({ sessionToken: 'd'.repeat(64), lifetimeSeconds: 3600 });
        assert.equal(req.headers().authorization, 'Bearer ' + 'd'.repeat(64));
        if (path.startsWith('/api/activity-hub')) return route.fulfill({ status: 503 });
        if (path === '/api/status')
          return json({
            product: 'CodingAssistant',
            generation: 'v2',
            localOnly: true,
            executionEnabled: false,
          });
        if (path === '/api/features')
          return json({
            ...featureFlags,
            knowledgeEnabled: enabled,
            mcpFixtureEnabled: enabled,
            observatoryEnabled: enabled,
          });
        if (path === '/api/projects') return json([saved]);
        if (path === '/api/agents/roster') return json(fixtureRoster);
        if (path === '/api/models') return json({ models: ['fixture:7b'] });
        if (!path.startsWith('/api/projects/' + A)) return route.fulfill({ status: 404 });
        const suffix = path.slice(14 + A.length);
        if (suffix === '') return json(saved);
        if (suffix === '/activity')
          return json({ events: [], nextAfter: Number(u.searchParams.get('after')) });
        if (suffix === '/agent-models') return json(fixtureModels);
        if (suffix === '/inference-leases') return json({ leases: [] });
        if (req.method() === 'GET') {
          const extra = emptyJourneyRead(A, suffix);
          if (extra !== undefined) return json(extra);
        }
        if (suffix.startsWith('/knowledge/') || suffix.startsWith('/mcp-fixture/'))
          calls.push(suffix);
        if (!enabled) return route.fulfill({ status: 404 });
        if (suffix === '/knowledge/sources' || suffix === '/mcp-fixture/grants') return json([]);
        if (req.method() === 'POST') writes.push(suffix);
        return route.fulfill({ status: 404 });
      });
      await page.goto(url + '#project=' + A + '&view=knowledge');
      await page
        .getByText('This capability is disabled on the local Host. No capability request was made.')
        .waitFor();
      assert.equal(calls.length, 0);
      enabled = true;
      await page.reload();
      await page.getByRole('heading', { name: 'Agent Knowledge', exact: true }).waitFor();
      await page.waitForFunction(() => !!document.querySelector('fieldset:not([disabled])'));
      assert.ok(calls.includes('/knowledge/sources'));
      await page.getByRole('button', { name: 'Resources', exact: true }).click();
      await page.getByRole('button', { name: 'Capabilities (MCP)', exact: true }).click();
      await page.getByText('No MCP fixture grants.').waitFor();
      assert.ok(calls.includes('/mcp-fixture/grants'));
      const resources = page.getByRole('button', { name: 'Resources', exact: true });
      assert.equal(await resources.getAttribute('aria-expanded'), 'false');
      await resources.click();
      assert.equal(await resources.getAttribute('aria-expanded'), 'true');
      // The Observatory is a destination in this shell now, not a second bundle in a new
      // tab. Opening it keeps the navigation rail and the diagnostic console in place.
      await page.getByRole('button', { name: 'Inference Observatory', exact: true }).click();
      await page.waitForFunction(
        () => location.hash.endsWith('view=observatory') && !!document.querySelector('.obs-pane'),
      );
      await page.getByRole('navigation', { name: 'Project workspace' }).waitFor();
      await page.getByRole('region', { name: 'Diagnostic console' }).waitFor();
      assert.deepEqual(writes, []);
    });
  },
);

test(
  'planning coordination is opt-in, exact, and never a browser scheduler',
  { timeout: 60_000 },
  async () => {
    await withBrowser(async (page, url) => {
      const saved = project(A, 'Coordination fixture', 'Offline notes'),
        writes = [];
      const grantId = 'e'.repeat(32),
        bindingSha256 = '1'.repeat(64);
      const allowedOperations = [
        'DraftSpecification',
        'RecommendTechnologyStack',
        'RecommendArchitectureStyle',
        'DraftPlan',
      ];
      let grant = null;
      const makeGrant = (state, stopReason = null) => ({
        projectId: A,
        grantId,
        revision: 1,
        phase: 'Planning',
        bindingSha256,
        state,
        stopReason,
        createdUtc: time,
        expiresUtc: '2026-12-12T01:00:00Z',
        baseline: {
          projectRevision: 1,
          objectiveSha256: '2'.repeat(64),
          interviewSequence: 0,
          specification: null,
          technologyRevision: 0,
          architectureRevision: 0,
          technologyChoice: null,
          architectureChoice: null,
          architectureSha256: null,
          plan: null,
          runId: null,
          technologyProposalSha256: null,
          architectureProposalSha256: null,
        },
        allowedOperations,
        models: roleKeys
          .slice(0, 3)
          .map((role) => ({ role, name: 'fixture:7b', digest: '3'.repeat(64) })),
        operations: [],
        mayReplay: false,
        executionEnabled: false,
        sourceWriteAuthorized: false,
      });
      await page.route('**/api/**', async (route) => {
        const request = route.request(),
          u = new URL(request.url()),
          path = u.pathname,
          method = request.method();
        const json = (value, status = 200) => route.fulfill({ json: value, status });
        if (path === '/api/local-session')
          return json({ sessionToken: 'd'.repeat(64), lifetimeSeconds: 3600 });
        assert.equal(request.headers().authorization, 'Bearer ' + 'd'.repeat(64));
        if (path.startsWith('/api/activity-hub')) return route.fulfill({ status: 503 });
        if (path === '/api/status')
          return json({
            product: 'CodingAssistant',
            generation: 'v2',
            localOnly: true,
            executionEnabled: false,
          });
        if (path === '/api/features') return json(featureFlags);
        if (path === '/api/projects') return json([saved]);
        if (path === '/api/agents/roster') return json(fixtureRoster);
        assert.ok(path.startsWith('/api/projects/' + A), path);
        const suffix = path.slice(14 + A.length);
        if (method === 'GET') {
          if (!suffix) return json(saved);
          if (suffix === '/activity')
            return json({ events: [], nextAfter: Number(u.searchParams.get('after')) });
          if (suffix === '/agent-models') return json(fixtureModels);
          if (suffix === '/inference-leases') return json({ leases: [] });
          if (suffix === '/coordination')
            return json({ projectId: A, planning: grant, source: null, executionEnabled: false });
          if (suffix === '/coordination/grants/' + grantId) {
            assert.equal(u.searchParams.get('phase'), 'Planning');
            return json(grant);
          }
          const value = emptyJourneyRead(A, suffix);
          if (value !== undefined) return json(value);
        }
        if (method === 'POST') {
          const body = request.postDataJSON();
          writes.push({ suffix, body });
          if (suffix === '/coordination/preview') {
            assert.deepEqual(body, { phase: 'Planning', durationMinutes: 60 });
            grant = makeGrant('Proposed');
            return json(grant);
          }
          if (suffix === '/coordination/approve') {
            assert.deepEqual(body, {
              phase: 'Planning',
              grantId,
              revision: 1,
              bindingSha256,
              confirmation: 'APPROVE COORDINATION ' + bindingSha256,
            });
            grant = makeGrant('Approved');
            return json(grant);
          }
          if (suffix === '/coordination/revoke') {
            assert.deepEqual(body, {
              phase: 'Planning',
              grantId,
              revision: 1,
              bindingSha256,
              confirmation: 'REVOKE COORDINATION ' + bindingSha256,
            });
            grant = makeGrant('Revoked', 'OwnerStopped');
            return json(grant);
          }
        }
        throw Error('Unexpected fixture operation ' + method + ' ' + path);
      });
      await page.goto(url + '#project=' + A + '&view=conversation');
      await page.getByRole('button', { name: 'Team', exact: true }).click();
      const panel = page.getByRole('region', { name: 'Engineering coordination' });
      await panel.getByRole('heading', { name: 'You start every step yourself' }).waitFor();
      assert.equal(writes.length, 0);
      await panel.getByRole('button', { name: 'Show what I would allow' }).click();
      await panel.getByRole('button', { name: 'Allow this' }).waitFor();
      await page.waitForFunction(() => {
        const buttons = [...document.querySelectorAll('main button.primary:not(:disabled)')].filter(
          (b) => b.getClientRects().length,
        );
        return buttons.length === 1 && buttons[0].textContent?.includes('Allow this');
      });
      assert.equal(writes.length, 1);
      await panel.getByRole('button', { name: 'Allow this' }).click();
      await panel.getByRole('heading', { name: 'The team goes on by itself' }).waitFor();
      assert.equal(writes.length, 2);
      await panel.getByRole('button', { name: 'Stop the team', exact: true }).click();
      await panel.getByText('You stopped the team. Everything that was saved is kept.').waitFor();
      assert.deepEqual(
        writes.map((x) => x.suffix),
        ['/coordination/preview', '/coordination/approve', '/coordination/revoke'],
      );
    });
  },
);
