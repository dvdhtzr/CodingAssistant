// Built knowledge UI fixture: no actual provider or owner authorization.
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
const proposal = 'd'.repeat(64),
  model = 'nomic-embed-text:v1.5';
const confirmation = (prefix) => prefix + ' ' + hash;

test(
  'knowledge workspace requires exact confirmations, renders citations as text, and isolates projects',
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
        grounded = [],
        unexpected = [];
      let source = null,
        decision = null;
      const base = '/api/projects/' + project;
      const knowledge = base + '/knowledge';
      const specimen = 'SQLite WAL <img src=x onerror=alert(1)> literal text';
      const documentationProfile = {
        profileId: 'python-library-reference',
        language: 'Python',
        host: 'docs.python.org',
        title: 'Python Standard Library',
        authority: 'NormativeReference',
        stability: 'Stable',
        license: 'PSF-2.0',
        versions: ['3.12', '3.13'],
        pathPrefixes: ['/library/'],
        maximumPagesPerFetch: 8,
      };
      const stagedPassage = {
        id: 'd'.repeat(32),
        profileId: 'python-library-reference',
        canonicalUrl: 'https://docs.python.org/3.13/library/csv.html',
        documentVersion: '3.13',
        authority: 'NormativeReference',
        headingPath: ['csv', 'Reader objects'],
        title: 'csv - Reader objects',
        text: 'Staged documentation text <img src=x onerror=alert(1)> stays literal.',
        ordinal: 0,
        bytes: 68,
        contentSha256: 'e'.repeat(64),
        retrievedUtc: '2026-12-24T10:00:00+00:00',
      };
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
        if (p === '/api/models') return json({ models: [model] });
        if (p === '/api/knowledge/evaluation-corpus')
          return json({
            corpusId: 'rag-language-expert-v1',
            revision: 6,
            corpusSha256: hash,
            registrySha256: digest,
            caseCount: 27,
            languages: ['CSharp', 'JavaScript', 'Python', 'Rust', 'TypeScript'],
            caseKinds: ['ApiLookup'],
            frameworks: ['React@19.3.1', 'Unity@6000.7.1f1'],
          });
        if (p === base || p === '/api/projects/' + other)
          return json({
            id: p === base ? project : other,
            title: p === base ? 'Project A' : 'Project B',
            objective: 'Knowledge fixture',
            createdUtc: '2026-12-24T10:00:00+00:00',
            revision: 1,
            languageTarget: null,
            languageTargetDigest: null,
            frameworkTarget: null,
            frameworkTargetDigest: null,
          });
        if (p.endsWith('/interview'))
          return json({
            lastSequence: 3,
            model: 'qwen3.5:9b',
            readyForSpecification: true,
            specification: p.startsWith(base)
              ? { version: 1, sha256: hash, status: 'Approved' }
              : null,
          });
        if (p.endsWith('/architecture-decisions'))
          return json({ decisions: p.startsWith(base) && decision ? [decision] : [] });
        if (p.endsWith('/knowledge/sources'))
          return json(p.startsWith(base) && source ? [source] : []);
        if (p === knowledge + '/sources/preview') {
          const body = req.postDataJSON();
          assert.equal(body.text, specimen);
          assert.equal(body.model, model);
          assert.equal(body.expectedVersion, 0);
          return json({
            preview: {
              confirmation: confirmation('APPROVE KNOWLEDGE'),
              sourceSha256: hash,
              approvalSha256: hash,
              version: 1,
              chunkCount: 1,
            },
            modelDigest: digest,
          });
        }
        if (p === knowledge + '/sources/approve') {
          const body = req.postDataJSON();
          assert.equal(body.confirmation, confirmation('APPROVE KNOWLEDGE'));
          assert.equal(body.modelDigest, digest);
          writes.push('approve');
          source = {
            sourceId: body.sourceId,
            title: body.title,
            version: 1,
            sourceSha256: hash,
            approvalSha256: hash,
            model,
            modelDigest: digest,
            authorized: true,
            indexState: 'None',
            indexSha256: null,
            provenanceJson: JSON.stringify({
              purposes: [0, 1, 2, 3, 4, 5],
              reviewedOn: '2000-01-01',
              reviewBy: '2099-01-01',
            }),
          };
          return json(source);
        }
        if (p === knowledge + '/index/preview')
          return json({ confirmation: confirmation('INDEX KNOWLEDGE') });
        if (p === knowledge + '/index') {
          const body = req.postDataJSON();
          assert.equal(body.sourceId, source.sourceId);
          assert.equal(body.confirmation, confirmation('INDEX KNOWLEDGE'));
          writes.push('index');
          source = { ...source, indexState: 'Published', indexSha256: hash };
          return route.fulfill({ status: 204 });
        }
        if (p === knowledge + '/search/preview')
          return json({
            confirmation: confirmation('SEARCH KNOWLEDGE'),
            model,
            modelDigest: digest,
            querySha256: hash,
          });
        if (p === knowledge + '/search') {
          const body = req.postDataJSON();
          assert.equal(body.confirmation, confirmation('SEARCH KNOWLEDGE'));
          assert.equal(body.sources[0].sourceId, source.sourceId);
          writes.push('search');
          return json({
            querySha256: hash,
            model,
            modelDigest: digest,
            queryLeaseId: project,
            citations: [
              { ...source, offset: 0, textSha256: hash, text: specimen, similarity: 0.91 },
            ],
          });
        }
        if (p === knowledge + '/architecture/preview')
          return json({
            confirmation: confirmation('RECOMMEND WITH KNOWLEDGE'),
            architectModel: 'qwen3.5:9b',
            architectModelDigest: digest,
            search: { model, modelDigest: digest, querySha256: hash },
          });
        if (p === knowledge + '/architecture/recommend') {
          const body = req.postDataJSON();
          assert.equal(body.confirmation, confirmation('RECOMMEND WITH KNOWLEDGE'));
          assert.equal(body.specificationSha256, hash);
          assert.equal(body.expectedRevision, 0);
          writes.push('recommend');
          decision = {
            topic: body.topic,
            revision: 1,
            proposalSha256: proposal,
            status: 'Proposed',
            rationale: 'Use SQLite WAL per K1.',
            recommendedOptionId: 'sqlite',
            options: [
              { id: 'sqlite', label: 'SQLite', benefit: 'Recovery', tradeoff: 'Local file' },
            ],
          };
          return json(decision);
        }
        if (p === knowledge + '/architecture/usage/' + proposal)
          return json([
            {
              kind: 'KnowledgeArchitectureCitation',
              referenceId: proposal,
              sourceSha256: hash,
              model: 'qwen3.5:9b',
              payload: { citationId: 'K1', sourceId: source.sourceId, offset: 0 },
            },
          ]);
        if (p === base + '/implementation-plan')
          return json({
            plan: { revision: 1, planSha256: hash, status: 'Approved', current: true },
          });
        if (p === base + '/architecture-readiness')
          return json({ readyForSourceGeneration: true, architectureSha256: hash });
        if (p === base + '/engineering-runs/latest')
          return json({ snapshot: { run: { id: project } } });
        if (p === base + '/engineering-runs/' + project + '/atlas/evidence')
          return json({ currentSource: true, sourceSha256: hash });
        const roleMatch =
          /^\/api\/projects\/[^/]+\/knowledge\/(requirements|plan|engineering|lead-review|qa-review)\/(preview|draft|generate|start)$/.exec(
            p,
          );
        if (roleMatch && p.startsWith(knowledge)) {
          const [, role, operation] = roleMatch;
          const body = req.postDataJSON();
          const job = ['engineering', 'lead-review', 'qa-review'].includes(role);
          const selection = job ? body.knowledge : body;
          if (selection.documentation) {
            // Grounded by the Host instead of by hand: no pins from the page, a version instead.
            assert.deepEqual(selection.sources, []);
            assert.deepEqual(selection.documentation, {
              language: 'Python',
              version: '3.13',
              limit: 4,
            });
            grounded.push(role);
          } else {
            assert.equal(selection.sources[0].sourceId, source.sourceId);
          }
          assert.equal(selection.query, 'SQLite WAL');
          if (role === 'engineering') assert.equal(body.planSha256, hash);
          if (role.endsWith('review')) assert.equal(body.sourceSha256, hash);
          const phrase = confirmation(job ? 'APPROVE ROLE KNOWLEDGE JOB' : 'SEARCH ROLE KNOWLEDGE');
          const scope = { workSha256: hash, model: 'qwen3.5:9b', modelDigest: digest };
          if (operation === 'preview') {
            assert.equal(selection.confirmation, null);
            return json(
              job
                ? {
                    confirmation: phrase,
                    grant: { ...scope, embeddingModel: model, embeddingDigest: digest },
                  }
                : { scope, search: { confirmation: phrase, model, modelDigest: digest } },
            );
          }
          assert.equal(selection.confirmation, phrase);
          if (job) assert.equal(body.confirmation, undefined);
          writes.push(role);
          return json({ id: project });
        }
        if (p === base + '/activity')
          return json({
            events: [
              {
                sequence: 1,
                actor: 'QaEngineer',
                kind: 'RoleKnowledgeCitation',
                referenceType: 'Review',
                referenceId: hash,
                payload: { text: specimen },
              },
            ],
            nextAfter: 1,
          });
        // The documentation panel reads its pinned profiles and whatever is staged, nothing else.
        if (p.endsWith('/knowledge/documentation/profiles'))
          return json(p.startsWith(knowledge) ? [documentationProfile] : []);
        if (p.endsWith('/knowledge/documentation/staged'))
          return json(
            p.startsWith(knowledge)
              ? {
                  staged: [stagedPassage],
                  held: 1,
                  maximumStaged: 64,
                  allowance: {
                    origin: 'AuthoritativeDocumentation',
                    authorized: 3,
                    maximumAuthorized: 48,
                    versions: 3,
                    maximumVersions: 256,
                  },
                }
              : {
                  staged: [],
                  held: 0,
                  maximumStaged: 64,
                  allowance: {
                    origin: 'AuthoritativeDocumentation',
                    authorized: 0,
                    maximumAuthorized: 48,
                    versions: 0,
                    maximumVersions: 256,
                  },
                },
          );
        unexpected.push([req.method(), p]);
        return route.fulfill({ status: 404 });
      });
      await page.goto(
        'http://127.0.0.1:' + server.address().port + '/observatory?workspace=knowledge#knowledge',
      );
      await page.getByRole('heading', { name: 'Agent Knowledge' }).waitFor();
      await page.getByText('No approved sources.').waitFor();
      await page.getByLabel('Title', { exact: true }).fill('Storage policy');
      await page.getByLabel('Source text (plain text or Markdown)').fill(specimen);
      await page.getByRole('button', { name: 'Preview source approval' }).click();
      async function confirm(operation, phrase) {
        const button = page.getByRole('button', { name: 'Confirm ' + operation, exact: true });
        await button.waitFor();
        assert.equal(await button.isDisabled(), true);
        await page.getByLabel('Owner confirmation').fill('wrong');
        assert.equal(await button.isDisabled(), true);
        await page.getByLabel('Owner confirmation').fill(phrase);
        await button.click();
      }
      assert.deepEqual(writes, []);
      await confirm('sources/approve', confirmation('APPROVE KNOWLEDGE'));
      await page.getByText('Storage policy · v1', { exact: true }).waitFor();
      await page.getByRole('button', { name: 'Preview indexing' }).click();
      await confirm('index', confirmation('INDEX KNOWLEDGE'));
      await page.getByText('Published · ' + model, { exact: true }).waitFor();
      await page.getByRole('checkbox', { name: 'Storage policy · v1' }).check();
      await page.getByLabel('Knowledge query').fill('SQLite WAL');
      await page.getByRole('button', { name: 'Preview search' }).click();
      await confirm('search', confirmation('SEARCH KNOWLEDGE'));
      await page.getByRole('heading', { name: 'Retrieved citations' }).waitFor();
      assert.equal(await page.locator('pre').filter({ hasText: specimen }).count(), 1);
      assert.equal(await page.locator('img[src=x]').count(), 0);
      await page.getByRole('button', { name: 'Preview architect recommendation' }).click();
      await confirm('architecture/recommend', confirmation('RECOMMEND WITH KNOWLEDGE'));
      await page.getByText('Use SQLite WAL per K1.').waitFor();
      await page.getByText('KnowledgeArchitectureCitation', { exact: true }).waitFor();
      for (const [role, op] of [
        ['requirements', 'draft'],
        ['plan', 'generate'],
        ['engineering', 'start'],
        ['lead-review', 'start'],
        ['qa-review', 'start'],
      ]) {
        await page.getByRole('checkbox', { name: 'Storage policy · v1' }).check();
        await page.getByLabel('Engineering role').selectOption(role + '/' + op);
        await page.getByRole('button', { name: 'Preview role work' }).click();
        await confirm(
          role + '/' + op,
          confirmation(op === 'start' ? 'APPROVE ROLE KNOWLEDGE JOB' : 'SEARCH ROLE KNOWLEDGE'),
        );
        await page.getByRole('checkbox', { name: 'Storage policy · v1' }).waitFor();
        await page.waitForFunction(() => !document.querySelector('fieldset[disabled]'));
      }

      // A job role can be grounded by the Host instead: a version, and no sources picked by hand.
      await page.getByLabel('Engineering role').selectOption('engineering/start');
      await page
        .getByRole('checkbox', {
          name: 'Ground this from approved documentation, chosen by the Host',
        })
        .check();
      await page.getByLabel('Language version this project targets').fill('3.13');
      await page.getByRole('button', { name: 'Preview role work' }).click();
      await confirm('engineering/start', confirmation('APPROVE ROLE KNOWLEDGE JOB'));
      await page.waitForFunction(() => !document.querySelector('fieldset[disabled]'));
      // Both the preview and the confirmed start carry the same target, so the phrase the owner gave
      // approves the pins that target produced and nothing else.
      assert.deepEqual(grounded, ['engineering', 'engineering']);
      await page.getByRole('button', { name: 'Read role provenance' }).click();
      await page.getByText('QaEngineer · RoleKnowledgeCitation', { exact: true }).waitFor();
      assert.equal(await page.locator('img[src=x]').count(), 0);
      assert.match(
        await page
          .getByRole('link', { name: 'Open separate MCP fixture approvals for this project' })
          .getAttribute('href'),
        new RegExp('project=' + project),
      );
      // The documentation panel shows what is staged, as text, under the profile's own bounds.
      await page.getByText('csv - Reader objects', { exact: true }).waitFor();
      await page.getByText('docs.python.org', { exact: false }).first().waitFor();
      // The allowance documentation draws on is its own, and the page says so before a read.
      await page
        .getByText('3 of 48 documentation sources approved, 45 left.', { exact: false })
        .waitFor();
      assert.equal(await page.locator('img[src=x]').count(), 0);

      await page.getByRole('combobox', { name: 'Project', exact: true }).selectOption(other);
      await page.getByText('No approved sources.').waitFor();
      assert.equal(await page.getByText('Storage policy · v1', { exact: true }).count(), 0);
      assert.equal(await page.getByText('Use SQLite WAL per K1.').count(), 0);
      assert.equal(
        await page.getByText('QaEngineer · RoleKnowledgeCitation', { exact: true }).count(),
        0,
      );
      await page.getByText('No documentation profiles are pinned.').waitFor();
      assert.equal(await page.getByText('csv - Reader objects', { exact: true }).count(), 0);
      assert.equal(await page.getByText('Staged documentation text', { exact: false }).count(), 0);

      assert.deepEqual(writes, [
        'approve',
        'index',
        'search',
        'recommend',
        'requirements',
        'plan',
        'engineering',
        'lead-review',
        'qa-review',
        // And once more for the engineering run the Host grounded itself.
        'engineering',
      ]);
      assert.deepEqual(unexpected, []);
    } finally {
      if (browser) await browser.close();
      await new Promise((resolve) => server.close(resolve));
    }
  },
);
