// Built UI acceptance with an isolated loopback fixture. No real authorization, inference or generated execution.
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
  session = 'c'.repeat(32),
  run = 'd'.repeat(32),
  proposal = 'e'.repeat(32);
const hash = 'f'.repeat(64),
  source = '1'.repeat(64),
  triage = '2'.repeat(64),
  approvalHash = '3'.repeat(64);

test(
  'lineage approval is explicit, scope-bound, default denied and isolated from other projects',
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
        const content = await readFile(join(root, file));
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
          .end(content);
      } catch {
        res.writeHead(404).end();
      }
    });
    await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
    let browser;
    try {
      browser = await chromium.launch();
      const page = await browser.newPage({ viewport: { width: 1440, height: 900 } });
      let writes = 0,
        previews = 0,
        saved = null;
      const unexpected = [];
      const requests = [];
      const base = '/api/projects/' + project;
      const path = base + '/collaboration/' + session + '/lineage-repair';
      const preview = (body) => ({
        approvalSha256: approvalHash,
        approval: {
          proposalId: proposal,
          proposalSha256: hash,
          triageSha256: triage,
          triageRevision: 1,
          scope: {
            root: {
              grantId: body.authorizationId,
              sessionId: session,
              allowedPaths: body.paths,
              source: { projectId: { value: project }, runId: run, sourceSha256: source },
            },
            maxAdmissions: body.maxAdmissions,
            ...(body.allowInScopeAdditionalConcerns
              ? { allowInScopeAdditionalConcerns: true }
              : {}),
          },
        },
      });
      await page.route('**/api/**', async (route) => {
        const req = route.request(),
          url = new URL(req.url()),
          p = url.pathname;
        const json = (value) => route.fulfill({ json: value });
        requests.push([req.method(), p]);
        if (p === '/api/local-session')
          return json({ sessionToken: 'a'.repeat(64), lifetimeSeconds: 3600 });
        assert.equal(req.headers().authorization, 'Bearer ' + 'a'.repeat(64));
        if (p === '/api/projects')
          return json([
            { id: project, title: 'Project A' },
            { id: other, title: 'Project B' },
          ]);
        if (p.endsWith('/delivery-evidence'))
          return json({
            runId: p.startsWith(base) ? run : null,
            blockers: ['QUALIFIED_VERIFICATION_REQUIRED', 'PRODUCT_ACCEPTANCE_REQUIRED'],
            verified: false,
            deliveryAllowed: false,
            verification: { staticReviewStatus: 'INCOMPLETE' },
            repairLineage: null,
          });
        if (p === base + '/collaboration/latest')
          return json({
            session: { id: session, current: true, binding: { runId: run, sourceSha256: source } },
          });
        if (p === base + '/repair-proposals/latest')
          return json({
            snapshot: {
              id: proposal,
              proposalSha256: hash,
              triageSha256: triage,
              revision: 1,
              current: true,
              state: 'Classified',
              snapshot: { runId: run, sourceSha256: source },
              candidatePaths: ['index.html', 'app.js'],
            },
          });
        if (p === '/api/projects/' + other + '/collaboration/latest')
          return json({ session: null });
        if (p === '/api/projects/' + other + '/repair-proposals/latest')
          return json({ snapshot: null });
        if (p === path && req.method() === 'GET')
          return json({ authorizationIds: saved ? [saved.approval.scope.root.grantId] : [] });
        if (p === path + '/preview' && req.method() === 'POST') {
          previews++;
          const body = req.postDataJSON();
          assert.equal(body.allowInScopeAdditionalConcerns, previews > 1);
          assert.equal(body.approvalSha256, undefined);
          assert.deepEqual(body.paths, ['index.html']);
          return json(preview(body));
        }
        if (p === path && req.method() === 'POST') {
          writes++;
          const body = req.postDataJSON();
          assert.equal(body.allowInScopeAdditionalConcerns, true);
          assert.equal(body.confirmation, 'AUTHORIZE LINEAGE REPAIR ' + approvalHash);
          assert.equal(body.approvalSha256, approvalHash);
          assert.deepEqual(body.paths, ['index.html']);
          assert.equal(body.maxAdmissions, 3);
          assert.equal(req.headers()['x-codingassistant-client'], 'lineage-approval');
          saved = {
            ...preview(body),
            revision: 1,
            current: true,
            canAdmitFirstRepair: true,
            automaticContinuationEnabled: false,
            revokedUtc: null,
            refusal: null,
            admissions: [],
            convergence: { state: 'Ready', remainingAdmissions: 3, reason: null },
            verified: false,
            executionEnabled: false,
            sourceWriteAuthorized: false,
          };
          return json(saved);
        }
        if (
          saved &&
          p === base + '/collaboration/lineage-repair/' + saved.approval.scope.root.grantId
        )
          return json(saved);
        unexpected.push([req.method(), p]);
        return route.fulfill({ status: 404 });
      });
      await page.goto(
        'http://127.0.0.1:' +
          server.address().port +
          '/observatory?workspace=coordination#coordination',
      );
      await page.getByRole('heading', { name: 'Repair coordination' }).waitFor();
      const additional = page.getByRole('checkbox', {
        name: 'Allow newly discovered grounded blocking concerns on approved paths only',
      });
      await additional.waitFor();
      assert.equal(await additional.isChecked(), false);
      await page.getByRole('checkbox', { name: 'index.html' }).check();
      await page.getByLabel('Maximum repair admissions').selectOption('3');
      await page.getByRole('button', { name: 'Preview exact authorization' }).click();
      await page.getByText('Review immutable scope').waitFor();
      assert.equal(writes, 0);
      assert.equal(
        await page.getByRole('button', { name: 'Approve lineage authorization' }).isDisabled(),
        true,
      );
      await additional.check();
      assert.equal(
        await page.getByRole('button', { name: 'Approve lineage authorization' }).count(),
        0,
      );
      await page.getByRole('button', { name: 'Preview exact authorization' }).click();
      await page.getByLabel('Owner confirmation').fill('AUTHORIZE LINEAGE REPAIR ' + approvalHash);
      await page.getByRole('button', { name: 'Approve lineage authorization' }).click();
      await page
        .getByText('Authorization recorded. No repair was admitted by this approval.')
        .waitFor();
      assert.equal(writes, 1);
      await page.getByRole('button', { name: 'Refresh durable state' }).click();
      await page
        .getByText('0 consumed / 3 admissions. Additional in-scope concerns: Explicitly approved.')
        .waitFor();
      const selector = page.getByRole('combobox', { name: 'Project', exact: true });
      assert.equal(await selector.inputValue(), project);
      await selector.selectOption(other);
      await page.getByText('Run: None · INCOMPLETE', { exact: true }).waitFor();
      await page
        .getByText(
          'A current coordination session and fully classified current proposal are required.',
          { exact: false },
        )
        .waitFor();
      assert.equal(await selector.inputValue(), other);
      assert.equal(
        await page
          .getByRole('heading', {
            name: 'Authorization ' + saved.approval.scope.root.grantId,
            exact: true,
          })
          .count(),
        0,
      );
      assert.equal(
        await page.getByRole('button', { name: 'Approve lineage authorization' }).count(),
        0,
      );
      assert.equal(writes, 1);
      assert.deepEqual(unexpected, []);
      assert.equal(
        requests.some(([method, p]) => method === 'POST' && p.endsWith('/admit')),
        false,
      );
    } finally {
      if (browser) await browser.close();
      await new Promise((resolve) => server.close(resolve));
    }
  },
);
