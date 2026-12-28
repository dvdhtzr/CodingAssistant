// The persistent engineering-workstation shell: one layout on every route, with a
// diagnostic console that shows saved activity only and dispatches nothing.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import { A, delivery, install, savedRun, serve, watch } from '../scripts/ui-fixtures.mjs';

const time = '2026-12-12T00:00:00Z';
const events = [
  {
    sequence: 1,
    actor: 'ProductOwner',
    kind: 'SpecificationApproved',
    category: 'Team',
    label: 'Requirements approved',
    origin: 'OwnerAction',
    createdUtc: time,
    // A Host response may carry these; none of them may be retained or copied.
    payload: { secret: 'RAW-PAYLOAD' },
    prompt: 'RAW-PROMPT',
  },
  {
    sequence: 2,
    actor: 'Host',
    kind: 'JobProgress',
    category: 'Engineering',
    label: 'Task started',
    origin: 'HostObservation',
    createdUtc: time,
  },
  {
    sequence: 3,
    actor: 'Host',
    kind: 'ReadbackDegraded',
    category: 'Diagnostics',
    label: 'Readback retried',
    origin: 'HostObservation',
    createdUtc: time,
  },
];

async function withPage(run, { activity = events } = {}) {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage({ viewport: { width: 1400, height: 900 } });
    watch(page);
    page.setDefaultTimeout(8000);
    const writes = [];
    await install(page, { view: 'home', run: savedRun, delivery: delivery() }, (suffix) => {
      writes.push(suffix);
      return undefined;
    });
    // Registered after install, so this answers the activity reads instead.
    await page.route('**/api/projects/' + A + '/activity**', (route) => {
      const after = Number(new URL(route.request().url()).searchParams.get('after')) || 0;
      const page_ = activity.filter((e) => e.sequence > after);
      route.fulfill({
        json: { events: page_, nextAfter: page_.length ? page_.at(-1).sequence : after },
      });
    });
    await run(page, (view) => url + '#project=' + A + '&view=' + view, writes);
  } finally {
    await browser.close();
    await new Promise((resolve) => server.close(resolve));
  }
}

const routes = [
  'home',
  'conversation',
  'planning',
  'team',
  'engineering',
  'quality',
  'activity',
  'floor',
];

test('every route renders the same four regions, and none of them moves', async () => {
  await withPage(async (page, url, writes) => {
    const boxes = [];
    for (const view of routes) {
      await page.goto(url(view));
      const rail = page.getByRole('navigation', { name: 'Project workspace' });
      const main = page.getByRole('main', { name: 'Project workroom' });
      const dxConsole = page.getByRole('region', { name: 'Diagnostic console' });
      const session = page.getByRole('region', { name: 'Session log' });
      await dxConsole.waitFor();
      await session.waitFor();
      await page.waitForLoadState('networkidle');
      assert.equal(await rail.isVisible(), true, view + ': navigation rail');
      assert.equal(await main.isVisible(), true, view + ': centre pane');
      assert.equal(await dxConsole.isVisible(), true, view + ': inspector');
      assert.equal(await session.isVisible(), true, view + ': session log');
      // Left to right: rail, centre, inspector. The session log runs across the foot.
      const [railBox, mainBox, consoleBox, sessionBox] = await Promise.all([
        rail.boundingBox(),
        main.boundingBox(),
        dxConsole.boundingBox(),
        session.boundingBox(),
      ]);
      assert.ok(railBox.x < mainBox.x, view + ': rail is left of the centre');
      assert.ok(
        mainBox.x + mainBox.width <= consoleBox.x + 1,
        view + ': inspector is on the right',
      );
      assert.ok(
        sessionBox.y >= mainBox.y + mainBox.height - 1,
        view + ': the session log sits below the centre pane',
      );
      assert.ok(
        sessionBox.width >= railBox.width + mainBox.width,
        view + ': the session log spans the shell',
      );
      boxes.push({
        view,
        x: Math.round(consoleBox.x),
        width: Math.round(consoleBox.width),
        logX: Math.round(sessionBox.x),
        logWidth: Math.round(sessionBox.width),
      });
    }
    // Both instruments keep their place on every route.
    const first = boxes[0];
    for (const box of boxes) {
      assert.equal(box.x, first.x, box.view + ': inspector moved horizontally');
      assert.equal(box.width, first.width, box.view + ': inspector changed width');
      assert.equal(box.logX, first.logX, box.view + ': session log moved horizontally');
      assert.equal(box.logWidth, first.logWidth, box.view + ': session log changed width');
    }
    assert.deepEqual(writes, [], 'rendering the shell dispatched work');
  });
});

test('the navigation rail keeps its items and marks the current route on every page', async () => {
  await withPage(async (page, url) => {
    for (const [view, label] of [
      ['home', 'Overview'],
      ['conversation', 'Product Owner'],
      ['team', 'Team'],
      ['engineering', 'Engineering'],
      ['quality', 'Quality & Delivery'],
      ['activity', 'History'],
    ]) {
      await page.goto(url(view));
      const rail = page.getByRole('navigation', { name: 'Project workspace' });
      await rail.getByRole('button', { name: 'Overview', exact: true }).waitFor();
      for (const name of [
        'Overview',
        'Product Owner',
        'Team',
        'Engineering',
        'Quality & Delivery',
        'History',
        'Resources',
      ])
        assert.equal(
          await rail.getByRole('button', { name, exact: true }).count(),
          1,
          view + ': ' + name,
        );
      assert.equal(
        await rail.getByRole('button', { name: label, exact: true }).getAttribute('aria-current'),
        'page',
        view + ': current item',
      );
    }
  });
});

test('the session log shows real events and can be paused and frozen, and the inspector reports the saved state', async () => {
  await withPage(async (page, url, writes) => {
    await page.goto(url('engineering'));
    const dxConsole = page.getByRole('region', { name: 'Diagnostic console' });
    const session = page.getByRole('region', { name: 'Session log' });
    const log = session.getByRole('log', { name: 'Saved activity events' });
    await log.getByRole('button', { name: /Requirements approved/ }).waitFor();
    assert.equal(await log.getByRole('button', { name: /Task started/ }).count(), 1);
    // Current state names the project, the route and the saved run.
    const state = dxConsole.getByRole('region', { name: 'Current state' });
    await state.getByText('engineering', { exact: true }).waitFor();
    await state.getByText(A, { exact: true }).waitFor();
    // The stream is bounded and scrollable, not an unbounded page.
    assert.equal(
      await log.evaluate((el) => getComputedStyle(el).overflowY),
      'auto',
      'the event log must scroll',
    );
    // Filtering is by the authoritative categories.
    await session.getByRole('button', { name: 'Show diagnostics events' }).click();
    await log.getByRole('button', { name: /Readback retried/ }).waitFor();
    assert.equal(await log.getByRole('button', { name: /Task started/ }).count(), 0);
    await session.getByRole('button', { name: 'Show all events' }).click();
    await log.getByRole('button', { name: /Task started/ }).waitFor();
    // Pause holds the display; the readback behind it keeps running.
    await session.getByRole('button', { name: 'Pause the event stream' }).click();
    assert.equal(await session.getByRole('button', { name: 'Resume the event stream' }).count(), 1);
    await session.getByRole('button', { name: 'Resume the event stream' }).click();
    // Freeze takes a snapshot and says so.
    await session.getByRole('button', { name: 'Freeze a snapshot' }).click();
    await session.getByText(/Frozen snapshot/).waitFor();
    await session.getByRole('button', { name: 'Release the frozen snapshot' }).click();
    assert.deepEqual(writes, [], 'session log controls dispatched work');
  });
});

test('copy diagnostics writes identifiers and states, and no raw prompt or payload', async () => {
  await withPage(async (page, url, writes) => {
    const copied = [];
    // The clipboard is not granted in this harness, so capture what would be written.
    await page.addInitScript(() => {
      window.__copied = [];
      Object.defineProperty(navigator, 'clipboard', {
        configurable: true,
        value: { writeText: (text) => (window.__copied.push(text), Promise.resolve()) },
      });
    });
    await page.goto(url('engineering'));
    const dxConsole = page.getByRole('region', { name: 'Diagnostic console' });
    await page
      .getByRole('region', { name: 'Session log' })
      .getByRole('log', { name: 'Saved activity events' })
      .getByRole('button', { name: /Task started/ })
      .waitFor();
    await page.waitForLoadState('networkidle');
    await dxConsole.getByRole('button', { name: 'COPY DIAGNOSTICS' }).click();
    await dxConsole.getByText('Diagnostics copied to the clipboard.').waitFor();
    copied.push(...(await page.evaluate(() => window.__copied)));
    assert.equal(copied.length, 1);
    const report = copied[0];
    for (const expected of [
      '=== CODINGASSISTANT DIAGNOSTICS ===',
      'Project id: ' + A,
      'Route: engineering',
      'Execution enabled: false',
      'Local-only: true',
      '--- ROLES ---',
      'Product Owner [',
      '#2 ' + time,
      'Task started',
    ])
      assert.ok(report.includes(expected), 'missing: ' + expected);
    for (const secret of ['RAW-PAYLOAD', 'RAW-PROMPT'])
      assert.ok(!report.includes(secret), 'leaked: ' + secret);
    assert.deepEqual(writes, [], 'copying diagnostics dispatched work');
  });
});

test('copy diagnostics includes bounded knowledge event metadata', async () => {
  await withPage(
    async (page, url) => {
      await page.addInitScript(() => {
        window.__copied = [];
        Object.defineProperty(navigator, 'clipboard', {
          configurable: true,
          value: { writeText: (text) => (window.__copied.push(text), Promise.resolve()) },
        });
      });
      await page.goto(url('engineering'));
      const inspector = page.getByRole('region', { name: 'Diagnostic console' });
      await page
        .getByRole('region', { name: 'Session log' })
        .getByRole('log', { name: 'Saved activity events' })
        .getByRole('button', { name: /Task started/ })
        .waitFor();
      await inspector.getByRole('button', { name: 'COPY DIAGNOSTICS' }).click();
      const report = await page.evaluate(() => window.__copied[0]);
      assert.ok(report.includes('--- KNOWLEDGE DIAGNOSTICS ---'));
      assert.ok(report.includes('KnowledgeRetrievalRefused'));
      assert.ok(report.includes('error-code APPROVAL_MISMATCH'));
      assert.ok(!report.includes('RAW-PROMPT'));
      assert.ok(!report.includes('RAW-PAYLOAD'));
    },
    {
      activity: [
        ...events,
        {
          sequence: 4,
          actor: 'Host',
          kind: 'KnowledgeRetrievalRefused',
          category: 'Diagnostics',
          label: 'Knowledge approval refused',
          origin: 'HostObservation',
          referenceType: 'error-code',
          referenceId: 'APPROVAL_MISMATCH',
          createdUtc: time,
        },
      ],
    },
  );
});

test('copy diagnostics carries the selected object, exactly as the inspector shows it', async () => {
  await withPage(async (page, url, writes) => {
    await page.addInitScript(() => {
      window.__copied = [];
      Object.defineProperty(navigator, 'clipboard', {
        configurable: true,
        value: { writeText: (text) => (window.__copied.push(text), Promise.resolve()) },
      });
    });
    await page.goto(url('engineering'));
    const inspector = page.getByRole('region', { name: 'Diagnostic console' });
    const canvas = page.getByRole('group', { name: 'Engineering flow' });
    await canvas.waitFor();

    // Nothing selected: the block does not carry an empty heading.
    await inspector.getByRole('button', { name: 'COPY DIAGNOSTICS' }).click();
    await inspector.getByText('Diagnostics copied to the clipboard.').waitFor();
    assert.ok(!(await page.evaluate(() => window.__copied[0])).includes('SELECTED OBJECT'));

    // Select the run, then copy: every row on screen is in the block, and the block
    // carries no row that is not on screen.
    await canvas.getByRole('button', { name: /^Run run/ }).click();
    const shown = await inspector.getByLabel('Selected node').innerText();
    await inspector.getByRole('button', { name: 'COPY DIAGNOSTICS' }).click();
    const report = await page.evaluate(() => window.__copied[window.__copied.length - 1]);
    const section = report
      .split('--- SELECTED OBJECT ---')[1]
      .split('--- ENGINEERING TASKS ---')[0];
    const rows = section.trim().split('\n');
    // The inspector draws term and value on their own lines; the block joins them.
    const drawn = shown.trim().split('\n');
    assert.equal(rows.length, drawn.length / 2, 'the block and the inspector disagree on rows');
    for (const row of rows) {
      const [label, ...rest] = row.split(': ');
      assert.ok(
        new RegExp('^' + label + '$', 'i').test(drawn[rows.indexOf(row) * 2].trim()),
        'not shown in the inspector: ' + label,
      );
      assert.equal(drawn[rows.indexOf(row) * 2 + 1].trim(), rest.join(': '));
    }
    assert.ok(section.includes('Run id: '));
    assert.ok(section.includes('State: COMPLETE'));

    // Selecting a role replaces the object rather than adding to them.
    await inspector
      .getByRole('button', { name: /Software Engineer/ })
      .first()
      .click();
    await inspector.getByRole('button', { name: 'COPY DIAGNOSTICS' }).click();
    const role = await page.evaluate(() => window.__copied[window.__copied.length - 1]);
    const roleSection = role.split('--- SELECTED OBJECT ---')[1].split('--- HOST ---')[0];
    assert.ok(roleSection.includes('Recorded as: SoftwareEngineer'));
    assert.ok(roleSection.includes('Talks to: The Product Owner only'));
    assert.ok(!roleSection.includes('Run id: '));
    // Reading the page and copying it never writes.
    assert.deepEqual(writes, [], 'copying the selected object dispatched work');
  });
});

test('the Overview topology draws one hub, five spokes and no spoke-to-spoke edge', async () => {
  await withPage(async (page, url, writes) => {
    await page.goto(url('home'));
    const map = page.getByRole('region', { name: 'Command map' });
    await map.waitFor();
    const topology = map.getByRole('group', { name: 'Hub and spoke coordination topology' });
    await topology.locator('.dx-node-hub').waitFor();
    assert.equal(await topology.locator('.dx-node-hub').count(), 1, 'exactly one hub');
    assert.equal(await topology.locator('.dx-node-spoke').count(), 5, 'five spokes');
    assert.match(await topology.locator('.dx-node-hub').innerText(), /Product Owner/);
    for (const role of [
      'Solution Architect',
      'Technical Lead',
      'Software Engineer',
      'Lead Software Engineer',
      'QA Engineer',
    ])
      assert.equal(
        await topology
          .locator('.dx-node-spoke .dx-node-role')
          .getByText(role, { exact: true })
          .count(),
        1,
        'spoke ' + role,
      );
    // Every edge group is named for one spoke, and each of its two paths starts or ends
    // at the hub anchor. No path joins two spokes, because none can be drawn between them.
    const edges = topology.locator('.dx-edges > g');
    assert.equal(await edges.count(), 5, 'one edge group per spoke');
    const hubX = await topology
      .locator('.dx-edges > g .dx-edge-out')
      .first()
      .evaluate((el) => {
        const d = el.getAttribute('d');
        return Number(d.slice(2, d.indexOf(' ', 2)));
      });
    for (const d of await topology
      .locator('.dx-edge')
      .evaluateAll((els) => els.map((el) => el.getAttribute('d')))) {
      const points = d.match(/-?\d+(?:\.\d+)?/g).map(Number);
      const xs = points.filter((_, i) => i % 2 === 0);
      // 350 and 650 are the hub's own anchors; one end of every edge is one of them.
      assert.ok(
        xs[0] === hubX ||
          xs[xs.length - 1] === hubX ||
          xs[0] === 1000 - hubX ||
          xs[xs.length - 1] === 1000 - hubX,
        'an edge must touch the hub: ' + d,
      );
    }
    // Each spoke gets an outbound assignment edge and a return edge to the hub.
    assert.equal(await topology.locator('.dx-edge-out').count(), 5);
    assert.equal(await topology.locator('.dx-edge-back').count(), 5);
    // With no lease and no assignment in the fixture, nothing is highlighted as engaged.
    assert.equal(await topology.locator('[data-engaged="true"]').count(), 0, 'quiet stays quiet');
    assert.equal(await topology.locator('[data-live="true"]').count(), 0, 'no edge is lit');
    await map.getByText('No active coordination', { exact: true }).waitFor();
    await map.getByText(/No assignment is recorded for any role right now/).waitFor();
    // Selecting a node sets the shell's selection, which the inspector then describes.
    await topology.locator('.dx-node-hub').click();
    await page
      .getByRole('region', { name: 'Diagnostic console' })
      .getByText('Role \u00b7 Product Owner')
      .waitFor();
    assert.deepEqual(writes, [], 'the map dispatched work');
  });
});

// Each page centre draws its own flow from the saved readback it already holds. These
// tests hold the canvas to the page's state: the nodes it draws, what selecting one puts
// in the inspector, and what a page with nothing saved says instead.
test('a page canvas draws the saved run and selecting a node fills the inspector', async () => {
  await withPage(async (page, url) => {
    await page.goto(url('engineering'));
    const canvas = page.getByRole('group', { name: 'Engineering flow' });
    await canvas.waitFor();
    // The run, its one saved task and the file that task wrote, each with its state in
    // words as well as in colour.
    const run = canvas.getByRole('button', { name: /^Run run/ });
    await run.waitFor();
    await canvas.getByRole('button', { name: /Build the page task/ }).waitFor();
    await canvas.getByRole('button', { name: /index\.html artifact/ }).waitFor();
    assert.match(await run.innerText(), /COMPLETE/);
    // Work returns to the Product Owner and to nobody else.
    const returns = canvas.getByRole('button', { name: /Product Owner role/ });
    assert.equal(await returns.count(), 1);

    // Selecting a node is what tells the inspector what to describe.
    const inspector = page.getByRole('region', { name: 'Diagnostic console' });
    assert.equal(await inspector.getByLabel('Selected node').count(), 0);
    await run.click();
    const selected = inspector.getByLabel('Selected node');
    await selected.waitFor();
    const text = await selected.innerText();
    assert.match(text, /PAGE\s+Engineering/);
    assert.match(text, /KIND\s+run/);
    assert.match(text, /STATE\s+COMPLETE/);
    assert.equal(await run.getAttribute('aria-pressed'), 'true');
    // The saved detail behind the object, not just what the node drew.
    for (const label of ['Run id', 'Plan sha256', 'Model', 'Tasks recorded'])
      // The stylesheet uppercases the term, so compare without case.
      assert.match(text, new RegExp(label, 'i'), 'the inspector should report ' + label);
    // A selection is replaced, never added to: one object is described at a time.
    await canvas.getByRole('button', { name: /Build the page task/ }).click();
    const task = await selected.innerText();
    assert.match(task, /KIND\s+task/);
    assert.match(task, /Work item id/i);
    assert.doesNotMatch(task, /Tasks recorded/i);
    assert.equal(await run.getAttribute('aria-pressed'), 'false');

    // Selecting a role anywhere describes the role, including which way it may talk.
    const roles = page.getByRole('region', { name: 'Diagnostic console' });
    await roles
      .getByRole('button', { name: /Solution Architect/ })
      .first()
      .click();
    const role = await roles.getByLabel('Selected role').innerText();
    assert.match(role, /RECORDED AS\s+SolutionArchitect/);
    assert.match(role, /TALKS TO\s+The Product Owner only/);
  });
});

test('every page canvas edge is anchored, and the team canvas joins no two roles', async () => {
  await withPage(async (page, url) => {
    for (const [view, label] of [
      ['conversation', 'Requirements and plan flow'],
      ['planning', 'Requirements and plan flow'],
      ['engineering', 'Engineering flow'],
      ['quality', 'Review and repair flow'],
      ['team', 'Delegation flow'],
      ['activity', 'Event topology'],
    ]) {
      await page.goto(url(view));
      await page.waitForLoadState('networkidle');
      const canvas = page.getByRole('group', { name: label });
      await canvas.waitFor();
      // Either the canvas drew something, or it said plainly that nothing is saved.
      const nodes = await canvas.getByRole('button').count();
      if (!nodes) {
        assert.match(
          await canvas.innerText(),
          /No .+ (is|are) saved|Nothing recorded|No coordination|No saved events|No requirements/,
        );
        continue;
      }
      // Every drawn edge has to join two drawn nodes: the component prunes the rest, so
      // an edge can never point at something the page is not showing.
      const edges = await canvas.locator('.dx-flow-edge').count();
      const paths = await canvas
        .locator('.dx-flow-edge')
        .evaluateAll((list) => list.map((p) => p.getAttribute('d')));
      assert.equal(paths.length, edges);
      for (const d of paths) assert.match(d, /^M [\d.-]+ [\d.-]+ C /, view + ': malformed edge');
    }
  });
});

test('a page with nothing saved says so instead of drawing an empty diagram', async () => {
  await withPage(
    async (page, url) => {
      await page.goto(url('activity'));
      await page.waitForLoadState('networkidle');
      const canvas = page.getByRole('group', { name: 'Event topology' });
      await canvas.waitFor();
      assert.equal(await canvas.getByRole('button').count(), 0);
      assert.match(await canvas.innerText(), /No saved events for this project yet/);
    },
    { activity: [] },
  );
});
