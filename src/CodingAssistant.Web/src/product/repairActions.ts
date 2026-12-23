import { requestId, type ProductClient } from './client';
import {
  delegationReview,
  messagePage,
  policyView,
  sameSource,
  type Delivery,
  type Policy,
  type Run,
} from './engineeringModel';
import type { Plan } from './planningModel';
import { currentReview, type Review, type ReviewKind } from './qualityModel';
import {
  cycle,
  proposal,
  readRecovery,
  recheck,
  recoveryRoot,
  type Cycle,
  type Proposal,
  type readRecovery as ReadRecovery,
} from './repairReadback';
import {
  choices,
  exactPolicy,
  findingKey,
  planUndecided,
  questionAllowed,
  questionOperations,
  type Pick,
} from './reviewFlowModel';
import { readPolicy } from './Engineering';
import { preview, readSession, session } from './TeamAuthorization';
import {
  decisionList,
  decisionMessage,
  decisionMessages,
  sessionEligible,
} from './coordinationModel';

// One owner click can need several requests. Each one still carries the exact saved revision and
// fingerprint of the thing it answers, and the Host checks every one of them again.

const readPlan = async (c: ProductClient, p: string, s: AbortSignal, proposalId: string) =>
  proposal(await c.engineering('V9RepairProposal', p, s, { path: { proposalId } }), p);

/** Saves the owner's answers for the findings of one review. Saved answers are never replaced. */
export async function saveDecisions(
  c: ProductClient,
  p: string,
  s: AbortSignal,
  review: Review,
  kind: ReviewKind,
  picks: Readonly<Record<string, Pick>>,
): Promise<Proposal> {
  let plan = proposal(
    await c.engineering('V9ProposeRepair', p, s, {
      body: {
        qaReviewId: kind === 'qa' ? review.id : null,
        leadReviewId: kind === 'lead' ? review.id : null,
      },
    }),
    p,
  );
  const first = plan;
  const total = review.reports.reduce((n, r) => n + r.findings.length, 0);
  if (
    !plan.current ||
    plan.reviewId !== review.id ||
    plan.runId !== review.runId ||
    plan.sourceSha256 !== review.sourceSha256 ||
    plan.findings.length !== total
  )
    throw Error('The saved finding list is not the one on screen');
  const open = plan.findings.filter(
    (f) => !first.decisions.some((d) => findingKey(d) === findingKey(f)),
  );
  // Check the whole draft before the first answer is saved.
  if (open.some((f) => !picks[findingKey(f)])) throw Error('A finding has no answer');
  for (const f of open) {
    const pick = picks[findingKey(f)];
    const classification = choices.find((x) => x.key === pick.choice)!.classification;
    const next = proposal(
      await c.engineering('V9ClassifyRepair', p, s, {
        path: { proposalId: plan.id },
        body: {
          proposalSha256: plan.proposalSha256,
          expectedRevision: plan.revision,
          path: f.path,
          index: f.index,
          classification,
          rationale: pick.reason.trim(),
        },
      }),
      p,
    );
    const saved = next.decisions.find((d) => findingKey(d) === findingKey(f));
    if (
      next.id !== plan.id ||
      next.proposalSha256 !== plan.proposalSha256 ||
      saved?.classification !== classification
    )
      throw Error('The saved answer is not the one that was given');
    plan = next;
  }
  return plan;
}

type Recovery = Awaited<ReturnType<typeof ReadRecovery>>;
/** Only a finding list for exactly the code on screen can lead to a repair. */
export function repairable(plan: Proposal | null, run: Run | null, delivery: Delivery | null) {
  return (
    !!plan &&
    !!run &&
    !!delivery &&
    sameSource(run, delivery) &&
    delivery.currentSource &&
    plan.current &&
    plan.runId === run.run.id &&
    plan.sourceSha256 === delivery.sourceSha256 &&
    plan.lineageSha256 === delivery.lineageSha256 &&
    plan.planSha256 === run.run.planSha256
  );
}
/** The first list of this repair history, when its next repair must use the other strategy. */
export function alternateRoot(
  plan: Proposal | null,
  cycles: Cycle[],
  recovery: Recovery | null,
  lead: Review | null,
  run: Run | null,
  delivery: Delivery | null,
): string | null {
  const root = recoveryRoot(cycles, run?.run.id ?? null);
  return root &&
    recovery?.action === 'ChangeStrategy' &&
    !recovery.alternateStrategyUsed &&
    !recovery.cycleInFlight &&
    !recovery.stopped &&
    plan?.origin === 'LeadSoftwareEngineer' &&
    recovery.latestRunId === plan.runId &&
    recovery.latestSourceSha256 === plan.sourceSha256 &&
    lead?.id === plan.reviewId &&
    lead.state === 'Reviewed' &&
    currentReview(lead, run, delivery)
    ? root
    : null;
}
export async function approveRepair(
  c: ProductClient,
  p: string,
  s: AbortSignal,
  shown: Proposal,
  paths: readonly string[],
  root: string | null,
) {
  // The approval is for what was on screen. Read it again, and stop if anything is different.
  const fresh = await readPlan(c, p, s, shown.id);
  if (
    !fresh.current ||
    planUndecided(fresh) ||
    fresh.proposalSha256 !== shown.proposalSha256 ||
    fresh.triageSha256 !== shown.triageSha256 ||
    fresh.revision !== shown.revision ||
    paths.length < 1 ||
    paths.length > 3 ||
    paths.some((x) => !fresh.candidatePaths.includes(x))
  )
    throw Error('The repair changed since it was shown');
  if (root) {
    const recovery = await readRecovery(c, p, s, root);
    if (
      recovery.action !== 'ChangeStrategy' ||
      recovery.alternateStrategyUsed ||
      recovery.cycleInFlight ||
      recovery.stopped ||
      recovery.latestRunId !== shown.runId ||
      recovery.latestSourceSha256 !== shown.sourceSha256
    )
      throw Error('The repair history changed since it was shown');
  }
  return cycle(
    await c.engineering('V9StartRepairCycle', p, s, {
      body: {
        proposalId: shown.id,
        proposalSha256: shown.proposalSha256,
        triageSha256: shown.triageSha256,
        triageRevision: shown.revision,
        paths: [...paths],
        ownerAuthorized: true,
        strategy: root ? 'Alternate' : 'Primary',
      },
    }),
    p,
  );
}
/** The repair that can be checked now: finished, and exactly the code on screen. */
export function checkable(cycles: readonly Cycle[], run: Run | null, d: Delivery | null) {
  const current = cycles.filter((x) => x.current);
  const cy = current.length === 1 ? current[0] : null;
  return cy &&
    cy.jobState === 'Succeeded' &&
    cy.runStatus === 'Generated' &&
    sameSource(run, d) &&
    d?.currentSource &&
    run?.run.id === cy.runId &&
    d.sourceSha256 === cy.sourceSha256 &&
    d.lineageSha256
    ? cy
    : null;
}
export const approveCheck = async (c: ProductClient, p: string, s: AbortSignal, cycleId: string) =>
  recheck(
    await c.engineering('V9StartRecheck', p, s, {
      path: { cycleId },
      body: { ownerAuthorized: true },
    }),
    cycleId,
  );

/** The saved assignment a question is about: the last finished task of this run. */
export async function readQuestionTask(
  c: ProductClient,
  p: string,
  s: AbortSignal,
  run: Run,
): Promise<number | null> {
  const raw = await c.engineering('V9EngineeringMessages', p, s, { query: { after: 0 } });
  return (
    messagePage(raw, p, false)
      .filter(
        (m) =>
          m.kind === 'TaskAssignment' &&
          m.fromAgent === 'TechnicalLead' &&
          m.toAgent === 'SoftwareEngineer' &&
          m.runId === run.run.id &&
          m.planSha256 === run.run.planSha256 &&
          run.tasks.some((t) => t.id === m.workItemId && t.state === 'Completed'),
      )
      .at(-1)?.sequence ?? null
  );
}
/** One owner click: propose exactly these operations, and approve that exact proposal. */
export async function allowOperations(
  c: ProductClient,
  p: string,
  s: AbortSignal,
  plan: Plan,
  operations: readonly string[],
): Promise<Policy> {
  let policy = await readPolicy(c, p, s);
  if (policy?.status === 'Approved' && exactPolicy(policy, plan, operations)) return policy;
  if (policy?.status !== 'Proposed' || !exactPolicy(policy, plan, operations))
    policy = policyView(
      await c.engineering('V9ProposeDelegation', p, s, {
        body: {
          expectedRevision: policy?.revision ?? 0,
          planSha256: plan.planSha256,
          operations: [...operations],
        },
      }),
      p,
    );
  // Approve only exactly what the button named, never whatever happens to be saved.
  if (policy.status !== 'Proposed' || !exactPolicy(policy, plan, operations))
    throw Error('The saved permission is not the one on screen');
  const approved = policyView(
    await c.engineering('V9ApproveDelegation', p, s, { body: delegationReview(policy, 'APPROVE') }),
    p,
  );
  if (
    approved.policySha256 !== policy.policySha256 ||
    approved.revision !== policy.revision ||
    approved.status !== 'Approved' ||
    !exactPolicy(approved, plan, operations)
  )
    throw Error('The permission was not confirmed');
  return approved;
}
async function allowQuestion(c: ProductClient, p: string, s: AbortSignal, plan: Plan) {
  const policy = await readPolicy(c, p, s);
  return questionAllowed(policy, plan)
    ? policy!
    : allowOperations(c, p, s, plan, questionOperations);
}
/** Ends one saved session. The Host keeps everything that was said in it. */
export async function closeSession(
  c: ProductClient,
  p: string,
  s: AbortSignal,
  shown: NonNullable<Awaited<ReturnType<typeof readSession>>>,
) {
  const closed = session(
    await c.engineering('V9CancelCollaboration', p, s, {
      path: { sessionId: shown.id },
      body: {
        expectedRevision: shown.revision,
        bindingSha256: shown.bindingSha256,
        confirmation: 'CANCEL ' + shown.bindingSha256,
      },
    }),
    p,
  );
  if (closed.id !== shown.id || closed.state !== 'Cancelled')
    throw Error('The session was not closed');
}
/** One owner click: this permission, a session for exactly this code, and one question. */
export async function askTechnicalLead(
  c: ProductClient,
  p: string,
  s: AbortSignal,
  plan: Plan,
  run: Run,
  delivery: Delivery,
) {
  if (!policyPlan(plan, run) || !sameSource(run, delivery) || !delivery.currentSource)
    throw Error('The code on screen is not the current code');
  const task = await readQuestionTask(c, p, s, run);
  if (task === null) throw Error('No finished task to ask about');
  const policy = await allowQuestion(c, p, s, plan);
  let open = await readSession(c, p, s);
  const usable = (x: NonNullable<typeof open>) =>
    x.state === 'AwaitingDecision' &&
    sessionEligible(x, run, policy) &&
    x.binding.sourceSha256 === delivery.sourceSha256 &&
    x.binding.lineageSha256 === delivery.lineageSha256;
  if (open?.state === 'AwaitingDecision' && !usable(open)) {
    // The Host allows one open session. Close one only when it is for other code or permission.
    if (open.current) throw Error('Another session is open for this project');
    await closeSession(c, p, s, open);
    open = null;
  }
  if (!open || !usable(open)) {
    const exact = preview(
      await c.engineering('V9CollaborationPreview', p, s, { query: { runId: run.run.id } }),
      p,
    );
    const b = exact.binding;
    if (
      b.runId !== run.run.id ||
      b.planSha256 !== plan.planSha256 ||
      b.sourceSha256 !== delivery.sourceSha256 ||
      b.lineageSha256 !== delivery.lineageSha256 ||
      b.policySha256 !== policy.policySha256 ||
      b.policyRevision !== policy.revision
    )
      throw Error('The session is not for the code on screen');
    open = session(
      await c.engineering('V9StartCollaboration', p, s, {
        body: {
          requestId: requestId(),
          runId: b.runId,
          bindingSha256: exact.bindingSha256,
          confirmation: 'START ' + exact.bindingSha256,
        },
      }),
      p,
    );
    if (open.bindingSha256 !== exact.bindingSha256 || !usable(open))
      throw Error('The session was not confirmed');
  }
  await c.advanced('V9StartDecision', p, s, {
    path: { sessionId: open.id },
    body: {
      requestId: requestId(),
      expectedRevision: open.revision,
      bindingSha256: open.bindingSha256,
      assignmentSequence: task,
    },
  });
}
const policyPlan = (plan: Plan, run: Run) =>
  plan.current && plan.status === 'Approved' && plan.planSha256 === run.run.planSha256;

export async function withdrawPermission(
  c: ProductClient,
  p: string,
  s: AbortSignal,
  shown: Policy,
) {
  const result = policyView(
    await c.engineering('V9RevokeDelegation', p, s, { body: delegationReview(shown, 'REVOKE') }),
    p,
  );
  if (result.policySha256 !== shown.policySha256 || result.status !== 'Revoked')
    throw Error('The permission was not withdrawn');
}
/** What the Technical Lead last answered about this run, if it was asked. */
export async function readAdvice(c: ProductClient, p: string, s: AbortSignal, runId: string) {
  const open = await readSession(c, p, s);
  if (!open || open.binding.runId !== runId) return null;
  const [decisions, messages] = await Promise.all([
    c.advanced('V9Decisions', p, s, { path: { sessionId: open.id } }),
    c.engineering('V9AgentCommunications', p, s, { query: { after: 0 } }),
  ]);
  const last = decisionList(decisions, open).at(-1);
  if (!last) return null;
  // Closing a session, as a restart does, raises its revision. The answer keeps the one it was given
  // in, and everything else it is bound to must still match.
  const answeredIn =
    open.state !== 'AwaitingDecision' && last.sessionRevision < open.revision
      ? { ...open, revision: last.sessionRevision }
      : open;
  return {
    running: ['Queued', 'Admitted', 'Running'].includes(last.jobState),
    state: last.jobState,
    errorCode: last.errorCode,
    message: decisionMessage(last, answeredIn, decisionMessages(messages, answeredIn)) ?? null,
  };
}
