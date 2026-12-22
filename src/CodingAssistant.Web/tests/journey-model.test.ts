import { test } from 'node:test';
import assert from 'node:assert/strict';
import { deriveJourney, type JourneyEvidence } from '../src/product/journeyModel.ts';
import {
  planningFocus,
  decisionState,
  conversationFocus,
  collaborationLanding,
} from '../src/product/collaborationPresentation.ts';
import { interviewView, decisionView, planReadView } from '../src/product/planningModel.ts';
import { runView, deliveryView } from '../src/product/engineeringModel.ts';
import { deliveryDetails, reviewView } from '../src/product/qualityModel.ts';

const p = 'a'.repeat(32),
  rid = 'b'.repeat(32),
  h = 'c'.repeat(64),
  l = 'd'.repeat(64),
  t = '2026-12-12T00:00:00Z';
const spec = {
  version: 1,
  sha256: h,
  model: 'fixture:7b',
  content: 'Requirements',
  status: 'Approved',
  createdUtc: t,
  approvedUtc: t,
};
const interview = interviewView(
  {
    projectId: p,
    lastSequence: 0,
    messages: [],
    model: null,
    readyForSpecification: false,
    nextTurnIsFinalAnswer: false,
    specification: spec,
  },
  p,
);
const options = [
  { id: 'first', label: 'First', benefit: 'Benefit', tradeoff: 'Tradeoff', runtimeProfileId: null },
  {
    id: 'second',
    label: 'Second',
    benefit: 'Benefit',
    tradeoff: 'Tradeoff',
    runtimeProfileId: null,
  },
];
const decisions = ['technology-stack', 'architecture-style'].map((topic) =>
  decisionView(
    {
      projectId: p,
      topic,
      revision: 1,
      schemaVersion: 1,
      specificationVersion: 1,
      specificationSha256: h,
      proposalSha256: h,
      recommendedOptionId: 'first',
      selectedOptionId: 'first',
      rationale: 'Rationale',
      options,
      status: 'Approved',
      effectiveStatus: 'Approved',
      specificationCurrent: true,
      proposedUtc: t,
      reviewedUtc: t,
    },
    p,
  ),
);
const architecture = {
  status: 'Ready',
  readyForSourceGeneration: true,
  architectureSha256: h,
  blockingTopics: [],
  approvedChoices: decisions.map((d) => ({
    topic: d.topic,
    revision: d.revision,
    proposalSha256: d.proposalSha256,
    selectedOptionId: 'first',
    ...options[0],
  })),
};
const plan = {
  projectId: p,
  revision: 1,
  specificationVersion: 1,
  specificationSha256: h,
  architectureSha256: h,
  planSha256: h,
  status: 'Approved',
  effectiveStatus: 'Approved',
  current: true,
  createdUtc: t,
  approvedUtc: t,
  model: 'fixture:7b',
  outline: {
    tasks: [
      { id: 'one', title: 'One', description: 'One', dependsOn: [], acceptanceCriteria: ['One'] },
    ],
    summary: 'Plan',
    testStrategy: [],
    risks: [],
  },
};
const planning = planReadView({ schemaVersion: 1, architecture, plan, history: [] }, p);
const file = {
  path: 'index.html',
  purpose: 'Source',
  content: 'saved',
  sha256: h,
  lastWorkItemId: 'one',
  updatedUtc: t,
};
const run = runView(
  {
    run: {
      id: rid,
      projectId: p,
      planRevision: 1,
      planSha256: h,
      specificationVersion: 1,
      specificationSha256: h,
      architectureSha256: h,
      model: 'fixture:7b',
      state: 'Generated',
      phase: 'Generated',
      errorCode: null,
      createdUtc: t,
      updatedUtc: t,
    },
    tasks: [
      {
        id: 'one',
        ordinal: 0,
        title: 'One',
        state: 'Completed',
        summary: 'Saved',
        startedUtc: t,
        completedUtc: t,
      },
    ],
    files: [file],
    events: [],
  },
  p,
);
const rawDelivery = {
  projectId: p,
  runId: rid,
  sourceSha256: h,
  lineageSha256: l,
  planSha256: h,
  architectureSha256: h,
  specificationSha256: h,
  currentSource: true,
  implementationComplete: true,
  blockers: [],
  requiredVerification: [],
  plannedRisks: [],
  artifacts: [{ path: file.path, sha256: file.sha256 }],
  verification: {
    staticReviewStatus: 'INCOMPLETE',
    buildStatus: 'NOT_VERIFIED',
    functionalStatus: 'NOT_VERIFIED',
    runtimeProfileId: null,
    runtimeQualificationStatus: 'NO_QUALIFIED_PROFILE',
    mandatoryRuntimeChecks: [],
    stage: 'SOURCE_GENERATED',
  },
  executionEnabled: false,
  verified: false,
  productAccepted: false,
  deliveryAllowed: false,
  engineeringComplete: false,
  smoke: [],
};
const delivery = deliveryView(rawDelivery, p),
  details = deliveryDetails(rawDelivery, p);
const rawReview = {
  id: 'e'.repeat(32),
  projectId: p,
  runId: rid,
  planSha256: h,
  sourceSha256: h,
  lineageSha256: l,
  bindingSha256: h,
  model: 'fixture:7b',
  modelDigest: h,
  state: 'Reviewed',
  disposition: 'Accepted',
  errorCode: null,
  current: true,
  executionEnabled: false,
  verified: false,
  reports: [],
};
const lead = reviewView(rawReview, p, 'lead'),
  qa = reviewView({ ...rawReview, id: 'f'.repeat(32), criteria: [] }, p, 'qa');
const ready = {
  kind: 'ready' as const,
  projectId: p,
  interview,
  decisions,
  planning,
  run,
  delivery,
  details,
  lead: null,
  qa: null,
  recovery: {
    proposal: null,
    cycles: [],
    recheck: null,
    root: null,
    issues: { runId: rid, sourceSha256: h, planSha256: h, currentSource: true, issues: [] },
  },
  policy: null,
  collaboration: null,
  activeRoles: [],
};
test('journey never treats failed, uncertain or foreign readback as ready', () => {
  for (const kind of ['read-error', 'mutation-uncertain'] as const)
    assert.equal(deriveJourney(p, { kind, projectId: p }).status, 'uncertain');
  assert.equal(deriveJourney(p, { kind: 'loading', projectId: p }).action, null);
  assert.equal(deriveJourney(p, { ...ready, projectId: rid }).action, 'refresh');
  assert.equal(
    deriveJourney(p, { ...ready, delivery: { ...delivery, runId: null } }).status,
    'uncertain',
  );
  assert.equal(
    deriveJourney(p, {
      ...ready,
      planning: { ...planning, plan: { ...plan, architectureSha256: l } },
    }).status,
    'uncertain',
  );
});
test('current source leads to Lead review then QA review, never automatic dispatch', () => {
  assert.equal(deriveJourney(p, ready).action, 'start-lead-review');
  assert.equal(deriveJourney(p, { ...ready, lead }).action, 'start-qa-review');
  assert.equal(deriveJourney(p, { ...ready, lead, qa }).status, 'uncertain');
  assert.equal(
    deriveJourney(p, { ...ready, lead: { ...lead, lineageSha256: h } }).status,
    'uncertain',
  );
  assert.equal(
    deriveJourney(p, {
      ...ready,
      lead: { ...lead, state: 'Failed', errorCode: 'MODEL_OUTPUT_REJECTED' },
    }).action,
    'inspect-review',
  );
  assert.equal(
    deriveJourney(p, { ...ready, lead: { ...lead, state: 'Running' } }).status,
    'running',
  );
});
test('ordinary stage guidance stays bound to saved approvals', () => {
  const emptyDelivery = deliveryView(
    {
      ...rawDelivery,
      runId: null,
      sourceSha256: null,
      lineageSha256: null,
      planSha256: null,
      architectureSha256: null,
      specificationSha256: null,
      currentSource: false,
      implementationComplete: false,
      artifacts: [],
    },
    p,
  );
  const emptyPlanning = planReadView(
    {
      schemaVersion: 1,
      architecture: {
        ...architecture,
        readyForSourceGeneration: false,
        architectureSha256: null,
        blockingTopics: ['technology-stack', 'architecture-style'],
        approvedChoices: [],
      },
      plan: null,
      history: [],
    },
    p,
  );
  const entry = {
    ...ready,
    run: null,
    delivery: emptyDelivery,
    planning: emptyPlanning,
    decisions: [],
    recovery: { ...ready.recovery, issues: null },
  };
  const check = (e: JourneyEvidence, action: string) =>
    assert.equal(deriveJourney(p, e).action, action);
  check({ ...entry, interview: { ...interview, specification: null } }, 'begin-discovery');
  check(
    { ...entry, interview: { ...interview, specification: { ...spec, status: 'Draft' } } },
    'approve-specification',
  );
  check(entry, 'request-architecture');
  check({ ...entry, decisions, planning: { ...planning, plan: null } }, 'generate-plan');
  check(
    { ...entry, decisions, planning: { ...planning, plan: { ...plan, status: 'Proposed' } } },
    'approve-plan',
  );
  check(
    {
      ...entry,
      decisions,
      planning,
      delivery: { ...emptyDelivery, planSha256: h, specificationSha256: h, architectureSha256: h },
    },
    'start-source',
  );
  assert.equal(deriveJourney(p, { ...entry, decisions, planning }).status, 'uncertain');
});
test('active and interrupted runs never recommend a blind new source run', () => {
  assert.equal(
    deriveJourney(p, {
      ...ready,
      recovery: { ...ready.recovery, issues: null },
      run: { ...run, run: { ...run.run, state: 'Running' } },
    }).status,
    'running',
  );
  assert.equal(
    deriveJourney(p, {
      ...ready,
      recovery: { ...ready.recovery, issues: null },
      run: { ...run, run: { ...run.run, state: 'Interrupted' } },
    }).action,
    'inspect-run',
  );
  assert.equal(
    deriveJourney(p, {
      ...ready,
      recovery: { ...ready.recovery, issues: null },
      run: { ...run, run: { ...run.run, state: 'Failed', phase: 'RepairFailed' } },
    }).action,
    'inspect-recovery',
  );
});

test('repair jobs take precedence over fresh review recommendations; a completed child requires its own recheck', () => {
  const cycle = {
    id: '1'.repeat(32),
    runId: rid,
    parentRunId: '2'.repeat(32),
    proposalId: '3'.repeat(32),
    model: 'fixture:7b',
    paths: ['index.html'],
    parentSourceSha256: l,
    sourceSha256: h,
    bindingSha256: h,
    jobState: 'Succeeded',
    runStatus: 'Generated',
    phase: 'RepairGenerated',
    errorCode: null,
    current: true,
    createdUtc: t,
    stagedProtocol: null,
    grantId: null,
  };
  const root = {
    proposalId: cycle.proposalId,
    value: {
      outcomes: [],
      cycleInFlight: true,
      alternateStrategyUsed: false,
      action: 'Continue',
      reason: 'None',
      stopped: null,
      latestRunId: rid,
      latestSourceSha256: h,
    },
  };
  const e = {
    ...ready,
    recovery: {
      ...ready.recovery,
      cycles: [cycle],
      root,
      recheck: { cycleId: cycle.id, value: null },
    },
  };
  assert.equal(deriveJourney(p, e).action, 'review-recheck');
  assert.equal(
    deriveJourney(p, { ...e, recovery: { ...e.recovery, recheck: null } }).status,
    'uncertain',
  );
  assert.equal(
    deriveJourney(p, {
      ...e,
      recovery: {
        ...e.recovery,
        root: { ...root, value: { ...root.value, latestSourceSha256: l } },
      },
    }).status,
    'uncertain',
  );
  const running = { ...run, run: { ...run.run, state: 'Running' } };
  for (const jobState of ['Queued', 'Admitted', 'Running']) {
    const state = deriveJourney(p, {
      ...e,
      run: running,
      recovery: {
        ...e.recovery,
        issues: null,
        cycles: [{ ...cycle, jobState, runStatus: 'Running' }],
      },
    });
    assert.equal(state.status, jobState === 'Running' ? 'running' : 'queued');
    assert.equal(state.action, null);
  }
  assert.equal(
    deriveJourney(p, {
      ...e,
      run: { ...run, run: { ...run.run, state: 'Failed' } },
      recovery: {
        ...e.recovery,
        issues: null,
        cycles: [{ ...cycle, jobState: 'Failed', runStatus: 'Failed' }],
      },
    }).status,
    'failed',
  );
});
test('source-only completion requires matching review delivery evidence and never implies verified runtime', () => {
  const reviewEvidence = [lead, qa].map((r, i) => ({
    role: i ? 'QaEngineer' : 'LeadSoftwareEngineer',
    reviewId: r.id,
    runId: r.runId,
    sourceSha256: r.sourceSha256,
    lineageSha256: r.lineageSha256,
    bindingSha256: r.bindingSha256,
    model: r.model,
    state: 'Reviewed',
    current: true,
    findings: 0,
    blockingFindings: 0,
    acceptedReports: 1,
  }));
  const e = {
    ...ready,
    lead,
    qa,
    details: { ...details, reviews: reviewEvidence },
    delivery: {
      ...delivery,
      blockers: ['QUALIFIED_VERIFICATION_REQUIRED', 'PRODUCT_ACCEPTANCE_REQUIRED'],
    },
  };
  assert.equal(deriveJourney(p, e).status, 'source-only-complete');
  assert.equal(
    deriveJourney(p, {
      ...e,
      delivery: { ...e.delivery, blockers: ['BEHAVIORAL_CONTRACT_REVIEW_REQUIRED'] },
    }).status,
    'blocked',
  );
  assert.equal(
    deriveJourney(p, { ...e, delivery: { ...e.delivery, blockers: ['UNRESOLVED_STATIC_ISSUES'] } })
      .action,
    'prepare-finding-proposal',
  );
  assert.equal(deriveJourney(p, { ...e, activeRoles: ['TechnicalLead'] }).status, 'running');
});

test('the final interview acknowledgement is not an unnecessary decision when the Host reports readiness', () => {
  const emptyDelivery = {
    ...delivery,
    runId: null,
    planSha256: null,
    specificationSha256: null,
    architectureSha256: null,
    sourceSha256: null,
    lineageSha256: null,
    currentSource: false,
    implementationComplete: false,
    artifacts: [],
  };
  const emptyPlanning = {
    ...planning,
    plan: null,
    architecture: {
      ...architecture,
      readyForSourceGeneration: false,
      architectureSha256: null,
      approvedChoices: [],
      blockingTopics: ['technology-stack', 'architecture-style'],
    },
  };
  const message = {
    sequence: 1,
    role: 'assistant',
    content: 'Question',
    createdUtc: t,
    choice: null,
  };
  const e = {
    ...ready,
    run: null,
    delivery: emptyDelivery,
    planning: emptyPlanning,
    decisions: [],
    recovery: { ...ready.recovery, issues: null },
    interview: {
      ...interview,
      specification: null,
      model: 'fixture:7b',
      messages: [message, { ...message, sequence: 2, role: 'owner' }, { ...message, sequence: 3 }],
      lastSequence: 3,
      readyForSpecification: true,
      nextTurnIsFinalAnswer: true,
    },
  };
  assert.equal(deriveJourney(p, e).action, 'draft-specification');
  assert.equal(
    deriveJourney(p, { ...e, interview: { ...e.interview, readyForSpecification: false } }).action,
    'answer-question',
  );
});

test('focused collaboration follows actual saved requirements and required approvals', () => {
  const saved = interview.specification!;
  assert.equal(planningFocus(null, decisions), 'specification');
  assert.equal(planningFocus({ ...saved, status: 'Draft' }, decisions), 'specification');
  assert.equal(planningFocus(saved, []), 'technology-stack');
  assert.equal(planningFocus(saved, [decisions[0]]), 'architecture-style');
  assert.equal(planningFocus(saved, decisions), 'plan');
  assert.equal(
    planningFocus(saved, [{ ...decisions[0], specificationCurrent: false }, decisions[1]]),
    'technology-stack',
  );
  assert.equal(
    decisionState({ ...decisions[0], specificationCurrent: false }, saved),
    'Historical / stale',
  );
  assert.equal(decisionState(decisions[0], saved), 'Approved');
  const state = deriveJourney(p, ready);
  assert.equal(conversationFocus({ ...saved, status: 'Draft' }, true, 1, state), 'specification');
  assert.equal(conversationFocus(null, true, 1, state), 'draft');
  assert.equal(conversationFocus(null, false, 1, state), 'question');
  assert.equal(collaborationLanding({ ...state, destination: 'planning' }), 'planning');
  assert.equal(collaborationLanding({ ...state, destination: 'quality' }), 'conversation');
});
