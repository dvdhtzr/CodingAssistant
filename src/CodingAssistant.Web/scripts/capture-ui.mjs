// Captures the built product UI as PNG files from fixture data, for a before-and-after
// comparison when the pages are redesigned. It starts no real Host, reads no real project
// and writes only into the folder it is given.
//
//   node scripts/capture-ui.mjs ../../artifacts/ux/before
//
// Run `npm run build` first: this serves the built product from the Host's wwwroot.
import { createServer } from 'node:http';
import { mkdir, readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright';

const root = fileURLToPath(new URL('../../CodingAssistant.Host/wwwroot/product/', import.meta.url));
const A = 'a'.repeat(32);
const time = '2026-12-12T00:00:00Z';
const specHash = '1'.repeat(64),
  archHash = '2'.repeat(64),
  planHash = '3'.repeat(64),
  sourceHash = '4'.repeat(64),
  lineageHash = '5'.repeat(64),
  fileHash = '6'.repeat(64),
  bindingHash = '7'.repeat(64);
const runId = '2'.repeat(32),
  leadId = '3'.repeat(32),
  qaId = '9'.repeat(32),
  cycleId = 'a'.repeat(32),
  childRun = 'b'.repeat(32),
  proposalId = 'c'.repeat(32),
  recheckId = 'f'.repeat(32);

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

const project = {
  id: A,
  title: 'Restaurant bill splitter',
  objective: 'Split a restaurant bill between people',
  createdUtc: time,
  revision: 1,
};
const spec = {
  version: 1,
  sha256: specHash,
  model: 'fixture:7b',
  content: 'A page that splits a restaurant bill between a number of people.',
  status: 'Approved',
  createdUtc: time,
  approvedUtc: time,
};
const plan = {
  projectId: A,
  revision: 1,
  specificationVersion: 1,
  specificationSha256: specHash,
  architectureSha256: archHash,
  model: 'fixture:7b',
  outline: {
    summary: 'Build the bill splitter page',
    tasks: [
      {
        id: 'page',
        title: 'Build the page',
        description: 'Write the page source',
        dependsOn: [],
        acceptanceCriteria: ['The page divides the total'],
      },
    ],
    testStrategy: ['Read the saved source'],
    risks: [],
  },
  planSha256: planHash,
  status: 'Approved',
  effectiveStatus: 'Approved',
  createdUtc: time,
  approvedUtc: time,
  current: true,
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
  rationale: 'A single static page needs no framework.',
  options: [
    {
      id: 'first',
      label: 'Static web',
      benefit: 'Simple',
      tradeoff: 'Limited',
      runtimeProfileId: null,
    },
    {
      id: 'second',
      label: 'Node server',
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
const file = {
  path: 'index.html',
  purpose: 'The bill splitter page',
  content: '<!doctype html>\n<input id="total">\n<input id="people">\n<p id="each"></p>\n',
  sha256: fileHash,
  lastWorkItemId: 'page',
  updatedUtc: time,
};
const savedRun = {
  run: {
    id: runId,
    projectId: A,
    planRevision: 1,
    planSha256: planHash,
    specificationVersion: 1,
    specificationSha256: specHash,
    architectureSha256: archHash,
    model: 'fixture:7b',
    state: 'Generated',
    phase: 'SourceOnlyGenerated',
    createdUtc: time,
    updatedUtc: time,
    errorCode: null,
  },
  tasks: [
    {
      id: 'page',
      ordinal: 0,
      title: 'Build the page',
      state: 'Completed',
      summary: 'Saved source',
      startedUtc: time,
      completedUtc: time,
    },
  ],
  events: [{ sequence: 1, kind: 'SavedRun', detail: 'Source saved', createdUtc: time }],
  files: [file],
};

// The same run while the repair is still being written.
const runningRun = {
  ...savedRun,
  run: { ...savedRun.run, state: 'Running', phase: 'Running' },
  tasks: [{ ...savedRun.tasks[0], state: 'Running', summary: null, completedUtc: null }],
  files: [],
};

const finding = (severity, impact) => ({
  severity,
  category: 'Correctness',
  line: 3,
  impact,
  evidence: '<p id="each"></p>',
  resolution: 'Show how many people pay that amount, not their position in the list.',
  verification: 'Read the saved source again after the repair.',
});
const review = (id, state, { findings = [], current = false, errorCode = null } = {}) => ({
  id,
  projectId: A,
  runId,
  model: 'fixture:7b',
  modelDigest: '8'.repeat(64),
  sourceSha256: sourceHash,
  planSha256: planHash,
  lineageSha256: lineageHash,
  bindingSha256: bindingHash,
  state,
  errorCode,
  createdUtc: time,
  updatedUtc: time,
  current,
  disposition:
    state === 'Reviewed' ? (findings.length ? 'Escalated' : 'Accepted') : 'NotCurrentOrIncomplete',
  reports: findings.length
    ? [
        {
          path: file.path,
          sourceSha256: fileHash,
          leaseId: '9'.repeat(32),
          responseSha256: '9'.repeat(64),
          assessment: {
            disposition: 'Escalated',
            summary: 'The page does not divide the total correctly.',
            findings,
            manualChecks: [],
            implementationEvidence: [],
            crossFileObservations: [],
            verified: false,
          },
        },
      ]
    : state === 'Reviewed'
      ? [
          {
            path: file.path,
            sourceSha256: fileHash,
            leaseId: '9'.repeat(32),
            responseSha256: '9'.repeat(64),
            assessment: {
              disposition: 'Accepted',
              summary: 'The page looks right.',
              findings: [],
              manualChecks: [],
              implementationEvidence: [],
              crossFileObservations: [],
              verified: false,
            },
          },
        ]
      : [],
  criteria: [],
  executionEnabled: false,
  verified: false,
});

const delivery = (overrides = {}) => ({
  projectId: A,
  runId,
  sourceSha256: sourceHash,
  lineageSha256: lineageHash,
  planSha256: planHash,
  specificationSha256: specHash,
  architectureSha256: archHash,
  currentSource: true,
  implementationComplete: true,
  blockers: ['INDEPENDENT_REVIEWS_REQUIRED'],
  artifacts: [{ path: file.path, sha256: fileHash }],
  requiredVerification: ['A person reads the saved source'],
  plannedRisks: [],
  smoke: [],
  verification: {
    staticReviewStatus: 'INCOMPLETE',
    buildStatus: 'NOT_VERIFIED',
    functionalStatus: 'NOT_VERIFIED',
    runtimeProfileId: null,
    runtimeQualificationStatus: 'NO_QUALIFIED_PROFILE',
    mandatoryRuntimeChecks: [],
    stage: 'STATIC_REVIEW',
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
  ...overrides,
});

const cycle = (jobState, runStatus) => ({
  id: cycleId,
  projectId: A,
  runId,
  parentRunId: childRun,
  proposalId,
  model: 'fixture:7b',
  paths: [file.path],
  parentSourceSha256: sourceHash,
  sourceSha256: sourceHash,
  bindingSha256: bindingHash,
  jobState,
  runStatus,
  phase: runStatus,
  errorCode: null,
  current: true,
  createdUtc: time,
  stagedProtocol: null,
  grantId: null,
  executionEnabled: false,
  verified: false,
});

const proposal = {
  id: proposalId,
  proposalSha256: 'd'.repeat(64),
  triageSha256: 'e'.repeat(64),
  revision: 1,
  current: true,
  state: 'Prepared',
  executionEnabled: false,
  sourceWriteAuthorized: false,
  decisions: [],
  candidatePaths: [],
  snapshot: {
    projectId: A,
    reviewId: leadId,
    runId,
    sourceSha256: sourceHash,
    lineageSha256: lineageHash,
    planSha256: planHash,
    origin: 'LeadSoftwareEngineer',
    findings: [
      {
        issueId: '1'.repeat(64),
        reference: {
          path: file.path,
          fileSha256: fileHash,
          reviewId: leadId,
          findingIndex: 0,
          leaseId: '9'.repeat(32),
          responseSha256: '9'.repeat(64),
        },
        finding: {
          path: file.path,
          fileSha256: fileHash,
          severity: 'Major',
          requirement: 'The page divides the total between the people',
          evidence: '<p id="each"></p>',
          recommendation: 'Divide the total by the number of people.',
        },
      },
    ],
  },
};

const recheck = (verdict) => ({
  id: recheckId,
  cycleId,
  state: 'Succeeded',
  createdUtc: time,
  findings: [
    {
      reviewId: leadId,
      findingIndex: 0,
      origin: 'LeadSoftwareEngineer',
      path: file.path,
      gate: 'Passed',
      verdict,
      state: 'Open',
    },
  ],
});

// Each state is the saved evidence the pages read, nothing more.
const states = {
  'nothing-yet': {},
  running: { run: savedRun, delivery: delivery(), lead: review(leadId, 'Running') },
  'model-not-loaded': {
    run: savedRun,
    delivery: delivery(),
    lead: review(leadId, 'Failed', { errorCode: 'LOCAL_MODEL_NOT_LOADED' }),
  },
  findings: {
    run: savedRun,
    delivery: delivery(),
    lead: review(leadId, 'Reviewed', {
      current: true,
      findings: [
        finding('Major', 'Each person is shown their position in the list, not the amount to pay.'),
        finding('Minor', 'Some totals are a cent too high.'),
      ],
    }),
  },
  repair: {
    run: runningRun,
    delivery: delivery(),
    lead: review(leadId, 'Reviewed', {
      current: true,
      findings: [finding('Major', 'The amount shown is wrong.')],
    }),
    cycles: [cycle('Running', 'Running')],
    proposal,
  },
  recheck: {
    run: savedRun,
    delivery: delivery(),
    lead: review(leadId, 'Reviewed', {
      current: true,
      findings: [finding('Major', 'The amount shown is wrong.')],
    }),
    cycles: [cycle('Succeeded', 'Generated')],
    proposal,
    recheck: recheck('NotAddressed'),
  },
  finished: {
    run: savedRun,
    delivery: delivery({
      blockers: [],
      verification: { ...delivery().verification, staticReviewStatus: 'COMPLETE' },
    }),
    lead: review(leadId, 'Reviewed', { current: true }),
    qa: review(qaId, 'Reviewed', { current: true }),
  },
};

function emptyRead(suffix) {
  if (suffix === '/coordination')
    return { projectId: A, planning: null, source: null, executionEnabled: false };
  if (suffix === '/architecture-decisions') return { schemaVersion: 1, decisions };
  if (suffix === '/engineering-delegation') return { policy: null };
  if (suffix === '/collaboration/latest') return { session: null };
  if (suffix === '/handoffs') return { handoffs: [] };
  if (suffix === '/work-plan') return { projectId: A, plan: null };
  return undefined;
}

function routes(state) {
  const {
    run = null,
    delivery: d = null,
    lead = null,
    qa = null,
    cycles = [],
    proposal: p = null,
    recheck: r = null,
  } = state;
  return (suffix) => {
    if (suffix === '/interview')
      return {
        projectId: A,
        model: 'fixture:7b',
        lastSequence: 3,
        readyForSpecification: true,
        nextTurnIsFinalAnswer: false,
        messages: [
          {
            sequence: 1,
            role: 'assistant',
            content: 'What should the page do?',
            createdUtc: time,
            choice: null,
          },
          {
            sequence: 2,
            role: 'owner',
            content: 'Split a restaurant bill between a number of people.',
            createdUtc: time,
            choice: null,
          },
          {
            sequence: 3,
            role: 'assistant',
            content: 'The specification below describes that page.',
            createdUtc: time,
            choice: null,
          },
        ],
        specification: spec,
      };
    if (suffix === '/implementation-plan')
      return { schemaVersion: 1, plan, history: [], architecture };
    if (suffix === '/engineering-runs/latest') return { snapshot: run };
    if (suffix === '/lead-reviews/latest') return { snapshot: lead };
    if (suffix === '/qa-reviews/latest') return { snapshot: qa };
    if (suffix === '/repair-proposals/latest') return { snapshot: p };
    if (suffix === '/repair-cycles') return { cycles };
    if (suffix === '/engineering-runs/' + runId) return run;
    if (suffix === '/repair-cycles/' + cycleId + '/recheck/latest') return r;
    if (suffix === '/repair-cycles/' + cycleId + '/recheck/' + recheckId) return r;
    if (suffix === '/engineering-messages') return { messages: [] };
    if (suffix === '/agent-communications') return { messages: [] };
    if (suffix === '/engineering-issues')
      return {
        projectId: A,
        runId: run ? runId : null,
        sourceSha256: run ? sourceHash : null,
        planSha256: planHash,
        currentSource: !!run,
        issues: [],
        verified: false,
      };
    if (suffix === '/repair-proposals/' + proposalId + '/recovery')
      return {
        outcomes: [],
        cycleInFlight: false,
        alternateStrategyUsed: false,
        decision: { action: 'Continue', reason: 'None' },
        stopped: null,
        latestRunId: run ? runId : null,
        latestSourceSha256: run ? sourceHash : null,
      };
    if (suffix === '/adaptive-work-plan')
      return {
        projectId: A,
        planSha256: planHash,
        runId: run ? runId : null,
        sourceSha256: run ? sourceHash : null,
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
      return (
        d ?? {
          projectId: A,
          runId: null,
          sourceSha256: null,
          lineageSha256: null,
          planSha256: planHash,
          specificationSha256: specHash,
          architectureSha256: archHash,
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
        }
      );
    return emptyRead(suffix);
  };
}

const unhandled = new Set();

// A page that cannot read its fixture would screenshot an error, which proves nothing.
function watch(page) {
  page.on('pageerror', (error) => console.error('page error: ' + error.message));
  page.on('console', (message) => {
    if (message.type() === 'error') console.error('console error: ' + message.text());
  });
}

async function install(page, state) {
  const read = routes(state);
  await page.route('**/api/**', async (route) => {
    const request = route.request();
    const u = new URL(request.url());
    const path = u.pathname;
    const json = (value, status = 200) => route.fulfill({ json: value, status });
    if (path === '/api/local-session')
      return json({ sessionToken: 'd'.repeat(64), lifetimeSeconds: 3600 });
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
        knowledgeEnabled: false,
        mcpFixtureEnabled: false,
        observatoryEnabled: false,
        observatoryRoleCoverageEnabled: false,
        observatoryProtectedCaptureEnabled: false,
      });
    if (path === '/api/models') return json({ models: ['fixture:7b'] });
    if (path === '/api/runtime-profiles') return json({ profiles: [] });
    if (path === '/api/agents/roster')
      return json({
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
      });
    if (path === '/api/projects' && request.method() === 'GET') return json([project]);
    if (/\/agent-models$/.test(path))
      return json({
        agents: roleKeys.map((role) => ({
          role,
          model: 'fixture:7b',
          overridden: false,
          source: 'HostConfiguration',
        })),
      });
    if (/\/inference-leases$/.test(path)) return json({ leases: [] });
    if (path === '/api/projects/' + A) return json(project);
    if (path === '/api/projects/' + A + '/activity')
      return json({ events: [], nextAfter: Number(u.searchParams.get('after')) || 0 });
    const scoped = new RegExp('^/api/projects/' + A + '(/.*)$').exec(path);
    if (scoped && request.method() === 'GET') {
      const value = read(scoped[1]);
      if (value !== undefined) return json(value);
      unhandled.add(scoped[1]);
      return json({ error: 'NOT_FOUND' }, 404);
    }
    if (request.method() !== 'GET') return json({ error: 'READ_ONLY_CAPTURE' }, 409);
    unhandled.add(path);
    return json({ error: 'NOT_FOUND' }, 404);
  });
}

const sizes = [
  { name: '1920', width: 1920, height: 1080 },
  { name: '1366', width: 1366, height: 768 },
];
const schemes = ['light', 'dark'];
const pages = ['home', 'conversation', 'team', 'engineering', 'quality', 'activity'];

async function main() {
  const out = process.argv[2];
  if (!out) throw new Error('Give the output folder, for example ../../artifacts/ux/before');
  await mkdir(out, { recursive: true });
  const server = createServer(async (req, res) => {
    const path = new URL(req.url, 'http://127.0.0.1').pathname;
    const asset = /^\/product\/assets\/([A-Za-z0-9_-]+\.(?:js|css))$/.exec(path);
    const name = path === '/' ? 'product.html' : asset ? join('assets', asset[1]) : null;
    if (!name) return void res.writeHead(404).end();
    try {
      const body = await readFile(join(root, name));
      res
        .writeHead(200, {
          'Content-Type': name.endsWith('.js')
            ? 'text/javascript'
            : name.endsWith('.css')
              ? 'text/css'
              : 'text/html',
          'Cache-Control': 'no-store',
        })
        .end(body);
    } catch {
      res.writeHead(404).end();
    }
  });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  const url = 'http://127.0.0.1:' + server.address().port + '/';
  const browser = await chromium.launch();
  let shots = 0;
  try {
    // Every page, in the state where a review has findings: the busiest the pages get.
    for (const size of sizes) {
      for (const scheme of schemes) {
        const context = await browser.newContext({
          viewport: { width: size.width, height: size.height },
          colorScheme: scheme,
        });
        const page = await context.newPage();
        watch(page);
        await install(page, states.findings);
        for (const view of pages) {
          await page.goto(url + '#project=' + A + '&view=' + view);
          await page.waitForLoadState('networkidle');
          await page.waitForTimeout(400);
          await page.screenshot({
            path: join(out, `page-${view}-${size.name}-${scheme}.png`),
            fullPage: true,
          });
          shots++;
        }
        await context.close();
      }
    }
    // Quality & Delivery, in each saved state.
    for (const [label, state] of Object.entries(states)) {
      for (const [size, scheme] of [
        [sizes[0], 'light'],
        [sizes[1], 'dark'],
      ]) {
        const context = await browser.newContext({
          viewport: { width: size.width, height: size.height },
          colorScheme: scheme,
        });
        const page = await context.newPage();
        watch(page);
        await install(page, state);
        await page.goto(url + '#project=' + A + '&view=quality');
        await page.waitForLoadState('networkidle');
        await page.waitForTimeout(500);
        await page.screenshot({
          path: join(out, `quality-${label}-${size.name}-${scheme}.png`),
          fullPage: true,
        });
        shots++;
        await context.close();
      }
    }
  } finally {
    await browser.close();
    await new Promise((resolve) => server.close(resolve));
  }
  console.log('Captured ' + shots + ' screenshots into ' + out);
  if (unhandled.size)
    console.log('Endpoints the fixture does not answer: ' + [...unhandled].join(', '));
}

await main();
