// What a keyboard and a screen reader meet in the shell. These are the checks that found
// real defects when the console was first driven this way: a heading list that skipped a
// level, a control pointing at a panel that was not there, and a live event stream that
// announced nothing. They run on every route so the next page added has to pass them too.
//
// Two notes on method, learned the hard way while writing these:
//  - innerText is empty for anything inside a closed <details> and in some headless
//    layouts, so these read textContent and the browser's own accessibility tree instead.
//  - A control inside a closed <details> is genuinely not rendered and genuinely absent
//    from that tree. That is correct, not a defect, so the tree is the authority here.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import { A, delivery, install, savedRun, serve } from '../scripts/ui-fixtures.mjs';

const ROUTES = [
  'home',
  'conversation',
  'planning',
  'engineering',
  'quality',
  'team',
  'activity',
  'floor',
  'knowledge',
  'mcp',
  'observatory',
  'coordination',
];

async function withRoutes(run) {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    for (const route of ROUTES) {
      const page = await browser.newPage({ viewport: { width: 1600, height: 1000 } });
      await install(page, { view: route, run: savedRun, delivery: delivery() }, () => undefined);
      await page.route('**/api/features', (r) =>
        r.fulfill({
          json: {
            knowledgeEnabled: true,
            mcpFixtureEnabled: true,
            observatoryEnabled: true,
            observatoryRoleCoverageEnabled: false,
            observatoryProtectedCaptureEnabled: false,
            documentationFetchEnabled: true,
          },
        }),
      );
      await page.goto(url + '#project=' + A + '&view=' + route);
      await page.waitForLoadState('networkidle');
      await run(page, route);
      await page.close();
    }
  } finally {
    await browser.close();
    await new Promise((r) => server.close(r));
  }
}

test('every control a reader can reach has a name, on every route', async () => {
  await withRoutes(async (page, route) => {
    const cdp = await page.context().newCDPSession(page);
    await cdp.send('Accessibility.enable');
    const { nodes } = await cdp.send('Accessibility.getFullAXTree');
    const controls = nodes.filter(
      (n) =>
        ['button', 'link', 'textbox', 'combobox', 'checkbox'].includes(n.role?.value) && !n.ignored,
    );
    assert.ok(controls.length > 20, route + ' exposed only ' + controls.length + ' controls');
    const unnamed = controls.filter((n) => !(n.name?.value || '').trim());
    assert.deepEqual(
      unnamed.map((n) => n.role?.value),
      [],
      route + ' has an unnamed control',
    );
  });
});

test('the heading list never skips a level, on every route', async () => {
  await withRoutes(async (page, route) => {
    const levels = await page.evaluate(() =>
      [...document.querySelectorAll('main h1,main h2,main h3,main h4,main h5,main h6')].map(
        (h) => ({
          level: +h.tagName[1],
          text: (h.textContent || '').trim().slice(0, 30),
        }),
      ),
    );
    assert.ok(levels.length, route + ' has no headings at all');
    for (let i = 1; i < levels.length; i++)
      assert.ok(
        levels[i].level - levels[i - 1].level <= 1,
        `${route}: ${levels[i - 1].level} "${levels[i - 1].text}" → ${levels[i].level} "${levels[i].text}"`,
      );
  });
});

test('no control points at an element that is not there', async () => {
  await withRoutes(async (page, route) => {
    const dangling = await page.evaluate(() =>
      [...document.querySelectorAll('[aria-controls],[aria-labelledby],[aria-describedby]')]
        .flatMap((el) =>
          ['aria-controls', 'aria-labelledby', 'aria-describedby']
            .filter((a) => el.hasAttribute(a))
            .flatMap((a) =>
              el
                .getAttribute(a)
                .split(/\s+/)
                .filter((id) => id && !document.getElementById(id))
                .map((id) => a + '="' + id + '"'),
            ),
        )
        .slice(0, 5),
    );
    assert.deepEqual(dangling, [], route + ' has a dead reference');
  });
});

test('the four regions are named, and each tab stop shows where focus is', async () => {
  await withRoutes(async (page, route) => {
    // The shell's own regions, whatever the route draws inside them. Exactly one of
    // each: a second region sharing a name is how the double inspector went unnoticed.
    const regions = [
      ['complementary', 'Projects and navigation'],
      ['complementary', 'Contextual inspector'],
      ['region', 'Session log'],
      ['main', null],
    ];
    for (const [role, name] of regions)
      assert.equal(
        await (name ? page.getByRole(role, { name }) : page.getByRole(role)).count(),
        1,
        route + ' should have exactly one ' + (name ?? role),
      );

    await page.keyboard.press('Tab');
    const invisible = [];
    let stops = 0;
    for (let i = 0; i < 120; i++) {
      const at = await page.evaluate(() => {
        const el = document.activeElement;
        if (!el || el === document.body) return null;
        const s = getComputedStyle(el);
        const r = el.getBoundingClientRect();
        return {
          key: (el.getAttribute('aria-label') || el.textContent || el.tagName).trim().slice(0, 36),
          boxed: r.width > 0 && r.height > 0,
          // Focus must be shown by something other than colour alone.
          shown: s.outlineStyle !== 'none' || /rgb|inset/.test(s.boxShadow),
        };
      });
      if (!at) break;
      stops++;
      if (!at.shown || !at.boxed) invisible.push(at.key);
      await page.keyboard.press('Tab');
    }
    assert.ok(stops > 10, route + ' had only ' + stops + ' tab stops');
    assert.ok(stops < 120, route + ' tab ring did not close');
    assert.deepEqual(invisible, [], route + ' has a tab stop that does not show focus');
  });
});

test('the session log is a log region, and it falls silent when the reader pauses it', async () => {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage({ viewport: { width: 1600, height: 1000 } });
    await install(
      page,
      { view: 'engineering', run: savedRun, delivery: delivery() },
      () => undefined,
    );
    await page.goto(url + '#project=' + A + '&view=engineering');
    const log = page.getByRole('log', { name: 'Saved activity events' });
    await log.waitFor();
    // Live by default: a reader is told when the Host records something.
    assert.equal(await log.getAttribute('aria-live'), 'polite');
    // Pause already holds the display; it holds the announcements with it.
    const session = page.getByRole('region', { name: 'Session log' });
    await session.getByRole('button', { name: 'Pause the event stream' }).click();
    assert.equal(await log.getAttribute('aria-live'), 'off');
    await session.getByRole('button', { name: 'Resume the event stream' }).click();
    assert.equal(await log.getAttribute('aria-live'), 'polite');
    // So does Freeze, which holds a snapshot.
    await session.getByRole('button', { name: 'Freeze a snapshot' }).click();
    assert.equal(await log.getAttribute('aria-live'), 'off');
    // The scroller stays reachable without a mouse.
    assert.equal(await log.getAttribute('tabindex'), '0');
  } finally {
    await browser.close();
    await new Promise((r) => server.close(r));
  }
});
