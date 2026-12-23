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
import { deliveryDetails, reviewView, qualityStep } from '../src/product/qualityModel.ts';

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

test('an open question to the Technical Lead does not hide the step after two finished reviews', () => {
  const h2 = 'c'.repeat(64);
  const policy = {
    current: true,
    status: 'Approved',
    planSha256: h2,
    planRevision: 1,
    specificationSha256: h2,
    specificationVersion: 1,
    architectureSha256: h2,
    policySha256: h2,
    revision: 1,
    operations: ['SendMessage'],
  } as unknown as NonNullable<Extract<JourneyEvidence, { kind: 'ready' }>['policy']>;
  const collaboration = {
    id: '9'.repeat(32),
    revision: 1,
    current: true,
    state: 'AwaitingDecision',
    bindingSha256: h2,
    createdUtc: t,
    updatedUtc: t,
    binding: {
      projectId: p,
      runId: rid,
      planSha256: h2,
      sourceSha256: h2,
      lineageSha256: l,
      policyRevision: 1,
      policySha256: h2,
    },
  };
  const open = { ...ready, policy, collaboration };
  assert.equal(deriveJourney(p, open).action, 'inspect-collaboration');
  assert.equal(deriveJourney(p, { ...open, lead }).action, 'inspect-collaboration');
  assert.notEqual(deriveJourney(p, { ...open, lead, qa }).action, 'inspect-collaboration');
  // A restart of the application marks the session as interrupted.
  const interrupted = { ...open, collaboration: { ...collaboration, state: 'Interrupted' } };
  assert.notEqual(deriveJourney(p, { ...interrupted, lead, qa }).action, 'inspect-collaboration');
  // It must still belong to the approved permission and the current source.
  assert.equal(deriveJourney(p, { ...open, lead, qa, policy: null }).status, 'uncertain');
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

// A severe Lead finding on the current source, with or without the owner's answer.
const concern = (classification?: string, byOwner = true, reviewId = lead.id) => ({
  id: h,
  state: 'Open',
  path: 'index.html',
  fileSha256: h,
  origin: 'LeadSoftwareEngineer',
  category: 'Correctness',
  severity: 'Major',
  evidence: 'Evidence',
  requirement: 'Requirement',
  recommendation: 'Recommendation',
  sourceExcerpt: 'saved',
  references: [
    {
      reviewId: lead.id,
      path: 'index.html',
      leaseId: 'd'.repeat(32),
      findingIndex: 0,
      responseSha256: h,
      current: true,
      latestReview: true,
    },
  ],
  dispositions: [],
  triage: classification ? [{ reviewId, findingIndex: 0, classification, byOwner }] : [],
});

test('a rechecked repair names its round, counts what is open and leads to the next round', () => {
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
  const finding = (verdict: string, gate = 'Passed') => ({
    reviewId: '4'.repeat(32),
    index: 0,
    path: 'index.html',
    origin: 'LeadSoftwareEngineer',
    gate,
    verdict,
    state: 'Open',
  });
  const recovery = (value: Record<string, unknown>) => ({
    proposalId: cycle.proposalId,
    value: {
      outcomes: ['NoProgress'],
      cycleInFlight: false,
      alternateStrategyUsed: false,
      action: 'Continue',
      reason: 'None',
      stopped: null,
      latestRunId: rid,
      latestSourceSha256: h,
      ...value,
    },
  });
  const evidence = (root: ReturnType<typeof recovery>, verdicts: string[]) => ({
    ...ready,
    recovery: {
      ...ready.recovery,
      cycles: [cycle],
      root,
      recheck: {
        cycleId: cycle.id,
        value: {
          id: '5'.repeat(32),
          state: 'Succeeded',
          findings: verdicts.map((v) => finding(v)),
        },
      },
    },
  });

  // Continue, with something still open: the repaired source needs a new Lead review first, because
  // the old proposal belongs to the old source. One saved outcome is round 1, not round 2.
  const next = deriveJourney(p, evidence(recovery({}), ['NotAddressed', 'Addressed']));
  assert.equal(next.status, 'owner-action');
  assert.equal(next.action, 'start-lead-review');
  assert.match(next.reason, /^Round 1 has been rechecked\. 1 of 2 findings is still open/);
  assert.match(qualityStep(next, { lead: null, qa: null }).body, /^Round 1 has been rechecked/);

  // After a round without progress the application starts that review itself.
  const change = evidence(recovery({ action: 'ChangeStrategy' }), ['NotAddressed']);
  const changed = deriveJourney(p, { ...change, lead: { ...lead, state: 'Running' } });
  assert.equal(changed.status, 'running');
  assert.match(changed.reason, /^Round 1 did not make progress/);
  // It is not "running" when no review runs, and a failed one is named.
  assert.equal(deriveJourney(p, change).action, 'start-lead-review');
  assert.equal(
    deriveJourney(p, { ...change, lead: { ...lead, state: 'Failed', errorCode: 'X' } }).action,
    'inspect-review',
  );

  // Once the new proposal exists, the owner classifies it and authorizes the next repair.
  const fresh = {
    id: '6'.repeat(32),
    current: true,
    origin: 'LeadSoftwareEngineer',
    reviewId: lead.id,
    runId: rid,
    sourceSha256: h,
    lineageSha256: l,
    planSha256: h,
    findings: [{}],
    decisions: [],
    candidatePaths: [],
  } as unknown as NonNullable<typeof ready.recovery.proposal>;
  const second = (proposal: object) =>
    deriveJourney(p, {
      ...change,
      lead,
      recovery: { ...change.recovery, proposal: { ...fresh, ...proposal } },
    });
  assert.equal(second({}).action, 'review-triage');
  assert.match(second({}).reason, /^Round 1 did not make progress/);
  assert.equal(
    second({
      decisions: [{ classification: 'ImplementationDefect' }],
      candidatePaths: ['index.html'],
    }).action,
    'review-repair',
  );

  // New findings count against the round until the owner answers them, so that stop is not final.
  const unanswered = evidence(
    recovery({ action: 'Escalate', reason: 'NoProgressAfterStrategyChange' }),
    ['Addressed'],
  );
  assert.equal(
    deriveJourney(p, {
      ...unanswered,
      lead,
      recovery: {
        ...unanswered.recovery,
        proposal: fresh,
        issues: { ...ready.recovery.issues!, issues: [concern()] },
      },
    }).action,
    'review-triage',
  );

  // Each way of stopping says why, in words, and offers no retry.
  for (const [reason, words] of [
    ['BudgetExhausted', /all 8 repairs allowed by this authorization have been used/],
    ['NoProgressAfterStrategyChange', /a second approach did not get further than the first/],
  ] as const) {
    const stopped = deriveJourney(
      p,
      evidence(recovery({ action: 'Escalate', reason }), ['NotAddressed']),
    );
    assert.equal(stopped.status, 'stopped');
    assert.equal(stopped.action, 'inspect-recovery');
    assert.match(stopped.reason, words);
    assert.match(stopped.reason, /Nothing retries by itself/);
    assert.equal(qualityStep(stopped, { lead: null, qa: null }).title, 'Stopped');
  }

  // Nothing open and nothing to change: the recheck no longer holds the journey up.
  const clear = deriveJourney(p, evidence(recovery({ outcomes: ['Progress'] }), ['Addressed']));
  assert.notEqual(clear.action, 'inspect-recovery');

  // A finding the owner rejected with a reason counts as handled, not as open.
  const rejected = {
    ...ready,
    recovery: {
      ...ready.recovery,
      cycles: [cycle],
      root: recovery({ outcomes: ['Progress'] }),
      recheck: {
        cycleId: cycle.id,
        value: {
          id: '5'.repeat(32),
          state: 'Succeeded',
          findings: [finding('RejectedByOwner', 'OwnerRejected'), finding('Addressed')],
        },
      },
    },
  };
  assert.notEqual(deriveJourney(p, rejected).action, 'inspect-recovery');
});

test('rejected findings do not hold up the end of the cycle, and unconfirmed repairs do', () => {
  const reviews = [lead, qa].map((r, i) => ({
    role: i ? 'QaEngineer' : 'LeadSoftwareEngineer',
    reviewId: r.id,
    runId: r.runId,
    sourceSha256: r.sourceSha256,
    lineageSha256: r.lineageSha256,
    bindingSha256: r.bindingSha256,
    model: r.model,
    state: 'Reviewed',
    current: true,
    findings: 1,
    blockingFindings: i ? 0 : 1,
    acceptedReports: 1,
  }));
  const at = (issue: ReturnType<typeof concern>, more: object = {}) =>
    deriveJourney(p, {
      ...ready,
      lead,
      qa,
      details: { ...details, reviews },
      delivery: {
        ...delivery,
        blockers: [
          'INDEPENDENT_REVIEW_CONCERNS',
          'UNRESOLVED_STATIC_ISSUES',
          'QUALIFIED_VERIFICATION_REQUIRED',
        ],
      },
      recovery: {
        ...ready.recovery,
        issues: { ...ready.recovery.issues!, issues: [issue] },
        ...more,
      },
    });

  const done = at(concern('NonBlockingImprovement'));
  assert.equal(done.status, 'source-only-complete');
  assert.match(done.reason, /1 finding you rejected stays listed/);
  // No answer, a defect, another review's answer and the Technical Lead's answer do not count.
  for (const open of [
    concern(),
    concern('ImplementationDefect'),
    concern('NonBlockingImprovement', true, '9'.repeat(32)),
    concern('NonBlockingImprovement', false),
  ])
    assert.equal(at(open).action, 'prepare-finding-proposal');
  for (const other of ['NeedsVerification', 'SpecificationAmbiguity', 'PlanChangeRequired'])
    assert.equal(at(concern(other)).action, 'inspect-recovery');

  // The last recheck decides too: a repair it did not confirm holds the end up, a rejected finding does not.
  const after = (gate: string, verdict: string) =>
    at(concern('NonBlockingImprovement'), {
      cycles: [
        {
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
        },
      ],
      root: {
        proposalId: '3'.repeat(32),
        value: {
          outcomes: ['Progress'],
          cycleInFlight: false,
          alternateStrategyUsed: false,
          action: 'Continue',
          reason: 'None',
          stopped: null,
          latestRunId: rid,
          latestSourceSha256: h,
        },
      },
      recheck: {
        cycleId: '1'.repeat(32),
        value: {
          id: '5'.repeat(32),
          state: 'Succeeded',
          findings: [
            {
              reviewId: '4'.repeat(32),
              index: 0,
              path: 'index.html',
              origin: 'LeadSoftwareEngineer',
              gate,
              verdict,
              state: 'Open',
            },
          ],
        },
      },
    });
  assert.equal(after('Passed', 'Addressed').status, 'source-only-complete');
  assert.equal(after('OwnerRejected', 'RejectedByOwner').status, 'source-only-complete');
  assert.match(after('Passed', 'NotAddressed').reason, /did not confirm 1 finding as fixed/);
});
