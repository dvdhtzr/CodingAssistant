// Test-only built-product fixture. Real Host contracts and auth are tested separately.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';

const root = fileURLToPath(new URL('../../CodingAssistant.Host/wwwroot/product/', import.meta.url));
const A = 'a'.repeat(32), B = 'b'.repeat(32), C = 'c'.repeat(32);
const time = '2026-12-12T00:00:00Z';
const project = (id, title, objective) => ({ id, title, objective, createdUtc: time, revision: 1 });
const featureFlags = { knowledgeEnabled: false, mcpFixtureEnabled: false, observatoryEnabled: false,
  observatoryRoleCoverageEnabled: false, observatoryProtectedCaptureEnabled: false };

async function withBrowser(run) {
  const server = createServer(async (req, res) => {
    const path = new URL(req.url, 'http://127.0.0.1').pathname;
    const asset = /^\/product\/assets\/([A-Za-z0-9_-]+\.(?:js|css))$/.exec(path);
    const file = path === '/' ? 'product.html' : asset ? join('assets', asset[1]) : null;
    if (!file) { res.writeHead(404).end(); return; }
    try {
      const body = await readFile(join(root, file));
      res.writeHead(200, {
        'Content-Type': file.endsWith('.js') ? 'text/javascript' : file.endsWith('.css') ? 'text/css' : 'text/html',
        'Content-Security-Policy': "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'",
        'Cache-Control': 'no-store',
      }).end(body);
    } catch { res.writeHead(404).end(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let browser;
  try {
    browser = await chromium.launch();
    const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
    await run(page, 'http://127.0.0.1:' + server.address().port + '/');
  } finally {
    await browser?.close();
    await new Promise(resolve => server.close(resolve));
  }
}

test('built studio creates, switches, reloads and deletes exact projects without cross-project or payload leakage', { timeout: 60_000 }, async () => {
  await withBrowser(async (page, url) => {
    const records = new Map([[A, project(A, 'Fixture A', 'Objective A')], [B, project(B, 'Fixture B', 'Objective B')]]);
    const writes = [], unexpected = [];
    let busyDelete = true, loseCreateResponse = true, slowA = false;
    let pendingA;
    const aStarted = new Promise(resolve => { pendingA = resolve; });
    await page.route('**/api/**', async route => {
      const request = route.request(), u = new URL(request.url()), path = u.pathname, method = request.method();
      const json = (value, status = 200) => route.fulfill({ json: value, status });
      if (path === '/api/local-session') return json({ sessionToken: 'd'.repeat(64), lifetimeSeconds: 3600 });
      assert.equal(request.headers().authorization, 'Bearer ' + 'd'.repeat(64));
      assert.equal(u.searchParams.has('access_token'), false);
      if (path.startsWith('/api/activity-hub')) return route.fulfill({ status: 503 });
      if (path === '/api/status') return json({ product: 'CodingAssistant', generation: 'v2', localOnly: true, executionEnabled: false });
      if (path === '/api/features') return json(featureFlags);
      if (path === '/api/projects' && method === 'GET') return json([...records.values()]);
      if (path === '/api/projects' && method === 'POST') {
        const body = request.postDataJSON();
        writes.push(body);
        assert.match(body.requestId, /^[a-f0-9]{32}$/);
        const saved = project(C, body.title, body.objective);
        records.set(C, saved);
        if (loseCreateResponse) { loseCreateResponse = false; return route.abort('failed'); }
        return json(saved, 201);
      }
      const match = /^\/api\/projects\/([a-f0-9]{32})(\/activity)?$/.exec(path);
      if (match) {
        const [, id, activity] = match;
        const saved = records.get(id);
        if (!saved) return json({ error: 'NOT_FOUND' }, 404);
        if (activity) {
          const after = Number(u.searchParams.get('after'));
          const events = after < 2 ? [{ sequence: 2, label: 'Saved activity ' + saved.title, kind: 'JobSucceeded', actor: 'Host',
            category: 'Engineering', origin: 'HostObservation', createdUtc: time, payload: { private: 'secret-canary' } }] : [];
          return json({ events, nextAfter: events.length ? 2 : after });
        }
        if (method === 'DELETE') {
          if (busyDelete) return json({ error: 'PROJECT_BUSY' }, 409);
          records.delete(id); return route.fulfill({ status: 204 });
        }
        if (method === 'GET') {
          if (id === A && slowA) {
            pendingA();
            await new Promise(resolve => setTimeout(resolve, 1000));
            try { return await json(saved); } catch { return; }
          }
          return json(saved);
        }
      }
      unexpected.push(method + ' ' + path);
      return route.fulfill({ status: 404 });
    });
    await page.goto(url);
    await page.getByRole('heading', { name: 'Build software with your team.' }).waitFor();
    assert.equal(await page.getByText('Observatory not enabled').count(), 1);
    await page.getByRole('button', { name: 'Fixture A', exact: true }).click();
    await page.getByText('Objective A', { exact: true }).waitFor();
    await page.getByRole('button', { name: 'Fixture B', exact: true }).click();
    await page.getByText('Objective B', { exact: true }).waitFor();
    slowA = true;
    await page.getByRole('button', { name: 'Fixture A', exact: true }).click();
    await aStarted;
    await page.getByRole('button', { name: 'Fixture B', exact: true }).click();
    await page.getByText('Objective B', { exact: true }).waitFor();
    await page.waitForTimeout(1200);
    assert.equal(await page.getByText('Objective A', { exact: true }).count(), 0);
    await page.getByText('Saved activity Fixture B', { exact: true }).waitFor();
    assert.equal(await page.getByText('secret-canary').count(), 0);
    await page.reload();
    await page.getByText('Objective B', { exact: true }).waitFor();
    if (await page.getByRole('button', { name: 'Switch to light theme' }).count())
      await page.getByRole('button', { name: 'Switch to light theme' }).click();
    else await page.getByRole('button', { name: 'Switch to dark theme' }).click();
    const theme = await page.locator('html').getAttribute('data-theme');
    await page.reload();
    await page.getByText('Objective B', { exact: true }).waitFor();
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
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true);
    assert.deepEqual(unexpected, []);
  });
});

test('manual owner token uses only Authorization and is not persisted', { timeout: 45_000 }, async () => {
  await withBrowser(async (page, url) => {
    const token = 'e'.repeat(64);
    let authenticated = 0;
    await page.route('**/api/**', async route => {
      const req = route.request(), u = new URL(req.url());
      if (u.pathname === '/api/local-session') return route.fulfill({ status: 404 });
      assert.equal(req.headers().authorization, 'Bearer ' + token);
      assert.equal(req.url().includes(token), false);
      authenticated++;
      if (u.pathname === '/api/status') return route.fulfill({ json: { product: 'CodingAssistant', generation: 'v2', localOnly: true, executionEnabled: false } });
      if (u.pathname === '/api/features') return route.fulfill({ json: featureFlags });
      if (u.pathname === '/api/projects') return route.fulfill({ json: [] });
      return route.fulfill({ status: 503 });
    });
    await page.goto(url);
    await page.getByLabel('Configured owner token').fill(token);
    await page.getByRole('button', { name: 'Connect', exact: true }).click();
    await page.getByRole('heading', { name: 'Build software with your team.' }).waitFor();
    assert.equal(authenticated, 3);
    assert.equal(await page.evaluate(t => JSON.stringify(localStorage).includes(t) || JSON.stringify(sessionStorage).includes(t), token), false);
    await page.reload();
    await page.getByLabel('Configured owner token').waitFor();
  });
});
