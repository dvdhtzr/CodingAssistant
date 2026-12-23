import {
  currentDecision,
  requiredTopics,
  type Interview,
  type Decision,
  type Plan,
  type planReadView,
} from './planningModel.ts';
import {
  boundRun,
  resumable,
  sameSource,
  type Run,
  type Delivery,
  type Policy,
  policyCurrent,
} from './engineeringModel.ts';
import { currentReview, type Review, type deliveryDetails } from './qualityModel.ts';
import type { Destination } from './model.ts';
import type { Proposal, Cycle, readRecheck, readRecovery } from './repairReadback';
import { ownerAnswer, type IssuePage } from './issueModel.ts';
import type { readSession } from './TeamAuthorization';

export type JourneyStage =
  | 'discovery'
  | 'requirements'
  | 'architecture'
  | 'plan'
  | 'implementation'
  | 'review'
  | 'recovery'
  | 'delivery';
export type JourneyStatus =
  | 'waiting'
  | 'uncertain'
  | 'blocked'
  | 'ready'
  | 'owner-action'
  | 'running'
  | 'stopped'
  | 'failed'
  | 'queued'
  | 'source-only-complete';
export type JourneyAction =
  | 'refresh'
  | 'begin-discovery'
  | 'answer-question'
  | 'draft-specification'
  | 'approve-specification'
  | 'request-architecture'
  | 'review-architecture'
  | 'generate-plan'
  | 'approve-plan'
  | 'start-source'
  | 'resume-source'
  | 'inspect-run'
  | 'start-lead-review'
  | 'start-qa-review'
  | 'inspect-review'
  | 'inspect-recovery'
  | 'inspect-delivery'
  | 'review-triage'
  | 'review-repair'
  | 'review-recheck'
  | 'inspect-collaboration'
  | 'prepare-finding-proposal';
export type JourneyState = {
  stage: JourneyStage;
  status: JourneyStatus;
  destination: Destination;
  role: string;
  reason: string;
  /** What the last recheck left behind, when this step follows a repair. */
  round?: string;
  action: JourneyAction | null;
  topic?: string;
};
type PlanningRead = ReturnType<typeof planReadView>;
type Details = ReturnType<typeof deliveryDetails>;
export type RecoveryEvidence = {
  proposal: Proposal | null;
  cycles: readonly Cycle[];
  recheck: { cycleId: string; value: Awaited<ReturnType<typeof readRecheck>> } | null;
  root: { proposalId: string; value: Awaited<ReturnType<typeof readRecovery>> } | null;
  issues: IssuePage | null;
};
type ReadyEvidence = {
  projectId: string;
  interview: Interview;
  decisions: readonly Decision[];
  planning: PlanningRead;
  run: Run | null;
  delivery: Delivery;
  details: Details;
  lead: Review | null;
  qa: Review | null;
  recovery: RecoveryEvidence;
  policy: Policy | null;
  collaboration: Awaited<ReturnType<typeof readSession>>;
  activeRoles: readonly string[];
};
export type JourneyEvidence =
  | {
      kind: 'loading' | 'read-error' | 'mutation-uncertain' | 'mutation-pending';
      projectId: string;
    }
  | ({ kind: 'ready' } & ReadyEvidence);

// Presentation only: the returned action is a recommendation, never admission.
// Callers must obtain a fresh, project-scoped, validated readback. An incomplete
// recovery projection must never be interpreted as no outstanding recovery.
function state(
  stage: JourneyStage,
  status: JourneyStatus,
  destination: Destination,
  role: string,
  reason: string,
  action: JourneyAction | null = null,
  topic?: string,
): JourneyState {
  return { stage, status, destination, role, reason, action, ...(topic ? { topic } : {}) };
}
function uncertain(reason: string): JourneyState {
  return state('discovery', 'uncertain', 'home', 'Engineering team', reason, 'refresh');
}
function currentPlan(
  plan: Plan | null,
  interview: Interview,
  architecture: PlanningRead['architecture'],
): boolean {
  const spec = interview.specification;
  return (
    !!plan &&
    !!spec &&
    spec.status === 'Approved' &&
    plan.current &&
    plan.specificationVersion === spec.version &&
    plan.specificationSha256 === spec.sha256 &&
    architecture.readyForSourceGeneration &&
    architecture.architectureSha256 === plan.architectureSha256
  );
}
function validArchitecture(
  decisions: readonly Decision[],
  interview: Interview,
  architecture: PlanningRead['architecture'],
): boolean {
  if (!architecture.readyForSourceGeneration) return true;
  return requiredTopics.every((topic) => {
    const choice = architecture.approvedChoices.find((c) => c.topic === topic);
    return (
      !!choice &&
      decisions.some(
        (d) =>
          d.topic === topic &&
          currentDecision(d, interview.specification) &&
          d.status === 'Approved' &&
          d.revision === choice.revision &&
          d.proposalSha256 === choice.proposalSha256 &&
          d.selectedOptionId === choice.selectedOptionId,
      )
    );
  });
}
function reviewState(
  kind: 'lead' | 'qa',
  review: Review | null,
  run: Run,
  delivery: Delivery,
): JourneyState | null {
  const role = kind === 'lead' ? 'Lead Software Engineer' : 'QA Engineer';
  if (review && !currentReview(review, run, delivery)) {
    const exact =
      review.runId === run.run.id &&
      review.sourceSha256 === delivery.sourceSha256 &&
      review.lineageSha256 === delivery.lineageSha256 &&
      review.planSha256 === run.run.planSha256;
    if (exact && ['Failed', 'Interrupted', 'Cancelled'].includes(review.state))
      return state(
        'review',
        review.state === 'Failed' ? 'failed' : 'stopped',
        'quality',
        role,
        'The exact saved review ' +
          review.state.toLowerCase() +
          ': ' +
          (review.errorCode ?? 'inspect the recorded outcome') +
          '. No automatic retry.',
        'inspect-review',
      );
    if (review.state === 'Running' || review.current || exact)
      return uncertain(
        'The saved review and current source bindings disagree. Refresh before continuing.',
      );
    // A historical review is not evidence for the current source.
    review = null;
  }
  if (!review)
    return state(
      'review',
      'owner-action',
      'quality',
      role,
      'Current source is saved. Request an independent static review of this exact source and lineage.',
      kind === 'lead' ? 'start-lead-review' : 'start-qa-review',
    );
  if (review.state === 'Running')
    return state(
      'review',
      'running',
      'quality',
      role,
      'The Host reports an independent review running.',
    );
  if (review.state === 'Failed')
    return state(
      'review',
      'failed',
      'quality',
      role,
      'The saved review failed: ' +
        (review.errorCode ?? 'reason not recorded') +
        '. Inspect the saved outcome before retrying.',
      'inspect-review',
    );
  if (review.state === 'Interrupted' || review.state === 'Cancelled')
    return state(
      'review',
      'stopped',
      'quality',
      role,
      'The independent review is ' +
        review.state.toLowerCase() +
        '. Inspect the saved outcome before a new admission.',
      'inspect-review',
    );
  if (review.state !== 'Reviewed') return uncertain('Unknown independent review state.');
  return null;
}

const activeJobs = ['Queued', 'Admitted', 'Running'];
const stoppedJobs = ['Interrupted', 'Cancelled'];
const roleNames: Record<string, string> = {
  ProductOwner: 'Product Owner',
  SolutionArchitect: 'Solution Architect',
  TechnicalLead: 'Technical Lead',
  SoftwareEngineer: 'Software Engineer',
  LeadSoftwareEngineer: 'Lead Software Engineer',
  QaEngineer: 'QA Engineer',
};
// The round that was just rechecked. Its own outcome is already in the list.
function roundNumber(root: { value: { outcomes: readonly string[] } } | null): number {
  return Math.max(1, root?.value.outcomes.length ?? 0);
}

const severe = (i: IssuePage['issues'][number]) => ['Major', 'Critical'].includes(i.severity);

// What the recheck left open, counted, in words.
function openWords(open: number, total: number): string {
  if (total === 0) return 'The recheck looked at no finding.';
  if (open === 0) return 'Every finding it looked at is addressed.';
  const subject = total === 1 ? '1 finding' : open + ' of ' + total + ' findings';
  return subject + (open === 1 ? ' is' : ' are') + ' still open after it.';
}

function openAfterRecheck<T extends { gate: string; verdict: string }>(
  findings: readonly T[],
): T[] {
  return findings.filter(
    (f) => f.gate !== 'OwnerRejected' && (f.gate !== 'Passed' || f.verdict !== 'Addressed'),
  );
}

// Why the application stopped, in the owner's words rather than the rule's.
function stopWords(reason: string): string {
  if (reason === 'BudgetExhausted')
    return 'Stopped: all 8 repairs allowed by this authorization have been used.';
  if (reason === 'NoProgressAfterStrategyChange')
    return 'Stopped: a second approach did not get further than the first.';
  if (reason === 'RepairCycleUnsuccessful') return 'Stopped: a repair did not finish.';
  if (reason === 'RepairRecheckUnsuccessful') return 'Stopped: a recheck did not finish.';
  return 'Stopped: ' + reason + '.';
}

// The same step, told as part of the round it follows.
function inRound(s: JourneyState, rechecked: string): JourneyState {
  return rechecked ? { ...s, reason: rechecked + ' ' + s.reason, round: rechecked } : s;
}

function recoveryState(e: ReadyEvidence): JourneyState | null {
  const { run, delivery, details, recovery, lead, qa } = e;
  const { cycles, proposal, recheck, root, issues } = recovery;
  let rechecked = '';
  const current = cycles.filter((c) => c.current);
  if (
    current.length > 1 ||
    current.some((c) => c.runId !== run?.run.id) ||
    cycles.some((c) => activeJobs.includes(c.jobState) && !c.current)
  )
    return uncertain('Repair cycle and latest source readbacks disagree.');
  const cy = current[0];
  if (cy) {
    if (cy.runStatus !== run?.run.state)
      return uncertain('Repair and engineering run states disagree.');
    if (activeJobs.includes(cy.jobState))
      return state(
        'recovery',
        cy.jobState === 'Running' ? 'running' : 'queued',
        'quality',
        'Software Engineer',
        'The Host reports an admitted repair ' +
          cy.jobState.toLowerCase() +
          '. No new repair is authorized.',
      );
    if (cy.jobState === 'Failed' || stoppedJobs.includes(cy.jobState))
      return state(
        'recovery',
        cy.jobState === 'Failed' ? 'failed' : 'stopped',
        'quality',
        'Engineering team',
        'Saved repair ' +
          cy.jobState.toLowerCase() +
          ': ' +
          (cy.errorCode ?? root?.value.stopped ?? 'inspect recorded recovery') +
          '. No automatic retry.',
        'inspect-recovery',
      );
    if (
      cy.jobState !== 'Succeeded' ||
      cy.runStatus !== 'Generated' ||
      !sameSource(run, delivery) ||
      !delivery.currentSource ||
      cy.sourceSha256 !== delivery.sourceSha256 ||
      !delivery.lineageSha256
    )
      return uncertain('The completed repair is not bound to current source and lineage.');
    if (
      !cy.grantId &&
      (!root ||
        root.value.latestRunId !== cy.runId ||
        root.value.latestSourceSha256 !== cy.sourceSha256)
    )
      return uncertain('Ordinary recovery history does not identify this exact repair child.');
    if (!recheck || recheck.cycleId !== cy.id)
      return uncertain('Independent recheck readback is missing for this repair.');
    const r = recheck.value;
    if (!r)
      return state(
        'recovery',
        'owner-action',
        'quality',
        'Lead / QA reviewers',
        'The repair child is saved; request independent recheck of this exact child.',
        'review-recheck',
      );
    if (activeJobs.includes(r.state))
      return state(
        'recovery',
        r.state === 'Running' ? 'running' : 'queued',
        'quality',
        'Lead / QA reviewers',
        'The Host reports the independent recheck ' + r.state.toLowerCase() + '.',
      );
    if (r.state === 'Failed' || stoppedJobs.includes(r.state))
      return state(
        'recovery',
        r.state === 'Failed' ? 'failed' : 'stopped',
        'quality',
        'Engineering team',
        'Independent recheck ' +
          r.state.toLowerCase() +
          '. Inspect retained evidence and recovery; do not replay the job.',
        'inspect-recovery',
      );
    if (r.state !== 'Succeeded' || !r.findings)
      return uncertain('The recheck has no proven terminal verdict readback.');
    // What the recheck left behind, and which round produced it. The recheck closes no
    // finding, so "open" means: the recheck did not confirm it as addressed.
    // Handled means one of two things: the recheck confirmed the repair, or the owner
    // classified the finding as something other than a defect and gave a reason.
    const open = openAfterRecheck(r.findings);
    const round = roundNumber(root);
    const left = openWords(open.length, r.findings.length);
    // The rule counts new review findings until the owner answers them. As long as some have no
    // answer, a stop for lack of progress is not final, so the owner can still classify them.
    const unanswered =
      !root?.value.stopped &&
      root?.value.reason === 'NoProgressAfterStrategyChange' &&
      !!issues?.issues.some((i) => severe(i) && ownerAnswer(i) === 'none');
    if (root?.value.stopped || (root?.value.action === 'Escalate' && !unanswered))
      return state(
        'recovery',
        'stopped',
        'quality',
        'Technical Lead',
        'Round ' +
          round +
          ' ended it. ' +
          stopWords(root.value.stopped ?? root.value.reason) +
          ' ' +
          left +
          ' Nothing retries by itself.',
        'inspect-recovery',
      );
    if (open.length && !root)
      return state(
        'recovery',
        'blocked',
        'quality',
        'Technical Lead',
        'Round ' + round + ' has been rechecked. ' + left + ' Look at the saved repair evidence.',
        'inspect-recovery',
      );
    // The next round needs findings about the repaired source. After a round without progress the
    // application starts that Lead review itself; otherwise the owner starts it. Its running, failed
    // or missing state is the step. Once it is there, the findings are classified as in round 1.
    if (root) {
      rechecked =
        'Round ' +
        round +
        (root.value.action === 'ChangeStrategy'
          ? ' did not make progress. '
          : ' has been rechecked. ') +
        left;
      const next = run && !proposal?.current ? reviewState('lead', lead, run, delivery) : null;
      if (next) return inRound(next, rechecked);
    }
  }
  const lineage = details.repair;
  if (lineage && lineage.state !== 'StaticConcernsAddressed')
    return state(
      'recovery',
      'blocked',
      'quality',
      'Technical Lead',
      'Saved repair lineage: ' +
        lineage.state +
        (lineage.reason ? ' · ' + lineage.reason : '') +
        '. Inspect current authority and remaining concerns.',
      'inspect-recovery',
    );
  if (proposal?.current) {
    const review =
      proposal.origin === 'LeadSoftwareEngineer'
        ? lead
        : proposal.origin === 'QaEngineer'
          ? qa
          : null;
    if (
      !run ||
      !currentReview(review, run, delivery) ||
      review?.id !== proposal.reviewId ||
      proposal.runId !== run.run.id ||
      proposal.sourceSha256 !== delivery.sourceSha256 ||
      proposal.lineageSha256 !== delivery.lineageSha256 ||
      proposal.planSha256 !== run.run.planSha256
    )
      return uncertain('Current repair proposal and reviewed source bindings disagree.');
    if (proposal.decisions.length < proposal.findings.length)
      return inRound(
        state(
          'recovery',
          'owner-action',
          'quality',
          'Technical Lead',
          'The current repair proposal still needs finding classifications. Review the grounded findings.',
          'review-triage',
        ),
        rechecked,
      );
    if (proposal.candidatePaths.length)
      return inRound(
        state(
          'recovery',
          'owner-action',
          'quality',
          'Software Engineer',
          'Classified defect paths are available. Review and explicitly authorize a bounded repair if appropriate.',
          'review-repair',
        ),
        rechecked,
      );
    if (
      proposal.decisions.some((d) =>
        ['SpecificationAmbiguity', 'PlanChangeRequired', 'NeedsVerification'].includes(
          d.classification,
        ),
      )
    )
      return state(
        'recovery',
        'blocked',
        'quality',
        'Technical Lead',
        'You answered every finding, but some with "Not sure", or with a problem in the specification or the plan. A repair does not settle those. A new review can look again.',
        'inspect-recovery',
      );
  }
  if (
    issues &&
    (!run ||
      !delivery.currentSource ||
      !issues.currentSource ||
      issues.runId !== run.run.id ||
      issues.sourceSha256 !== delivery.sourceSha256 ||
      issues.planSha256 !== run.run.planSha256)
  )
    return uncertain('Engineering issues do not match current source evidence.');
  return null;
}

export function deriveJourney(projectId: string, evidence: JourneyEvidence): JourneyState {
  if (evidence.projectId !== projectId)
    return uncertain('Saved state belongs to a different project.');
  if (evidence.kind === 'loading')
    return state(
      'discovery',
      'waiting',
      'home',
      'Engineering team',
      'Reading saved project state.',
    );
  if (evidence.kind === 'read-error')
    return uncertain('Saved state could not be read. Refresh before continuing.');
  if (evidence.kind === 'mutation-pending')
    return state(
      'discovery',
      'waiting',
      'home',
      'Engineering team',
      'A local Host request is pending. Wait for its saved outcome; no automatic retry.',
    );
  if (evidence.kind === 'mutation-uncertain')
    return uncertain(
      'The previous operation outcome is unconfirmed. Reconcile the exact saved operation; do not retry it.',
    );
  // Explicit guard keeps the union narrow and fails closed for unexpected callers.
  if (evidence.kind !== 'ready') return uncertain('Unknown readback state.');
  const { interview, decisions, planning, run, delivery, details, lead, qa } = evidence;
  const spec = interview.specification,
    plan = planning.plan,
    architecture = planning.architecture;
  if (
    interview.projectId !== projectId ||
    delivery.projectId !== projectId ||
    decisions.some((d) => d.projectId !== projectId) ||
    (plan && plan.projectId !== projectId) ||
    (run && run.run.projectId !== projectId) ||
    (lead && lead.projectId !== projectId) ||
    (qa && qa.projectId !== projectId)
  )
    return uncertain('Project identities in saved records do not agree.');
  if (
    !validArchitecture(decisions, interview, architecture) ||
    (plan?.current && !currentPlan(plan, interview, architecture))
  )
    return uncertain('Saved specification, architecture or plan bindings do not agree.');
  if ((run && delivery.runId !== run.run.id) || (!run && delivery.runId !== null))
    return uncertain('Engineering and delivery readbacks do not identify the same run.');
  const approvedPlan =
    plan?.status === 'Approved' && currentPlan(plan, interview, architecture) ? plan : null;
  const expected = run?.run ?? approvedPlan;
  if (
    delivery.planSha256 !== (expected?.planSha256 ?? null) ||
    delivery.specificationSha256 !== (expected?.specificationSha256 ?? null) ||
    delivery.architectureSha256 !== (expected?.architectureSha256 ?? null)
  )
    return uncertain('Saved delivery planning bindings do not agree with the current readback.');
  const repairNext = recoveryState(evidence);
  // Active ordinary/repair source or review work wins over pending decisions.
  if (
    repairNext &&
    ['uncertain', 'queued', 'running', 'stopped', 'failed'].includes(repairNext.status)
  )
    return repairNext;
  if (run?.run.state === 'Running') {
    if (!boundRun(run, plan))
      return uncertain('Active engineering run does not match the current approved plan.');
    return state(
      'implementation',
      'running',
      'engineering',
      'Software Engineer',
      'The Host reports source-only work running.',
    );
  }
  if (lead?.state === 'Running' || qa?.state === 'Running') {
    if (!run || !boundRun(run, plan) || !sameSource(run, delivery) || !delivery.currentSource)
      return uncertain('Active review is not bound to the current saved source.');
    if (lead?.state === 'Running' && qa?.state === 'Running')
      return uncertain('Multiple independent reviews are reported running. Inspect saved state.');
    return lead?.state === 'Running'
      ? reviewState('lead', lead, run, delivery)!
      : reviewState('qa', qa, run, delivery)!;
  }
  if (evidence.activeRoles.length) {
    const roles = evidence.activeRoles.map((r) => roleNames[r] ?? 'Unknown role');
    return state(
      'discovery',
      'running',
      'home',
      roles.join(' / '),
      'The saved inference ledger reports active local model work. Await the next saved outcome.',
    );
  }
  if (repairNext) return repairNext;
  if (
    details.behavioral?.current &&
    ['Queued', 'Admitted', 'Running'].includes(details.behavioral.jobState)
  )
    return state(
      'review',
      'running',
      'quality',
      'Engineering team',
      'The Host reports a behavioral advisory job in progress.',
    );
  if (!spec || spec.status === 'Superseded') {
    const answers = interview.messages.filter((m) => m.role === 'owner').length;
    if (!interview.messages.length)
      return state(
        'discovery',
        'ready',
        'conversation',
        'Product Owner',
        'Begin product discovery with the configured local model.',
        'begin-discovery',
      );
    if (interview.readyForSpecification && answers > 0)
      return state(
        'requirements',
        'ready',
        'conversation',
        'Product Owner',
        'The saved interview reports readiness to draft requirements.',
        'draft-specification',
      );
    if (answers < 13)
      return state(
        'discovery',
        'owner-action',
        'conversation',
        'Product Owner',
        'The saved conversation needs your answer.',
        'answer-question',
      );
    return state(
      'discovery',
      'blocked',
      'conversation',
      'Product Owner',
      'No eligible interview turn or specification draft is established. Inspect the saved conversation.',
      'refresh',
    );
  }
  if (spec.status === 'Draft')
    return state(
      'requirements',
      'owner-action',
      'conversation',
      'Product Owner',
      'Review the saved specification and approve its exact version if it is correct.',
      'approve-specification',
    );
  if (!architecture.readyForSourceGeneration) {
    const topic = requiredTopics.find(
      (t) =>
        !decisions.some(
          (d) => d.topic === t && currentDecision(d, spec) && d.status === 'Approved',
        ),
    );
    if (!topic)
      return state(
        'architecture',
        'blocked',
        'planning',
        'Solution Architect',
        'The Host reports architecture blockers: ' +
          architecture.blockingTopics.join(', ') +
          '. Inspect saved decisions.',
        'refresh',
      );
    const decision = decisions.find(
      (d) => d.topic === topic && currentDecision(d, spec) && d.status === 'Proposed',
    );
    return decision
      ? state(
          'architecture',
          'owner-action',
          'planning',
          'Solution Architect',
          'Review the current recommendation and material tradeoffs.',
          'review-architecture',
          topic,
        )
      : state(
          'architecture',
          'ready',
          'planning',
          'Solution Architect',
          'A current approved decision is missing for ' + topic + '. Request a recommendation.',
          'request-architecture',
          topic,
        );
  }
  if (!plan || !plan.current)
    return state(
      'plan',
      'ready',
      'planning',
      'Technical Lead',
      'Generate a plan bound to the current approved requirements and architecture.',
      'generate-plan',
    );
  if (plan.status === 'Proposed')
    return state(
      'plan',
      'owner-action',
      'planning',
      'Technical Lead',
      'Review and approve the exact implementation plan.',
      'approve-plan',
    );
  if (plan.status !== 'Approved')
    return state(
      'plan',
      'blocked',
      'planning',
      'Technical Lead',
      'No current approved plan is available.',
      'refresh',
    );
  if (!run)
    return state(
      'implementation',
      'owner-action',
      'engineering',
      'Software Engineer',
      'The approved plan is ready for explicit source-only admission.',
      'start-source',
    );
  if (!boundRun(run, plan))
    return state(
      'implementation',
      'blocked',
      'engineering',
      'Technical Lead',
      'The retained engineering run belongs to a different plan. Inspect it before any new admission.',
      'inspect-run',
    );
  if (run.run.state === 'Interrupted' || run.run.state === 'Failed') {
    const status = run.run.state === 'Failed' ? 'failed' : 'stopped';
    const reason =
      'Source work is ' +
      run.run.state.toLowerCase() +
      (run.run.errorCode ? ': ' + run.run.errorCode : '') +
      '.';
    if (/repair/i.test(run.run.phase))
      return state(
        'recovery',
        status,
        'quality',
        'Engineering team',
        reason + ' Inspect exact repair recovery.',
        'inspect-recovery',
      );
    return state(
      'implementation',
      status,
      'engineering',
      'Software Engineer',
      reason +
        (resumable(run, plan)
          ? ' The saved prefix is eligible for explicit resume.'
          : ' No eligible resume is established; inspect the saved outcome.'),
      resumable(run, plan) ? 'resume-source' : 'inspect-run',
    );
  }
  if (run.run.state !== 'Generated') return uncertain('Unknown engineering run state.');
  if (
    !sameSource(run, delivery) ||
    !delivery.currentSource ||
    !delivery.implementationComplete ||
    !delivery.sourceSha256 ||
    !delivery.lineageSha256
  )
    return state(
      'review',
      'blocked',
      'quality',
      'Lead Software Engineer',
      'Current complete source and exact lineage are not established. Refresh saved evidence.',
      'refresh',
    );
  if (evidence.collaboration) {
    const c = evidence.collaboration;
    // Once both reviews of this source are finished, the owner's own next step is known. A question
    // to the Technical Lead is optional then, so an open session does not take its place.
    const reviewed = [lead, qa].every(
      (r) => r?.state === 'Reviewed' && currentReview(r, run, delivery),
    );
    if (
      c.current &&
      (!policyCurrent(evidence.policy, plan) ||
        c.binding.runId !== run.run.id ||
        c.binding.sourceSha256 !== delivery.sourceSha256 ||
        c.binding.lineageSha256 !== delivery.lineageSha256 ||
        c.binding.policySha256 !== evidence.policy?.policySha256 ||
        c.binding.policyRevision !== evidence.policy?.revision)
    )
      return uncertain('Current collaboration does not match the approved policy and source.');
    if (!reviewed && c.current && c.state === 'AwaitingDecision')
      return state(
        'review',
        'owner-action',
        'engineering',
        'Technical Lead',
        'An explicitly admitted collaboration session awaits a decision; no dispatch is implied.',
        'inspect-collaboration',
      );
    if (!reviewed && c.state === 'Interrupted' && c.binding.runId === run.run.id)
      return state(
        'review',
        'stopped',
        'engineering',
        'Technical Lead',
        'The retained collaboration session was interrupted. Inspect its exact binding before considering resume.',
        'inspect-collaboration',
      );
  }
  const leadNext = reviewState('lead', lead, run, delivery);
  if (leadNext) return leadNext;
  const qaNext = reviewState('qa', qa, run, delivery);
  if (qaNext) return qaNext;
  if (
    details.reviews.length !== 2 ||
    details.reviews.some((r) => !r.current || r.state !== 'Reviewed') ||
    ![lead, qa].every(
      (r) =>
        r &&
        details.reviews.some(
          (d) =>
            d.reviewId === r.id &&
            d.bindingSha256 === r.bindingSha256 &&
            d.runId === r.runId &&
            d.sourceSha256 === r.sourceSha256 &&
            d.lineageSha256 === r.lineageSha256,
        ),
    )
  )
    return uncertain('Independent review and delivery evidence do not agree.');
  const issues = evidence.recovery.issues;
  if (!issues) return uncertain('Current engineering issue history has not been read.');
  // The Host keeps listing a severe finding the owner rejected, and keeps its delivery gates. For
  // the review cycle it is answered: there is nothing left to classify or to repair.
  const concerns = issues.issues.filter(severe),
    rejected = concerns.filter((i) => ownerAnswer(i) === 'rejected').length,
    allRejected = concerns.length > 0 && rejected === concerns.length;
  const blockers = delivery.blockers.filter(
    (b) => !allRejected || !['INDEPENDENT_REVIEW_CONCERNS', 'UNRESOLVED_STATIC_ISSUES'].includes(b),
  );
  if (
    concerns.length > rejected &&
    concerns.every((i) => ['rejected', 'needs-decision'].includes(ownerAnswer(i)))
  )
    return state(
      'recovery',
      'blocked',
      'quality',
      'Technical Lead',
      'You answered every finding, but some with "Not sure", or with a problem in the specification or the plan. A repair does not settle those. A new review can look again.',
      'inspect-recovery',
    );
  if (
    blockers.some((b) => ['INDEPENDENT_REVIEW_CONCERNS', 'UNRESOLVED_STATIC_ISSUES'].includes(b)) ||
    concerns.length > rejected
  )
    return state(
      'recovery',
      'blocked',
      'quality',
      'Technical Lead',
      'Current static reviews or retained issues contain blocking concerns. Review findings and prepare a grounded repair proposal if appropriate.',
      'prepare-finding-proposal',
    );
  // A new review that no longer mentions a finding does not prove that the repair fixed it.
  const left = openAfterRecheck(
    (evidence.recovery.root && evidence.recovery.recheck?.value?.findings) || [],
  );
  if (left.length)
    return state(
      'recovery',
      'blocked',
      'quality',
      'Technical Lead',
      'The new reviews leave nothing to repair, but the last recheck did not confirm ' +
        (left.length === 1 ? '1 finding' : left.length + ' findings') +
        ' as fixed. Look at the recheck, then request another review if you want one.',
      'inspect-recovery',
    );
  // Only source-only generation and static review completion are described here.
  // Host blockers remain visible; qualified verification and acceptance are not granted.
  const remaining = blockers.filter(
    (b) => !['QUALIFIED_VERIFICATION_REQUIRED', 'PRODUCT_ACCEPTANCE_REQUIRED'].includes(b),
  );
  if (remaining.length || details.preparation?.cleanupPending)
    return state(
      'delivery',
      'blocked',
      'quality',
      'Engineering team',
      'Source and static reviews saved; remaining Host gates: ' +
        (remaining.join(', ') || 'native cleanup pending') +
        '. Inspect delivery evidence.',
      'inspect-delivery',
    );
  return state(
    'delivery',
    'source-only-complete',
    'quality',
    'Engineering team',
    'Current source and independent static reviews are saved. Inspect or export unverified source. Qualified runtime verification, product acceptance and delivery permission remain unavailable.' +
      (rejected
        ? ' ' +
          rejected +
          (rejected === 1 ? ' finding you rejected stays' : ' findings you rejected stay') +
          ' listed in the evidence.'
        : ''),
    'inspect-delivery',
  );
}
