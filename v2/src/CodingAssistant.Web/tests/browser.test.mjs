// TEST-ONLY fixture server and intercepted API; never used by the production host.
// The actual SignalR path is qualified separately by Host ActivityTests and owner-host acceptance.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';

const root = fileURLToPath(new URL('../../CodingAssistant.Host/wwwroot/observatory/', import.meta.url));
const project = 'a'.repeat(32);
const other = 'b'.repeat(32);
const run = 'c'.repeat(32);
const makeEvent = (sequence, kind, actor, label) => ({
  sequence, kind, actor, label, category: 'Engineering', origin: 'HostObservation',
  toActor: null, referenceType: 'EngineeringRun', referenceId: run, referenceSequence: null,
  sourceSha256: null, model: 'fixture:7b', payload: {}, createdUtc: '2026-12-04T12:00:00Z',
});

test('built AO1 workspace renders fixture evidence, freezes presentation, filters and isolates projects', { timeout: 60_000 }, async () => {
  const server = createServer(async (req, res) => {
    const path = new URL(req.url, 'http://127.0.0.1').pathname;
    const asset = /^\/observatory\/assets\/([A-Za-z0-9_-]+\.(?:js|css))$/.exec(path);
    const file = path === '/observatory' ? 'index.html' : asset ? join('assets', asset[1]) : null;
    if (!file) { res.writeHead(404).end(); return; }
    try {
      const content = await readFile(join(root, file));
      res.writeHead(200, {
        'Content-Type': file.endsWith('.js') ? 'text/javascript' : file.endsWith('.css') ? 'text/css' : 'text/html',
        'Content-Security-Policy': "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'",
        'Cache-Control': 'no-store',
      }).end(content);
    } catch { res.writeHead(404).end(); }
  });
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  let browser;
  try {
    browser = await chromium.launch();
    const page = await browser.newPage({ viewport: { width: 1920, height: 1080 } });
    let events = [makeEvent(2, 'TaskAssignment', 'TechnicalLead', 'TEST FIXTURE assignment'),
      makeEvent(8, 'TaskCompleted', 'SoftwareEngineer', 'TEST FIXTURE source saved')];
    const requests = [];
    const unexpected = [];
    let readbacks = 0;
    await page.route('**/api/**', async route => {
      const request = route.request();
      const url = new URL(request.url());
      const path = url.pathname;
      requests.push([request.method(), path]);
      const json = value => route.fulfill({ json: value });
      if (path === '/api/local-session') return json({ sessionToken: 'a'.repeat(64), lifetimeSeconds: 3600 });
      if (path.startsWith('/api/activity-hub')) return route.fulfill({ status: 503 });
      if (path === '/api/projects' && url.searchParams.get('limit') === '100') return json([{ id: project, title: 'TEST FIXTURE — project A' }, { id: other, title: 'TEST FIXTURE — project B' }]);
      const match = /^\/api\/projects\/([a-f0-9]{32})\/(activity|inference-leases|agent-models)$/.exec(path);
      if (!match) { unexpected.push(path); return route.fulfill({ status: 404 }); }
      if (match[2] === 'activity') {
        readbacks++;
        const after = Number(url.searchParams.get('after') ?? 0);
        const rows = match[1] === project ? events.filter(e => e.sequence > after) : [];
        return json({ events: rows, nextAfter: rows.at(-1)?.sequence ?? after });
      }
      return json(match[2] === 'inference-leases' ? { leases: [] } : { agents: [] });
    });
    const url = 'http://127.0.0.1:' + server.address().port + '/observatory';
    await page.goto(url);
    await page.getByText('Degraded', { exact: true }).waitFor();
    await page.getByRole('button', { name: /#8/ }).click();
    await page.getByRole('heading', { name: 'TEST FIXTURE source saved' }).waitFor();
    assert.equal(await page.locator('.agent-strip .agent').count(), 6);
    assert.equal(await page.evaluate(() => document.documentElement.scrollHeight <= window.innerHeight), true);
    await page.getByRole('combobox', { name: 'Run', exact: true }).selectOption(run);
    await page.getByRole('combobox', { name: 'Actor', exact: true }).selectOption('SoftwareEngineer');
    assert.equal(await page.locator('.event').count(), 1);
    await page.getByRole('button', { name: 'Clear filters' }).click();
    await page.getByRole('button', { name: 'Pause display' }).click();
    const before = readbacks;
    events = [...events, makeEvent(13, 'EngineeringRunCompleted', 'SoftwareEngineer', 'TEST FIXTURE later event')];
    const deadline = Date.now() + 15_000;
    while (readbacks === before && Date.now() < deadline) await new Promise(r => setTimeout(r, 50));
    assert.ok(readbacks > before, 'readback continues while presentation is paused');
    assert.equal(await page.getByRole('button', { name: /#13/ }).count(), 0);
    await page.getByRole('button', { name: 'Return live' }).click();
    await page.getByRole('button', { name: /#13/ }).waitFor();
    await page.reload();
    await page.getByRole('button', { name: /#13/ }).waitFor();
    await page.getByRole('button', { name: /#13/ }).click();
    await page.getByRole('heading', { name: 'TEST FIXTURE later event' }).waitFor();
    const projectSelect = page.getByRole('combobox', { name: 'Project', exact: true });
    assert.equal(await projectSelect.inputValue(), project);
    assert.equal(await page.getByRole('combobox', { name: 'Category', exact: true }).count(), 1);
    const otherReadback = page.waitForResponse(response =>
      new URL(response.url()).pathname === '/api/projects/' + other + '/activity' && response.ok());
    await projectSelect.selectOption(other);
    await otherReadback;
    await page.getByText('Degraded', { exact: true }).waitFor();
    assert.equal(await projectSelect.inputValue(), other);
    assert.equal(await page.locator('.event').count(), 0);
    assert.equal(await page.getByRole('heading', { name: 'TEST FIXTURE later event' }).count(), 0);
    await projectSelect.selectOption(project);
    await page.getByRole('button', { name: /#13/ }).waitFor();
    assert.equal(await page.locator('.event').count(), 3);
    assert.deepEqual(unexpected, []);
    assert.ok(requests.every(([method, path]) => method === 'GET' || path === '/api/local-session' || path.startsWith('/api/activity-hub')));
  } finally {
    await browser?.close();
    await new Promise(resolve => server.close(resolve));
  }
});
