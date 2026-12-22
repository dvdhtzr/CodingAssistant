// Built UI control: fake API only, no model or owner authorization.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';

const root = fileURLToPath(
  new URL('../../CodingAssistant.Host/wwwroot/observatory/', import.meta.url),
);
const project = 'a'.repeat(32),
  other = 'b'.repeat(32),
  hash = 'f'.repeat(64),
  digest = 'c'.repeat(64);
const phrase = (prefix) => prefix + ' ' + hash;

test(
  'MCP workspace requires distinct confirmations, renders inert data and isolates projects',
  { timeout: 60_000 },
  async () => {
    const server = createServer(async (req, res) => {
      const path = new URL(req.url, 'http://127.0.0.1').pathname;
      const asset = /^\/observatory\/assets\/([A-Za-z0-9_-]+\.(?:js|css))$/.exec(path);
      const file = path === '/observatory' ? 'index.html' : asset ? join('assets', asset[1]) : null;
      if (!file) {
        res.writeHead(404).end();
        return;
      }
      try {
        res
          .writeHead(200, {
            'Content-Type': file.endsWith('.js')
              ? 'text/javascript'
              : file.endsWith('.css')
                ? 'text/css'
                : 'text/html',
            'Content-Security-Policy':
              "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'; form-action 'none'",
          })
          .end(await readFile(join(root, file)));
      } catch {
        res.writeHead(404).end();
      }
    });
    await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
    let browser;
    try {
      browser = await chromium.launch();
      const page = await browser.newPage({ viewport: { width: 1440, height: 1000 } });
      const writes = [],
        unexpected = [];
      const mcp = '/api/projects/' + project + '/mcp-fixture';
      const fact = '<img src=x onerror=alert(1)> inert fixture fact';
      const preview = {
        endpoint: 'http://127.0.0.1:5197/mcp',
        role: 'SoftwareEngineer',
        purpose: 'AK2.ReadOnlyFixture',
        model: 'qwen3.5:9b',
        modelDigest: digest,
        approvalSha256: hash,
        schemaSha256: hash,
        tool: 'lookup_fixture_fact',
      };
      let grant = null;
      await page.route('**/api/**', async (route) => {
        const req = route.request(),
          p = new URL(req.url()).pathname;
        const json = (value) => route.fulfill({ json: value });
        if (p === '/api/local-session')
          return json({ sessionToken: 'a'.repeat(64), lifetimeSeconds: 3600 });
        assert.equal(req.headers().authorization, 'Bearer ' + 'a'.repeat(64));
        if (p === '/api/projects')
          return json([
            { id: project, title: 'Project A' },
            { id: other, title: 'Project B' },
          ]);
        if (p.endsWith('/mcp-fixture/grants'))
          return json(p.startsWith(mcp) && grant ? [grant] : []);
        if (p === mcp + '/grants/preview')
          return json({ ...preview, confirmation: phrase('APPROVE MCP FIXTURE') });
        if (p === mcp + '/grants/approve') {
          const body = req.postDataJSON();
          assert.equal(body.confirmation, phrase('APPROVE MCP FIXTURE'));
          writes.push('approve');
          grant = { ...preview, grantId: body.grantId, state: 'Approved', revokedUtc: null };
          return json(grant);
        }
        if (p === mcp + '/invocations/preview') {
          assert.equal(req.postDataJSON().grantId, grant.grantId);
          return json({
            confirmation: phrase('AUTHORIZE MCP FIXTURE INVOCATION'),
            question: 'Journal fact?',
            invocationSha256: hash,
          });
        }
        if (p === mcp + '/invocations/run') {
          const body = req.postDataJSON();
          assert.equal(body.confirmation, phrase('AUTHORIZE MCP FIXTURE INVOCATION'));
          assert.equal(body.grantId, grant.grantId);
          assert.equal(body.approvalSha256, hash);
          writes.push('run');
          grant = {
            ...grant,
            state: 'Completed',
            invocationId: body.invocationId,
            invocationSha256: hash,
            selectionLeaseId: project,
            continuationLeaseId: other,
            resultSha256: hash,
          };
          return json({
            fact,
            resultSha256: hash,
            selectionLeaseId: project,
            continuationLeaseId: other,
            executionEnabled: false,
          });
        }
        if (p === mcp + '/grants/revoke-preview')
          return json({ confirmation: phrase('REVOKE MCP FIXTURE') });
        if (p === mcp + '/grants/revoke') {
          assert.equal(req.postDataJSON().confirmation, phrase('REVOKE MCP FIXTURE'));
          writes.push('revoke');
          grant = { ...grant, revokedUtc: '2026-12-10T00:00:00Z' };
          return route.fulfill({ status: 204 });
        }
        unexpected.push([req.method(), p]);
        return route.fulfill({ status: 404 });
      });
      await page.goto(
        'http://127.0.0.1:' + server.address().port + '/observatory?workspace=mcp#mcp',
      );
      await page.getByRole('heading', { name: 'Agent Capabilities (MCP)' }).waitFor();
      await page.getByText('No MCP fixture grants.').waitFor();
      async function confirm(operation, confirmation) {
        const button = page.getByRole('button', { name: 'Confirm ' + operation, exact: true });
        await button.waitFor();
        assert.equal(await button.isDisabled(), true);
        await page.getByLabel('Owner confirmation').fill('wrong');
        assert.equal(await button.isDisabled(), true);
        await page.getByLabel('Owner confirmation').fill(confirmation);
        await button.click();
      }
      await page.getByRole('button', { name: 'Preview fixture grant' }).click();
      assert.deepEqual(writes, []);
      await confirm('grants/approve', phrase('APPROVE MCP FIXTURE'));
      await page.getByRole('heading', { name: 'lookup_fixture_fact · Approved' }).waitFor();
      await page.getByRole('button', { name: 'Preview fixture invocation' }).click();
      await confirm('invocations/run', phrase('AUTHORIZE MCP FIXTURE INVOCATION'));
      await page.getByRole('heading', { name: 'Returned fixture fact' }).waitFor();
      await page.getByRole('heading', { name: 'lookup_fixture_fact · Completed' }).waitFor();
      assert.equal(await page.locator('pre').filter({ hasText: fact }).count(), 1);
      assert.equal(await page.locator('img[src=x]').count(), 0);
      assert.equal(
        await page.getByRole('button', { name: 'Preview fixture invocation' }).isDisabled(),
        true,
      );
      await page.getByRole('button', { name: 'Preview revocation' }).click();
      await confirm('grants/revoke', phrase('REVOKE MCP FIXTURE'));
      await page
        .getByRole('heading', { name: 'lookup_fixture_fact · Completed · Revoked' })
        .waitFor();
      await page.getByRole('combobox', { name: 'Project', exact: true }).selectOption(other);
      await page.getByText('No MCP fixture grants.').waitFor();
      assert.equal(
        await page
          .getByRole('heading', { name: 'lookup_fixture_fact · Completed · Revoked' })
          .count(),
        0,
      );
      assert.equal(await page.getByRole('heading', { name: 'Returned fixture fact' }).count(), 0);
      assert.deepEqual(writes, ['approve', 'run', 'revoke']);
      assert.deepEqual(unexpected, []);
    } finally {
      if (browser) await browser.close();
      await new Promise((resolve) => server.close(resolve));
    }
  },
);
