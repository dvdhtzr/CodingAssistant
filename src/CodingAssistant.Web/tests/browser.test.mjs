// TEST-ONLY fixture server and intercepted API; never used by the production host.
// The actual SignalR path is qualified separately by Host ActivityTests and owner-host acceptance.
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
const project = 'a'.repeat(32);
const other = 'b'.repeat(32);
const run = 'c'.repeat(32);
const receiptLease = 'd'.repeat(32);
const invocation = 'e'.repeat(32);
const liveInvocation = '4'.repeat(32);
const liveLease = '3'.repeat(32);
const makeEvent = (sequence, kind, actor, label) => ({
  sequence,
  kind,
  actor,
  label,
  category: 'Engineering',
  origin: 'HostObservation',
  toActor: null,
  referenceType: 'EngineeringRun',
  referenceId: run,
  referenceSequence: null,
  sourceSha256: null,
  model: 'fixture:7b',
  payload: {},
  createdUtc: '2026-12-04T12:00:00Z',
});

test(
  'built AO1 workspace renders fixture evidence, freezes presentation, filters and isolates projects',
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
            'Cache-Control': 'no-store',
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
      const page = await browser.newPage({ viewport: { width: 1920, height: 1080 } });
      let events = [
        {
          ...makeEvent(2, 'TaskAssignment', 'TechnicalLead', 'TEST FIXTURE assignment'),
          toActor: 'SoftwareEngineer',
          referenceType: 'EngineeringMessage',
        },
        makeEvent(8, 'TaskCompleted', 'SoftwareEngineer', 'TEST FIXTURE source saved'),
      ];
      const requests = [];
      const unexpected = [];
      let readbacks = 0;
      const lineageJob = '7'.repeat(32),
        lineageLease = '6'.repeat(32),
        lineageInvocation = '5'.repeat(32);
      const lineagePath =
        '/api/projects/' +
        project +
        '/observatory/lineage-rechecks/' +
        lineageJob +
        '/' +
        lineageLease;
      const ordinaryInvocation = '8'.repeat(32),
        ordinaryLease = '9'.repeat(32);
      const ordinaryPath =
        '/api/projects/' +
        project +
        '/observatory/artifacts/' +
        ordinaryInvocation +
        '/' +
        ordinaryLease;
      let showLiveRounds = false;
      let liveReads = 0;
      let liveFrameCount = 3;
      let qualifiedReadback = false;
      let revokedReadback = false;
      let policyControls = false;
      let productionPolicy = false;
      let keyReady = true;
      let policyRevision = 1;
      let policyLevel = 'Detailed';
      let policyWrites = 0;
      let purgeWrites = 0;
      let exportWrites = 0;
      const capture = {
        captureId: '1'.repeat(32),
        invocationId: invocation,
        round: 1,
        consultationOrdinal: null,
        policyRevision: 1,
        level: 'Detailed',
        classification: 'Response',
        createdUtc: new Date(Date.now() - 1000).toISOString(),
        expiresUtc: new Date(Date.now() + 3600_000).toISOString(),
        redacted: false,
        truncated: false,
        plaintextBytes: 96,
      };
      const protectedText = '<img src=x onerror=window.protectedExecuted=true>';
      await page.route('**/api/**', async (route) => {
        const request = route.request();
        const url = new URL(request.url());
        const path = url.pathname;
        requests.push([request.method(), path]);
        const json = (value) => route.fulfill({ json: value });
        if (path === '/api/local-session')
          return json({ sessionToken: 'a'.repeat(64), lifetimeSeconds: 3600 });
        if (path.startsWith('/api/activity-hub')) return route.fulfill({ status: 503 });
        if (path === '/api/projects' && url.searchParams.get('limit') === '100')
          return json([
            { id: project, title: 'TEST FIXTURE — project A' },
            { id: other, title: 'TEST FIXTURE — project B' },
          ]);
        if (path === ordinaryPath) {
          assert.equal(request.method(), 'GET');
          const hash = 'f'.repeat(64);
          return json({
            projectId: project,
            invocationId: ordinaryInvocation,
            leaseId: ordinaryLease,
            round: 1,
            attempt: 1,
            operation: 'ProductOwnerSpecification',
            role: 'ProductOwner',
            model: 'fixture:7b',
            referenceSha256: hash,
            sourceSha256: null,
            modelDigest: null,
            responseSha256: null,
            evidenceSequence: 500000,
            artifactType: 'Specification',
            artifactId: hash,
            artifactSequence: 1,
            artifactSha256: hash,
            status: 'PersistedArtifact',
            handoffs: [
              {
                sequence: 500001,
                kind: 'SpecificationHandoff',
                actor: 'ProductOwner',
                recipient: 'SolutionArchitect',
              },
            ],
            content: 'private-ordinary-canary',
          });
        }
        if (path === lineagePath) {
          assert.equal(request.method(), 'GET');
          const hash = 'f'.repeat(64);
          return json({
            jobId: lineageJob,
            leaseId: lineageLease,
            role: 'LeadSoftwareEngineer',
            model: 'fixture:7b',
            referenceSha256: hash,
            modelDigest: hash,
            responseSha256: hash,
            bindingSha256: hash,
            verdictsSha256: hash,
            proposalSha256: hash,
            repairJobId: '4'.repeat(32),
            parentRunId: run,
            childRunId: '3'.repeat(32),
            parentSourceSha256: hash,
            parentLineageSha256: hash,
            childSourceSha256: hash,
            childLineageSha256: hash,
            verdict: 'NotAddressed',
            jobState: 'Succeeded',
            status: 'PersistedStaticRecheck',
            handoff: {
              receiptSha256: hash,
              previousSessionId: '1'.repeat(32),
              childSessionId: '2'.repeat(32),
              admission: 1,
            },
            rationale: 'private-lineage-canary',
          });
        }
        if (path === '/api/projects/' + project + '/observatory/source-writes/' + receiptLease) {
          const hash = 'f'.repeat(64);
          return json({
            sequence: 42,
            runId: run,
            workItemId: 'notes-page',
            leaseId: receiptLease,
            planSha256: hash,
            beforeSourceSha256: hash,
            afterSourceSha256: hash,
            changesSha256: hash,
            modelDigest: hash,
            responseSha256: hash,
            status: 'PersistedNotVerified',
            content: 'private-canary',
          });
        }
        if (path === '/api/projects/' + project + '/observatory/recording') {
          if (request.method() === 'PUT') {
            assert.equal(policyControls, true);
            assert.equal(request.headers()['x-codingassistant-client'], 'observatory-recording');
            assert.equal(request.headers().authorization, 'Bearer ' + 'a'.repeat(64));
            const body = request.postDataJSON();
            assert.deepEqual(body, {
              level: 'Operational',
              expectedRevision: 1,
              confirmation: 'RECORD ' + project + ' 1 Operational',
            });
            policyWrites++;
            policyRevision++;
            policyLevel = body.level;
          } else assert.equal(request.method(), 'GET');
          if (qualifiedReadback)
            return json({
              projectId: project,
              revision: policyRevision,
              level: policyLevel,
              protectedCaptureQualified: true,
              protectedCaptureAvailable: policyLevel !== 'Operational' && keyReady,
              ...(productionPolicy ? { protectedKeyReady: keyReady } : {}),
              policyControlAvailable: policyControls,
              purgeAvailable: policyControls,
              diagnosticAccessAvailable: policyControls,
              reason:
                policyLevel === 'Operational'
                  ? 'NoCurrentConsent'
                  : productionPolicy
                    ? keyReady
                      ? 'CurrentConsent'
                      : 'KeyUnavailable'
                    : 'QualificationOnly',
            });
          return json({
            projectId: project,
            revision: 0,
            level: 'Operational',
            protectedCaptureQualified: false,
            protectedCaptureAvailable: false,
            reason: 'SecurityQualificationPending',
          });
        }
        if (path === '/api/projects/' + project + '/observatory/recording/purge') {
          assert.equal(request.method(), 'POST');
          assert.equal(policyLevel, 'Operational');
          assert.deepEqual(request.postDataJSON(), {
            expectedRevision: 2,
            confirmation: 'PURGE ' + project + ' 2',
          });
          assert.equal(request.headers()['x-codingassistant-client'], 'observatory-recording');
          purgeWrites++;
          policyRevision++;
          return json({
            projectId: project,
            revision: policyRevision,
            contentRemoved: 1,
            metadataRemoved: 2,
            hasMore: false,
          });
        }
        const invocationPath =
          '/api/projects/' + project + '/observatory/invocations/' + invocation;
        if (path === invocationPath + '/inventory' || path === invocationPath + '/exports') {
          assert.equal(policyControls, true);
          assert.equal(policyLevel, 'Detailed');
          const inventory = {
            projectId: project,
            invocationId: invocation,
            policyRevision: 1,
            hasMore: false,
            captures: [
              {
                capture,
                metadataExpiresUtc: new Date(
                  Date.parse(capture.createdUtc) + 30 * 86400_000,
                ).toISOString(),
              },
            ],
          };
          if (path.endsWith('/inventory')) {
            assert.equal(request.method(), 'GET');
            assert.equal(url.searchParams.get('revision'), '1');
          } else {
            assert.equal(request.method(), 'POST');
            assert.equal(request.headers()['x-codingassistant-client'], 'observatory-recording');
            assert.deepEqual(request.postDataJSON(), {
              revision: 1,
              mode: 'Metadata',
              captureId: null,
              confirmation: 'EXPORT ' + project + ' ' + invocation + ' 1 METADATA',
            });
            exportWrites++;
          }
          return json(inventory);
        }
        const capturePath =
          '/api/projects/' + project + '/observatory/invocations/' + invocation + '/captures';
        if (path === capturePath || path === capturePath + '/' + capture.captureId) {
          assert.equal(request.method(), 'GET');
          assert.equal(url.searchParams.get('revision'), '1');
          assert.equal(request.headers().authorization, 'Bearer ' + 'a'.repeat(64));
          if (!qualifiedReadback || revokedReadback) return route.fulfill({ status: 404 });
          return path === capturePath
            ? json({
                projectId: project,
                invocationId: invocation,
                policyRevision: 1,
                captures: [capture],
                hasMore: false,
              })
            : json({ projectId: project, capture, content: { segments: [protectedText] } });
        }
        if (path === '/api/projects/' + project + '/observatory/invocations') {
          const old = 'f'.repeat(32);
          return json({
            watermark: 16,
            invocations: [
              { invocationId: old, firstSequence: 1, lastSequence: 1, observationCount: 1 },
            ],
            nextBefore: null,
          });
        }
        if (path === '/api/projects/' + project + '/observatory/invocations/' + 'f'.repeat(32)) {
          return json({
            watermark: 16,
            events: [
              {
                ...makeEvent(
                  1,
                  'ObservatoryInvocationObserved',
                  'SoftwareEngineer',
                  'TEST FIXTURE historic event',
                ),
                referenceType: 'ObservatoryInvocation',
                referenceId: 'f'.repeat(32),
                payload: {
                  schemaVersion: 1,
                  stage: 'InvocationStopped',
                  round: 1,
                  attempt: 1,
                  leaseId: null,
                  hostMessageCount: null,
                  workBinding: { runId: run, workItemId: 'notes-page', jobId: '9'.repeat(32) },
                  decision: {
                    phase: 'Invocation',
                    outcome: 'Stopped',
                    code: 'MODEL_OUTPUT_REJECTED',
                    category: null,
                    tool: null,
                    sourceRevision: null,
                    resultCount: null,
                    consultationOrdinal: null,
                    consultationLimit: null,
                    willRetry: null,
                    response: 'private-canary',
                  },
                },
              },
            ],
            nextAfter: null,
          });
        }
        if (path === '/api/projects/' + project + '/observatory/live-rounds') {
          assert.equal(request.method(), 'GET');
          assert.equal(request.headers().authorization, 'Bearer ' + 'a'.repeat(64));
          liveReads++;
          return json({
            rounds: showLiveRounds
              ? [
                  {
                    projectId: project,
                    invocationId: liveInvocation,
                    leaseId: liveLease,
                    runId: run,
                    workItemId: 'notes-page',
                    round: 1,
                    streaming: true,
                    offset: liveFrameCount,
                    coalesced: 1,
                    wireBytes: liveFrameCount * 100,
                    frames: liveFrameCount,
                    contentCharacters: 42,
                    elapsedMilliseconds: 500,
                    state: 'Receiving',
                    content: 'private-live-canary',
                  },
                ]
              : [],
          });
        }
        const match =
          /^\/api\/projects\/([a-f0-9]{32})\/(activity|inference-leases|agent-models)$/.exec(path);
        if (!match) {
          unexpected.push(path);
          return route.fulfill({ status: 404 });
        }
        if (match[2] === 'activity') {
          readbacks++;
          const after = Number(url.searchParams.get('after') ?? 0);
          const rows = match[1] === project ? events.filter((e) => e.sequence > after) : [];
          return json({ events: rows, nextAfter: rows.at(-1)?.sequence ?? after });
        }
        return json(
          match[2] === 'inference-leases'
            ? {
                leases:
                  showLiveRounds && match[1] === project
                    ? [
                        {
                          id: liveLease,
                          role: 'SoftwareEngineer',
                          referenceId: 'engineering:' + run + ':notes-page',
                          model: 'fixture:7b',
                          state: 'Active',
                          startedUtc: new Date().toISOString(),
                          finishedUtc: null,
                        },
                      ]
                    : [],
              }
            : { agents: [] },
        );
      });
      const url = 'http://127.0.0.1:' + server.address().port + '/observatory';
      await page.goto(url);
      await page.getByText('Degraded', { exact: true }).waitFor();
      await page.getByRole('button', { name: /#8/ }).click();
      await page.getByRole('heading', { name: 'TEST FIXTURE source saved' }).waitFor();
      assert.equal(await page.locator('.agent-strip .agent').count(), 6);
      assert.equal(
        await page.evaluate(() => document.documentElement.scrollHeight <= window.innerHeight),
        true,
      );
      await page.getByRole('combobox', { name: 'Run', exact: true }).selectOption(run);
      await page
        .getByRole('combobox', { name: 'Actor', exact: true })
        .selectOption('SoftwareEngineer');
      // Actor filters include both sender and recipient. The AO5 fixture now has an
      // explicit TechnicalLead -> SoftwareEngineer assignment as well as the saved source.
      assert.deepEqual(await page.locator('.event-seq').allTextContents(), ['#8', '#2']);
      await page.getByRole('button', { name: 'Clear filters' }).click();
      await page.getByRole('button', { name: 'Pause display' }).click();
      const before = readbacks;
      events = [
        ...events,
        makeEvent(13, 'EngineeringRunCompleted', 'SoftwareEngineer', 'TEST FIXTURE later event'),
      ];
      const deadline = Date.now() + 15_000;
      while (readbacks === before && Date.now() < deadline)
        await new Promise((r) => setTimeout(r, 50));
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
      const otherReadback = page.waitForResponse(
        (response) =>
          new URL(response.url()).pathname === '/api/projects/' + other + '/activity' &&
          response.ok(),
      );
      await projectSelect.selectOption(other);
      await otherReadback;
      await page.getByText('Degraded', { exact: true }).waitFor();
      assert.equal(await projectSelect.inputValue(), other);
      assert.equal(await page.locator('.event').count(), 0);
      assert.equal(
        await page.getByRole('heading', { name: 'TEST FIXTURE later event' }).count(),
        0,
      );
      await projectSelect.selectOption(project);
      await page.getByRole('button', { name: /#13/ }).waitFor();
      assert.equal(await page.locator('.event').count(), 3);
      events = [
        ...events,
        {
          ...makeEvent(
            14,
            'ObservatoryInvocationObserved',
            'SoftwareEngineer',
            'TEST FIXTURE lease link',
          ),
          referenceType: 'ObservatoryInvocation',
          referenceId: invocation,
          payload: {
            schemaVersion: 1,
            stage: 'LeaseLinked',
            round: 1,
            attempt: 1,
            leaseId: receiptLease,
            hostMessageCount: null,
          },
        },
      ];
      await page.getByRole('button', { name: /#14/ }).waitFor();
      await page.getByRole('button', { name: /#14/ }).click();
      const receiptPath = '/api/projects/' + project + '/observatory/source-writes/' + receiptLease;
      assert.ok(!requests.some(([, path]) => path === receiptPath), 'receipt readback is explicit');
      await page.getByRole('button', { name: 'Read persisted source receipt' }).click();
      const receipt = page.getByRole('region', { name: 'Source persistence receipt' });
      await receipt.getByText('Persisted source · not verified', { exact: true }).waitFor();
      assert.equal(
        await receipt
          .locator('dl > div')
          .filter({ has: page.getByText('Receipt lease ID', { exact: true }) })
          .locator('dd')
          .textContent(),
        receiptLease,
      );
      assert.equal(await receipt.getByText('private-canary').count(), 0);
      assert.equal(
        requests.filter(([method, path]) => method === 'GET' && path === receiptPath).length,
        1,
      );
      events = [
        ...events,
        {
          ...makeEvent(
            15,
            'ObservatoryInvocationObserved',
            'SoftwareEngineer',
            'TEST FIXTURE provider metadata',
          ),
          referenceType: 'ObservatoryInvocation',
          referenceId: invocation,
          payload: {
            schemaVersion: 1,
            stage: 'ProviderObserved',
            round: 1,
            attempt: 1,
            leaseId: receiptLease,
            hostMessageCount: null,
            provider: {
              messages: [
                { role: 'system', characters: 12, content: 'private-canary' },
                { role: 'user', characters: 5 },
              ],
              requestBytes: 123,
              outcome: 'AnswerRejected',
              httpStatus: 200,
              completion: {
                done: true,
                doneReason: 'length',
                promptEvalCount: 23,
                evalCount: 0,
                totalDuration: 9000,
                loadDuration: null,
                promptEvalDuration: 0,
                evalDuration: null,
              },
            },
          },
        },
      ];
      await page.getByRole('button', { name: /#15/ }).waitFor();
      await page.getByRole('button', { name: /#15/ }).click();
      const provider = page.getByRole('region', { name: 'Local provider metadata' });
      await provider.getByText('system · 12 characters', { exact: true }).waitFor();
      const providerField = (name) =>
        provider
          .locator('dl > div')
          .filter({ has: page.getByText(name, { exact: true }) })
          .locator('dd')
          .textContent();
      assert.equal(await providerField('done_reason'), 'length');
      assert.equal(await providerField('eval_count'), '0');
      assert.equal(await providerField('load_duration (ns)'), 'Unavailable');
      assert.equal(await provider.getByText('private-canary').count(), 0);
      events = [
        ...events,
        {
          ...makeEvent(
            16,
            'ObservatoryInvocationObserved',
            'SoftwareEngineer',
            'TEST FIXTURE context manifest',
          ),
          referenceType: 'ObservatoryInvocation',
          referenceId: invocation,
          payload: {
            schemaVersion: 1,
            stage: 'RoundStarted',
            round: 2,
            attempt: 1,
            leaseId: null,
            hostMessageCount: 8,
            contextManifest: {
              planSha256: 'a'.repeat(64),
              specificationSha256: 'b'.repeat(64),
              architectureSha256: 'c'.repeat(64),
              launchPreparation: false,
              perFileLimit: 12000,
              totalBudget: 14000,
              categories: [
                'Objective',
                'ApprovedSpecification',
                'ApprovedArchitecture',
                'ApprovedPlan',
                'AssignedTask',
                'IntegrationRequirement',
                'PriorSource',
                'AtlasConsultation',
              ],
              sourceFiles: [
                {
                  sha256: 'a'.repeat(64),
                  originalCharacters: 13000,
                  includedCharacters: 12000,
                  reason: 'PerFileLimit',
                  path: 'private-canary',
                },
              ],
            },
          },
        },
      ];
      await page.getByRole('button', { name: /#16/ }).waitFor();
      await page.getByRole('button', { name: /#16/ }).click();
      const context = page.getByRole('region', { name: 'Semantic context manifest' });
      await context.getByText('AtlasConsultation', { exact: true }).waitFor();
      await context.getByText('Truncated · 12000 / 13000 characters · PerFileLimit').waitFor();
      assert.equal(await context.getByText('private-canary').count(), 0);
      await page.getByRole('button', { name: 'Debugger', exact: true }).click();
      const debuggerPanel = page.getByRole('region', { name: 'Agent debugger' });
      await debuggerPanel.getByRole('heading', { name: 'Agent Debugger' }).waitFor();
      await debuggerPanel.getByText('Round 2 · 1 observations').waitFor();
      await debuggerPanel.getByRole('button', { name: /#15 · ProviderObserved/ }).click();
      await page.getByRole('region', { name: 'Local provider metadata' }).waitFor();
      await page
        .getByRole('region', { name: 'Implementation reference' })
        .getByText(/OllamaChatClient.GetResponseAsync/)
        .waitFor();
      await debuggerPanel.getByRole('button', { name: 'Chronological', exact: true }).click();
      assert.deepEqual(await debuggerPanel.locator('.debug-step span').allTextContents(), [
        '#14 · LeaseLinked',
        '#15 · ProviderObserved',
        '#16 · RoundStarted',
      ]);
      assert.equal(
        await debuggerPanel.locator('.debug-step.chosen span').textContent(),
        '#15 · ProviderObserved',
      );
      await page.getByRole('button', { name: 'Workflow', exact: true }).click();
      const workflow = page.getByRole('region', { name: 'Workflow Explorer' });
      for (const mode of ['Timeline', 'Flow diagram', 'Sequence diagram']) {
        await workflow.getByRole('button', { name: mode, exact: true }).click();
        assert.equal(
          await workflow.locator('[data-workflow-sequence="15"]').getAttribute('aria-pressed'),
          'true',
        );
        const edge = workflow.locator('[data-workflow-sequence="2"]');
        assert.equal(await edge.getAttribute('data-workflow-from'), 'TechnicalLead');
        assert.equal(await edge.getAttribute('data-workflow-to'), 'SoftwareEngineer');
        assert.equal(await workflow.locator('[data-workflow-edge]').count(), 1);
        assert.equal(
          await workflow.locator('[data-workflow-sequence="8"]').getAttribute('data-workflow-edge'),
          null,
        );
      }
      assert.equal(await workflow.locator('[data-workflow-recipient="2"]').count(), 1);
      await workflow.getByRole('button', { name: 'Timeline', exact: true }).click();
      await workflow.locator('[data-workflow-sequence="2"]').focus();
      await page.keyboard.press('Enter');
      await page.getByRole('heading', { name: 'TEST FIXTURE assignment' }).waitFor();
      await workflow.locator('[data-workflow-sequence="15"]').click();
      await page.getByRole('button', { name: 'Maximize inspector', exact: true }).click();
      assert.equal(await workflow.isVisible(), false);
      await page.getByRole('button', { name: 'Restore inspector', exact: true }).click();
      assert.equal(await workflow.isVisible(), true);
      await page.getByRole('button', { name: 'Maximize workspace', exact: true }).click();
      assert.equal(await page.getByRole('region', { name: 'Event inspector' }).isVisible(), false);
      await page.getByRole('button', { name: 'Restore workspace layout', exact: true }).click();
      assert.equal(await page.getByRole('region', { name: 'Event inspector' }).isVisible(), true);
      await page.getByRole('button', { name: 'Debugger', exact: true }).click();
      await debuggerPanel.getByRole('button', { name: /#15 · ProviderObserved/ }).waitFor();
      await debuggerPanel
        .getByRole('textbox', { name: 'Search invocations' })
        .fill('missing-invocation');
      await debuggerPanel
        .getByText('No matching invocation observations in this window.')
        .waitFor();
      await debuggerPanel.getByRole('textbox', { name: 'Search invocations' }).fill(invocation);
      await debuggerPanel.getByRole('button', { name: /#16 · RoundStarted/ }).click();
      await page.getByRole('region', { name: 'Semantic context manifest' }).waitFor();
      await page.getByRole('button', { name: 'Live', exact: true }).click();
      await page.getByRole('region', { name: 'Semantic context manifest' }).waitFor();
      await page.getByRole('button', { name: 'Recording', exact: true }).click();
      const recording = page.getByRole('region', { name: 'Project recording policy' });
      await recording
        .getByText('Operational · Protected capture locked', { exact: true })
        .waitFor();
      assert.equal(await recording.getByRole('button').count(), 0);
      assert.equal(requests.filter(([, path]) => path.includes('/captures')).length, 0);
      qualifiedReadback = true;
      await page.getByRole('button', { name: 'Live', exact: true }).click();
      await page.getByRole('button', { name: 'Recording', exact: true }).click();
      const protectedPanel = page.getByRole('region', { name: 'Protected content inspector' });
      await protectedPanel.getByRole('textbox', { name: 'Exact invocation ID' }).fill(invocation);
      await protectedPanel.getByRole('button', { name: 'Read capture metadata' }).click();
      await protectedPanel.getByRole('button', { name: /Round 1 · Response/ }).waitFor();
      assert.equal(requests.filter(([, path]) => path.includes('/captures/')).length, 0);
      await protectedPanel.getByRole('button', { name: /Round 1 · Response/ }).click();
      const protectedDetail = protectedPanel.getByRole('region', {
        name: 'Protected capture detail',
      });
      await protectedDetail.locator('pre').waitFor();
      assert.ok((await protectedDetail.locator('pre').textContent()).includes(protectedText));
      assert.equal(await protectedDetail.locator('img').count(), 0);
      assert.equal(await page.evaluate(() => window.protectedExecuted), undefined);
      await protectedDetail.getByRole('button', { name: 'Close protected content' }).click();
      assert.equal(await protectedPanel.getByText(protectedText, { exact: false }).count(), 0);
      await protectedPanel.getByRole('button', { name: /Round 1 · Response/ }).click();
      await protectedDetail.waitFor();
      await page.getByRole('button', { name: 'Live', exact: true }).click();
      assert.equal(await protectedDetail.count(), 0);
      await page.getByRole('button', { name: 'Recording', exact: true }).click();
      await protectedPanel.getByRole('textbox', { name: 'Exact invocation ID' }).fill(invocation);
      await protectedPanel.getByRole('button', { name: 'Read capture metadata' }).click();
      await protectedPanel.getByRole('button', { name: /Round 1 · Response/ }).waitFor();
      revokedReadback = true;
      await protectedPanel.getByRole('button', { name: /Round 1 · Response/ }).click();
      await protectedPanel
        .getByText('Protected content unavailable or consent changed. Read metadata again.', {
          exact: true,
        })
        .waitFor();
      assert.equal(await protectedDetail.count(), 0);
      assert.equal(
        await protectedPanel.getByRole('button', { name: /Round 1 · Response/ }).count(),
        0,
      );
      policyControls = true;
      productionPolicy = true;
      keyReady = false;
      await page.getByRole('button', { name: 'Live', exact: true }).click();
      await page.getByRole('button', { name: 'Recording', exact: true }).click();
      await recording.getByText('Detailed · Key unavailable', { exact: true }).waitFor();
      const unavailableConsent = page.getByRole('region', { name: 'Recording consent controls' });
      await unavailableConsent.getByLabel('New recording level').selectOption('FullProtocol');
      await unavailableConsent
        .getByLabel('Recording confirmation')
        .fill('RECORD ' + project + ' 1 FullProtocol');
      assert.equal(
        await unavailableConsent
          .getByRole('button', { name: 'Confirm recording change' })
          .isEnabled(),
        false,
      );
      await unavailableConsent.getByLabel('New recording level').selectOption('Operational');
      await unavailableConsent
        .getByLabel('Recording confirmation')
        .fill('RECORD ' + project + ' 1 Operational');
      assert.equal(
        await unavailableConsent
          .getByRole('button', { name: 'Confirm recording change' })
          .isEnabled(),
        true,
      );
      assert.equal(policyWrites, 0);
      keyReady = true;
      await recording.getByRole('button', { name: 'Refresh recording policy' }).click();
      await recording.getByText('Detailed · Current protected consent', { exact: true }).waitFor();
      await page.getByRole('button', { name: 'Live', exact: true }).click();
      await page.getByRole('button', { name: 'Recording', exact: true }).click();
      const inventoryPanel = page.getByRole('region', { name: 'Diagnostic inventory and export' });
      await inventoryPanel.getByLabel('Inventory invocation ID').fill(invocation);
      await inventoryPanel.getByRole('button', { name: 'Read retained inventory' }).click();
      await inventoryPanel.getByText('Retained inventory readback.', { exact: true }).waitFor();
      const downloadButton = inventoryPanel.getByRole('button', {
        name: 'Download confirmed JSON',
      });
      assert.equal(await downloadButton.isEnabled(), false);
      assert.equal(exportWrites, 0);
      await inventoryPanel
        .getByLabel('Export confirmation')
        .fill('EXPORT ' + project + ' ' + invocation + ' 1 METADATA');
      const downloadEvent = page.waitForEvent('download');
      await downloadButton.click();
      const download = await downloadEvent;
      assert.equal(download.suggestedFilename(), 'observatory-' + invocation + '-metadata.json');
      const downloaded = JSON.parse(await readFile(await download.path(), 'utf8'));
      assert.equal(downloaded.captures[0].capture.captureId, capture.captureId);
      assert.equal(exportWrites, 1);
      await download.delete();
      const consent = page.getByRole('region', { name: 'Recording consent controls' });
      await consent.getByLabel('New recording level').selectOption('Operational');
      const confirm = consent.getByRole('button', { name: 'Confirm recording change' });
      assert.equal(await confirm.isEnabled(), false);
      await consent.getByLabel('Recording confirmation').fill('incorrect');
      assert.equal(await confirm.isEnabled(), false);
      assert.equal(policyWrites, 0);
      await consent
        .getByLabel('Recording confirmation')
        .fill('RECORD ' + project + ' 1 Operational');
      await confirm.click();
      await recording
        .getByText('Operational · No current protected consent', { exact: true })
        .waitFor();
      assert.equal(policyWrites, 1);
      assert.equal(await protectedPanel.count(), 0);
      assert.equal(await inventoryPanel.count(), 0);
      await consent.getByText('Explicit project consent · revision 2').waitFor();
      const purge = page.getByRole('region', { name: 'Purge optional diagnostics' });
      const purgeButton = purge.getByRole('button', { name: 'Purge one batch' });
      assert.equal(await purgeButton.isEnabled(), false);
      assert.equal(purgeWrites, 0);
      await purge.getByLabel('Purge confirmation').fill('PURGE ' + project + ' 2');
      await purgeButton.click();
      await recording
        .getByText(/Purged 1 encrypted captures and 2 optional metadata records/)
        .waitFor();
      assert.equal(purgeWrites, 1);
      await consent.getByText('Explicit project consent · revision 3').waitFor();
      await page.getByRole('button', { name: 'History', exact: true }).click();
      const history = page.getByRole('region', { name: 'Persistent invocation history' });
      await history.getByRole('textbox', { name: 'Invocation ID prefix' }).fill('f');
      await history.getByRole('button', { name: 'Read history' }).click();
      await history.getByRole('button', { name: /f{32}/ }).click();
      await history.getByRole('button', { name: /#1 · InvocationStopped/ }).click();
      await page.getByRole('heading', { name: 'TEST FIXTURE historic event' }).waitFor();
      const inspector = page.getByRole('region', { name: 'Event inspector' });
      const field = (name) =>
        inspector
          .locator('dl > div')
          .filter({ has: page.getByText(name, { exact: true }) })
          .locator('dd')
          .textContent();
      assert.equal(await field('Explicit run ID'), run);
      assert.equal(await field('Assigned work item'), 'notes-page');
      assert.equal(await field('Durable job ID'), '9'.repeat(32));
      const receiptDecision = page.getByRole('region', { name: 'Structured decision receipt' });
      await receiptDecision.getByText('MODEL_OUTPUT_REJECTED', { exact: true }).waitFor();
      assert.equal(await receiptDecision.getByText('private-canary').count(), 0);
      await page.getByRole('button', { name: 'Live', exact: true }).click();
      await page.getByRole('region', { name: 'Semantic context manifest' }).waitFor();
      assert.equal(
        await page.evaluate(() => document.documentElement.scrollHeight <= window.innerHeight),
        true,
      );
      showLiveRounds = true;
      events = [
        ...events,
        {
          ...makeEvent(
            events.at(-1).sequence + 1,
            'OllamaRequestStarted',
            'SoftwareEngineer',
            'Qualified fixture lease',
          ),
          referenceType: 'OllamaRequest',
          referenceId: liveLease,
        },
        {
          ...makeEvent(
            events.at(-1).sequence + 2,
            'ObservatoryInvocationObserved',
            'SoftwareEngineer',
            'Qualified fixture round',
          ),
          referenceType: 'ObservatoryInvocation',
          referenceId: liveInvocation,
          payload: {
            schemaVersion: 1,
            stage: 'LeaseLinked',
            round: 1,
            attempt: 1,
            leaseId: liveLease,
            hostMessageCount: null,
            qualifiedProtocol: true,
            workBinding: { runId: run, workItemId: 'notes-page', jobId: '9'.repeat(32) },
          },
        },
      ];
      const livePanel = page.getByRole('region', { name: 'Live local inference' });
      await livePanel.getByText(/3 frames/).waitFor();
      liveFrameCount = 8;
      await livePanel.getByText(/8 frames/).waitFor();
      assert.ok(liveReads >= 2);
      assert.equal(await livePanel.getByText('private-live-canary').count(), 0);
      assert.equal(
        await page.evaluate(() => document.documentElement.scrollHeight <= window.innerHeight),
        true,
      );
      const lineageOperation = {
        id: 'LineageRecheck',
        path: 'DirectRound',
        purpose: 'LeadSoftwareEngineer',
        referenceSha256: 'f'.repeat(64),
        knowledgeContextSha256: null,
        jobId: lineageJob,
        policySha256: 'f'.repeat(64),
      };
      const lineageSequence = events.at(-1).sequence + 1;
      events = [
        ...events,
        {
          ...makeEvent(
            lineageSequence,
            'ObservatoryInvocationObserved',
            'LeadSoftwareEngineer',
            'TEST FIXTURE independent lineage recheck',
          ),
          referenceType: 'ObservatoryInvocation',
          referenceId: lineageInvocation,
          sourceSha256: 'f'.repeat(64),
          payload: {
            schemaVersion: 1,
            stage: 'LeaseLinked',
            round: 1,
            attempt: 1,
            leaseId: lineageLease,
            hostMessageCount: null,
            operation: lineageOperation,
          },
        },
      ];
      await page.getByRole('button', { name: new RegExp('#' + lineageSequence + '\\b') }).waitFor();
      await page
        .getByRole('combobox', { name: 'Actor', exact: true })
        .selectOption('LeadSoftwareEngineer');
      await page.getByRole('button', { name: new RegExp('#' + lineageSequence + '\\b') }).click();
      assert.ok(!requests.some(([, path]) => path === lineagePath));
      const lineagePanel = page.getByRole('region', {
        name: 'Independent lineage recheck receipt',
      });
      await lineagePanel.getByRole('button', { name: 'Read persisted recheck receipt' }).click();
      await lineagePanel
        .getByText('Persisted static recheck · not verified', { exact: true })
        .waitFor();
      await lineagePanel.getByText('NotAddressed', { exact: true }).waitFor();
      assert.equal(await lineagePanel.getByText('private-lineage-canary').count(), 0);
      assert.equal(
        requests.filter(([method, path]) => method === 'GET' && path === lineagePath).length,
        1,
      );
      await page.getByRole('button', { name: 'Clear filters' }).click();
      const ordinarySequence = events.at(-1).sequence + 1;
      events = [
        ...events,
        {
          ...makeEvent(
            ordinarySequence,
            'ObservatoryInvocationObserved',
            'ProductOwner',
            'TEST FIXTURE ordinary specification',
          ),
          referenceType: 'ObservatoryInvocation',
          referenceId: ordinaryInvocation,
          payload: {
            schemaVersion: 1,
            stage: 'LeaseLinked',
            round: 1,
            attempt: 1,
            leaseId: ordinaryLease,
            hostMessageCount: null,
            operation: {
              id: 'ProductOwnerSpecification',
              path: 'Pipeline',
              purpose: 'Specification',
              referenceSha256: 'f'.repeat(64),
              knowledgeContextSha256: null,
            },
          },
        },
      ];
      const ordinaryRow = page
        .getByRole('region', { name: 'Durable activity feed' })
        .locator('button.event')
        .filter({
          has: page.getByText('#' + ordinarySequence, { exact: true }),
        });
      await ordinaryRow.waitFor();
      assert.equal(await ordinaryRow.count(), 1);
      await ordinaryRow.getByText('LeaseLinked', { exact: true }).waitFor();
      await ordinaryRow.click();
      assert.ok(!requests.some(([, path]) => path === ordinaryPath));
      const ordinaryPanel = page.getByRole('region', {
        name: 'Ordinary artifact persistence receipt',
      });
      await ordinaryPanel.getByRole('button', { name: 'Read persisted artifact receipt' }).click();
      await ordinaryPanel
        .getByText('Persisted historical evidence · not verified', { exact: true })
        .waitFor();
      await ordinaryPanel
        .getByText(/SpecificationHandoff · ProductOwner to SolutionArchitect/)
        .waitFor();
      assert.equal(await ordinaryPanel.getByText('private-ordinary-canary').count(), 0);
      assert.equal(
        requests.filter(([method, path]) => method === 'GET' && path === ordinaryPath).length,
        1,
      );
      const roleNames = [
        'ProductOwner',
        'SolutionArchitect',
        'TechnicalLead',
        'SoftwareEngineer',
        'LeadSoftwareEngineer',
        'QaEngineer',
      ];
      const last = events.at(-1).sequence;
      events = [
        ...events,
        ...roleNames.map((role, i) =>
          makeEvent(last + i + 1, 'JobSucceeded', role, 'TEST FIXTURE role ' + role),
        ),
      ];
      await page.getByRole('button', { name: new RegExp('#' + (last + 6) + '\\b') }).waitFor();
      const activityFeed = page.getByRole('region', { name: 'Durable activity feed' });
      const fixtureRow = (role) =>
        activityFeed.locator('button.event').filter({
          has: page.getByText('TEST FIXTURE role ' + role, { exact: true }),
        });
      for (const role of roleNames) {
        await page.getByRole('combobox', { name: 'Actor', exact: true }).selectOption(role);
        await fixtureRow(role).waitFor();
        assert.equal(await fixtureRow(role).count(), 1);
        for (const otherRole of roleNames.filter((r) => r !== role)) {
          assert.equal(await fixtureRow(otherRole).count(), 0);
        }
      }
      await page.getByRole('button', { name: 'Clear filters' }).click();
      await projectSelect.selectOption(other);
      await page.getByText('Degraded', { exact: true }).waitFor();
      assert.equal(await livePanel.count(), 0);
      assert.equal(await ordinaryPanel.count(), 0);
      assert.equal(
        await page.getByRole('region', { name: 'Source persistence receipt' }).count(),
        0,
      );
      assert.deepEqual(unexpected, []);
      assert.ok(
        requests.every(
          ([method, path]) =>
            method === 'GET' ||
            path === '/api/local-session' ||
            path.startsWith('/api/activity-hub') ||
            (method === 'PUT' && path === '/api/projects/' + project + '/observatory/recording') ||
            (method === 'POST' &&
              path === '/api/projects/' + project + '/observatory/recording/purge') ||
            (method === 'POST' &&
              path ===
                '/api/projects/' + project + '/observatory/invocations/' + invocation + '/exports'),
        ),
      );
    } finally {
      await browser?.close();
      await new Promise((resolve) => server.close(resolve));
    }
  },
);
