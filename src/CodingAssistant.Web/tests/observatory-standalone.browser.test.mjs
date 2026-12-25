// The standalone /observatory page, which is the other built bundle and the one the CSS
// split made fragile.
//
// observatory.css used to carry page-level resets (:root, *, body) and colour literals.
// Folding the Observatory into the shell moved the resets into standalone.css, imported
// only by this page's entry, and replaced each literal with var(--product-token, #same),
// so the embedded pane follows the shell's palette while this page keeps its own. Nothing
// else covers this page, and all three halves of that arrangement fail quietly: the page
// would still render, just unstyled or wrongly coloured. These tests read the arrangement
// back from the built bundle.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { chromium } from 'playwright';
import { serve } from '../scripts/ui-fixtures.mjs';

async function withStandalone(run) {
  const { server, url } = await serve();
  const browser = await chromium.launch();
  try {
    const page = await browser.newPage({ viewport: { width: 1500, height: 1000 } });
    page.setDefaultTimeout(8000);
    const writes = [];
    await page.route('**/api/**', (route) => {
      const request = route.request();
      // The session-token handshake is how every page of this application authenticates;
      // anything else that is not a read is this page starting work, which it must not.
      const handshake = request.url().endsWith('/api/local-session');
      if (request.method() !== 'GET' && !handshake)
        writes.push(request.method() + ' ' + new URL(request.url()).pathname);
      // No host behind the page: it reports that honestly, which is a state worth loading
      // it in. The styling under test does not depend on what the readback returns.
      return route.fulfill({ status: 404, json: { error: 'No host' } });
    });
    await page.goto(url + 'observatory/');
    await page.getByRole('heading', { name: 'Agent Observatory' }).waitFor();
    await run(page, writes);
  } finally {
    await browser.close();
    await new Promise((r) => server.close(r));
  }
}

test('the standalone page is still served, with its own topbar and project picker', async () => {
  await withStandalone(async (page, writes) => {
    // The chrome the embedded pane drops on purpose is exactly what this page keeps.
    await page.locator('.obs-pane select[aria-labelledby="observatory-project-label"]').waitFor();
    await page.getByRole('button', { name: 'Refresh projects' }).waitFor();
    // Its own destinations, not the shell's rail.
    for (const name of ['Repair coordination', 'Agent Knowledge', 'Agent Capabilities'])
      assert.equal(await page.getByText(name, { exact: true }).count(), 1, 'missing ' + name);
    assert.equal(await page.getByRole('navigation', { name: 'Project workspace' }).count(), 0);
    assert.deepEqual(writes, [], 'opening the page dispatched work');
  });
});

test('the page keeps the resets that moved out of observatory.css', async () => {
  await withStandalone(async (page) => {
    const base = await page.evaluate(() => {
      const root = getComputedStyle(document.documentElement);
      const body = getComputedStyle(document.body);
      return {
        background: root.backgroundColor,
        fontSize: root.fontSize,
        colorScheme: root.colorScheme,
        colour: body.color,
        margin: body.margin,
        // The * rule, read off something the page actually draws.
        boxSizing: getComputedStyle(document.querySelector('.obs-pane button')).boxSizing,
      };
    });
    // standalone.css, and nothing else, puts these on the page.
    assert.deepEqual(base, {
      background: 'rgb(17, 23, 32)',
      fontSize: '13px',
      colorScheme: 'dark',
      colour: 'rgb(227, 234, 243)',
      margin: '0px',
      boxSizing: 'border-box',
    });
  });
});

test('the scoping wrapper is there, so the nested rules still reach the page', async () => {
  await withStandalone(async (page) => {
    // Every rule in observatory.css now sits under .obs-pane. Without this wrapper the
    // page would render with no styling at all and no error to say so.
    const wrapper = await page.evaluate(
      () => document.getElementById('root')?.firstElementChild?.className,
    );
    assert.equal(wrapper, 'obs-pane');
    const styled = await page.evaluate(() => {
      const c = getComputedStyle(document.querySelector('.obs-pane button'));
      return { background: c.backgroundColor, border: c.borderTopColor, fontSize: c.fontSize };
    });
    // A browser default button is none of these. The border is --obs-control-edge, held
    // to 3:1 against this page's own surfaces by contrast.browser.test.mjs.
    assert.deepEqual(styled, {
      background: 'rgb(32, 43, 57)',
      border: 'rgb(120, 136, 157)',
      fontSize: '13px',
    });
  });
});

test('with no shell palette to follow, every token falls back to the page’s own colour', async () => {
  await withStandalone(async (page) => {
    const read = await page.evaluate(() => {
      const c = getComputedStyle(document.querySelector('.obs-pane'));
      const token = (name) => c.getPropertyValue(name).trim();
      return {
        sheets: document.styleSheets.length,
        product: token('--bg'),
        obs: Object.fromEntries(
          [
            '--obs-bg',
            '--obs-surface',
            '--obs-panel',
            '--obs-line',
            '--obs-control-edge',
            '--obs-text',
            '--obs-muted',
          ].map((n) => [n, token(n)]),
        ),
      };
    });
    // The premise: this bundle loads one stylesheet and none of the product's tokens, so
    // the fallback in each var() is what actually paints the page.
    assert.equal(read.sheets, 1, 'the standalone page gained a second stylesheet');
    assert.equal(read.product, '', 'the product palette reached the standalone page');
    assert.deepEqual(read.obs, {
      '--obs-bg': '#111720',
      '--obs-surface': '#17212d',
      '--obs-panel': '#202d3c',
      '--obs-line': '#344358',
      '--obs-control-edge': '#78889d',
      '--obs-text': '#e3eaf3',
      '--obs-muted': '#a9b8ca',
    });
  });
});
