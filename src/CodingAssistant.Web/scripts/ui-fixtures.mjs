// Fixture data for the built product UI: the screenshots and the review-flow browser test use it.
// It starts no real Host and reads no real project.
import { createServer } from 'node:http';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const wwwroot = fileURLToPath(new URL('../../CodingAssistant.Host/wwwroot/', import.meta.url));
const root = join(wwwroot, 'product/');
export const A = 'a'.repeat(32);
const time = '2026-12-12T00:00:00Z';
const specHash = '1'.repeat(64),
  archHash = '2'.repeat(64),
  planHash = '3'.repeat(64),
  sourceHash = '4'.repeat(64),
  lineageHash = '5'.repeat(64),
  fileHash = '6'.repeat(64),
  bindingHash = '7'.repeat(64);
export const runId = '2'.repeat(32),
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
export const plan = {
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
export const file = {
  path: 'index.html',
  purpose: 'The bill splitter page',
  content: '<!doctype html>\n<input id="total">\n<input id="people">\n<p id="each"></p>\n',
  sha256: fileHash,
  lastWorkItemId: 'page',
  updatedUtc: time,
};
export const savedRun = {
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

export const finding = (severity, impact) => ({
  severity,
  category: 'Correctness',
  line: 3,
  impact,
  evidence: '<p id="each"></p>',
  resolution: 'Show how many people pay that amount, not their position in the list.',
  verification: 'Read the saved source again after the repair.',
});
export const review = (id, state, { findings = [], current = false, errorCode = null } = {}) => ({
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

export const delivery = (overrides = {}) => ({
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

export const cycle = (jobState, runStatus) => ({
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

export const proposal = {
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

export const recheck = (verdict) => ({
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

// Both reviews finished for the current source, as the delivery evidence reports them.
export const reviewedDelivery = (blockers) =>
  delivery({
    blockers,
    independentReviews: [
      ['LeadSoftwareEngineer', leadId],
      ['QaEngineer', qaId],
    ].map(([role, reviewId]) => ({
      role,
      reviewId,
      runId,
      sourceSha256: sourceHash,
      lineageSha256: lineageHash,
      bindingSha256: bindingHash,
      model: 'fixture:7b',
      state: 'Reviewed',
      current: true,
      findings: 1,
      blockingFindings: 1,
      acceptedReports: 1,
    })),
  });
export const leadFindings = [
  finding('Major', 'Each person is shown their position in the list, not the amount to pay.'),
  finding('Minor', 'Some totals are a cent too high.'),
];
const qaFinding = {
  severity: 'Major',
  requirement: 'The page must refuse a bill with zero people',
  criterionId: null,
  evidence: '<input id="people">',
  sourceExcerpt: null,
  recommendation: 'Show a message when there are no people.',
};
/** Two finished reviews that both found something: the owner decides next. */
export const toDecide = {
  run: savedRun,
  delivery: reviewedDelivery(['INDEPENDENT_REVIEW_CONCERNS']),
  lead: review(leadId, 'Reviewed', { current: true, findings: leadFindings }),
  qa: review(qaId, 'Reviewed', { current: true, findings: [qaFinding] }),
};
/** The saved list of the Lead findings, with the given answers in order. */
export const leadList = (classifications) => ({
  ...proposal,
  revision: classifications.length,
  state: classifications.length === leadFindings.length ? 'Classified' : 'Prepared',
  candidatePaths:
    classifications.length === leadFindings.length &&
    classifications.includes('ImplementationDefect')
      ? [file.path]
      : [],
  decisions: classifications.map((classification, findingIndex) => ({
    issueId: String(findingIndex + 1).repeat(64),
    path: file.path,
    findingIndex,
    classification,
    rationale: 'A saved reason for this.',
  })),
  snapshot: {
    ...proposal.snapshot,
    findings: leadFindings.map((f, findingIndex) => ({
      issueId: String(findingIndex + 1).repeat(64),
      reference: { ...proposal.snapshot.findings[0].reference, findingIndex },
      finding: {
        ...proposal.snapshot.findings[0].finding,
        severity: f.severity,
        requirement: f.impact,
      },
    })),
  },
});

// Each state is the saved evidence the pages read, nothing more.
export const states = {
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
  decide: toDecide,
  approve: {
    ...toDecide,
    proposal: leadList(['ImplementationDefect', 'NonBlockingImprovement']),
  },
  check: { ...toDecide, cycles: [cycle('Succeeded', 'Generated')] },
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
    delivery: reviewedDelivery([]),
    lead: review(leadId, 'Reviewed', { current: true }),
    qa: review(qaId, 'Reviewed', { current: true }),
  },
};

const draftSpec = { ...spec, status: 'Draft', approvedUtc: null };
const talk = (specification, readyForSpecification, messages) => ({
  projectId: A,
  model: messages.length ? 'fixture:7b' : null,
  lastSequence: messages.length,
  readyForSpecification,
  nextTurnIsFinalAnswer: false,
  messages: messages.map(([role, content, choice = null], i) => ({
    sequence: i + 1,
    role,
    content,
    createdUtc: time,
    choice,
  })),
  specification,
});
const said = [
  ['assistant', 'What should the page do?'],
  ['owner', 'Split a restaurant bill between a number of people.'],
];
const noPlan = {
  schemaVersion: 1,
  plan: null,
  history: [],
  architecture: {
    status: 'Incomplete',
    readyForSourceGeneration: false,
    architectureSha256: null,
    blockingTopics: ['technology-stack', 'architecture-style'],
    approvedChoices: [],
  },
};
const proposed = (d) => ({
  ...d,
  status: 'Proposed',
  effectiveStatus: 'Proposed',
  selectedOptionId: null,
  reviewedUtc: null,
});
const planTasks = ['Build the page', 'Add the calculation', 'Refuse a wrong number of people'].map(
  (title, i) => ({
    ...plan.outline.tasks[0],
    id: 'task-' + (i + 1),
    title,
    dependsOn: i ? ['task-' + i] : [],
  }),
);
const longPlan = { ...plan, outline: { ...plan.outline, tasks: planTasks } };
const partRun = (state, errorCode = null) => ({
  ...savedRun,
  run: { ...savedRun.run, state, phase: 'Implementing', errorCode },
  tasks: planTasks.map((t, i) => ({
    id: t.id,
    ordinal: i,
    title: t.title,
    state: ['Completed', state, 'Pending'][i],
    summary: i ? null : 'Saved source',
    startedUtc: i < 2 ? time : null,
    completedUtc: i ? null : time,
  })),
  files: [{ ...file, lastWorkItemId: 'task-1' }],
});
const planned = (p) => ({ schemaVersion: 1, plan: p, history: [], architecture });
const beforePlan = { '/implementation-plan': noPlan, '/delivery-evidence': undefined };
const nothingPlanned = {
  projectId: A,
  planSha256: null,
  specificationSha256: null,
  architectureSha256: null,
};
/** From the first question to the written code: the page and the saved evidence it reads. */
export const journeyStates = {
  'start-questions': {
    view: 'conversation',
    unplanned: true,
    reads: {
      ...beforePlan,
      '/interview': talk(null, false, []),
      '/architecture-decisions': none(),
    },
  },
  question: {
    view: 'conversation',
    unplanned: true,
    reads: {
      ...beforePlan,
      '/architecture-decisions': none(),
      '/interview': talk(null, false, [
        ...said,
        [
          'assistant',
          'Should everyone pay the same amount?',
          { kind: 'single', options: ['Yes, the same for everyone', 'No, each person can differ'] },
        ],
      ]),
    },
  },
  'write-requirements': {
    view: 'conversation',
    unplanned: true,
    reads: {
      ...beforePlan,
      '/architecture-decisions': none(),
      '/interview': talk(null, true, [...said, ['assistant', 'I know enough now.']]),
    },
  },
  'approve-requirements': {
    view: 'conversation',
    unplanned: true,
    reads: {
      ...beforePlan,
      '/architecture-decisions': none(),
      '/interview': talk(draftSpec, true, [...said, ['assistant', 'I know enough now.']]),
    },
  },
  'choose-technology': {
    view: 'planning',
    unplanned: true,
    reads: {
      ...beforePlan,
      '/architecture-decisions': { schemaVersion: 1, decisions: [proposed(decisions[0])] },
    },
  },
  'approve-plan': {
    view: 'planning',
    unplanned: true,
    reads: {
      '/implementation-plan': planned({
        ...longPlan,
        status: 'Proposed',
        effectiveStatus: 'Proposed',
        approvedUtc: null,
      }),
    },
  },
  'write-code': { view: 'engineering', reads: { '/implementation-plan': planned(longPlan) } },
  writing: {
    view: 'engineering',
    run: partRun('Running'),
    delivery: delivery({ currentSource: false, implementationComplete: false }),
    reads: { '/implementation-plan': planned(longPlan) },
  },
  'writing-stopped': {
    view: 'engineering',
    run: partRun('Failed', 'MODEL_OUTPUT_TRUNCATED'),
    delivery: delivery({ currentSource: false, implementationComplete: false }),
    reads: { '/implementation-plan': planned(longPlan) },
  },
  written: { view: 'engineering', run: savedRun, delivery: delivery() },
};
function none() {
  return { schemaVersion: 1, decisions: [] };
}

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
    if (state.reads?.[suffix] !== undefined) return state.reads[suffix];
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
    if (suffix === '/repair-cycles/' + cycleId + '/recheck/latest') return r ?? undefined;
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
          ...(state.unplanned ? nothingPlanned : {}),
        }
      );
    return emptyRead(suffix);
  };
}

export const unhandled = new Set();

// A page that cannot read its fixture would screenshot an error, which proves nothing.
export function watch(page) {
  page.on('pageerror', (error) => console.error('page error: ' + error.message));
  page.on('console', (message) => {
    if (message.type() === 'error') console.error('console error: ' + message.text());
  });
}

/** `state` may be a function, so a test can change what is saved. `write` answers the other methods. */
export async function install(page, state, write = null) {
  const read = (suffix) => routes(typeof state === 'function' ? state() : state)(suffix);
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
        documentationFetchEnabled: false,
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
    if (scoped && write) {
      const value = write(scoped[1], request.postDataJSON());
      if (value !== undefined) return json(value);
    }
    if (request.method() !== 'GET') return json({ error: 'READ_ONLY_CAPTURE' }, 409);
    unhandled.add(path);
    return json({ error: 'NOT_FOUND' }, 404);
  });
}

export async function serve() {
  const server = createServer(async (req, res) => {
    const path = new URL(req.url, 'http://127.0.0.1').pathname;
    const asset = /^\/product\/assets\/([A-Za-z0-9_-]+\.(?:js|css))$/.exec(path);
    // The standalone Observatory is the other built bundle, served from its own folder
    // exactly as the Host serves it. It is the page that keeps its own page-level CSS,
    // so a test has to be able to open it, not only the pane embedded in the shell.
    const obs = /^\/observatory\/(?:index\.html)?$/.test(path)
      ? join(wwwroot, 'observatory', 'index.html')
      : /^\/observatory\/assets\/([A-Za-z0-9_-]+\.(?:js|css))$/.exec(path);
    const name = path === '/' ? 'product.html' : asset ? join('assets', asset[1]) : null;
    const file =
      typeof obs === 'string'
        ? obs
        : obs
          ? join(wwwroot, 'observatory', 'assets', obs[1])
          : name
            ? join(root, name)
            : null;
    if (!file) return void res.writeHead(404).end();
    try {
      const body = await readFile(file);
      res
        .writeHead(200, {
          'Content-Type': file.endsWith('.js')
            ? 'text/javascript'
            : file.endsWith('.css')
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
  return { server, url: 'http://127.0.0.1:' + server.address().port + '/' };
}
