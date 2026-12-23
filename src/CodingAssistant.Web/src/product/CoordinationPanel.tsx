import { useState } from 'react';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import { StepCard, type Option } from './NextStep';
import { refusal } from './reviewFlowModel';
import type { ProductClient } from './client';
import type { JourneyState } from './journeyModel';
import {
  activeGrant,
  coordinationDecision,
  labels,
  roles,
  matchingSourcePreview,
  sameGrant,
  type CoordinationStatus,
  type Grant,
  type Phase,
  type SourcePreview,
} from './coordinationGrantModel';

const readCoordination = (c: ProductClient, p: string, s: AbortSignal) =>
  c.coordinationStatus(p, s);
export function useCoordination() {
  return useProjectQuery('coordination-authority', readCoordination);
}
type Query = ReturnType<typeof useCoordination>;
const liveJobs = ['Queued', 'Admitted', 'Running'];
const pending = (g: Grant) => g.operations.find((o) => liveJobs.includes(o.jobState ?? ''));
export const coordinationPending = (g: Grant | null) =>
  !!g && g.state === 'Approved' && !!pending(g);
const terminalReasons: Record<string, string> = {
  OwnerStopped: 'You stopped the team. Everything that was saved is kept.',
  Expired: 'The time you allowed is over. The team does nothing more by itself.',
  HostRestart: 'The app was restarted. No work is repeated.',
  ScopeChanged: 'The requirements, the plan or the code changed, so the approval no longer counts.',
  ModelChanged: 'A local model that you approved changed or is not available.',
  ConflictingOperation: 'Other work was running at the same time, so the team stopped.',
  FailedPredecessor: 'An earlier step did not succeed, so the team stopped.',
  UncertainOutcome:
    'It is not certain how the last step ended. Look at the results before you start new work.',
  BudgetExhausted: 'The team did everything that you allowed.',
  NeedsOwnerAuthority: 'The next step needs your own approval.',
};
const automaticPlanning = ['draft-specification', 'request-architecture', 'generate-plan'];
export function coordinationJourney(
  state: JourneyState,
  status: CoordinationStatus | null,
  fresh: boolean,
): JourneyState {
  if (!fresh)
    return {
      ...state,
      status: 'uncertain',
      reason: 'It is not yet known whether the team may go on by itself.',
      action: 'refresh',
    };
  const grant = activeGrant(status);
  if (!grant) return state;
  // Focus the explicit authority decision without changing admission policy.
  if (grant.state === 'Proposed')
    return {
      ...state,
      status: 'owner-action',
      role: 'Human owner',
      reason: 'You asked what the team could do by itself. Allow it or decline it under Team.',
      action: null,
    };
  if (grant.state !== 'Approved') return state;
  const op = pending(grant);
  if (op)
    return {
      stage:
        grant.phase === 'Planning'
          ? state.stage
          : op.operation === 'AdmitInitialSource'
            ? 'implementation'
            : 'review',
      status: op.jobState === 'Running' ? 'running' : 'queued',
      destination: grant.phase === 'Planning' ? state.destination : 'floor',
      role: roles[op.operation],
      reason: 'The team goes on by itself: ' + labels[op.operation] + ' · ' + op.jobState + '.',
      action: null,
    };
  if (grant.phase === 'SourceAndReview')
    return {
      stage: grant.operations.length ? 'review' : 'implementation',
      status: grant.operations.length ? 'waiting' : 'owner-action',
      destination: grant.operations.length ? 'floor' : 'engineering',
      role: 'Engineering team',
      reason: grant.operations.length
        ? 'The team goes on by itself and waits for the next result.'
        : 'The team may go on by itself. Writing the code still needs your approval, under Team.',
      action: null,
    };
  if (state.action && automaticPlanning.includes(state.action))
    return {
      ...state,
      status: 'waiting',
      reason: 'The team goes on by itself and does this step.',
      action: null,
    };
  return state;
}

function GrantDetails({ grant }: { grant: Grant }) {
  return (
    <details className="ef-grant-details">
      <summary>Show the exact fingerprints, models and results</summary>
      <dl className="ef-grant-bindings">
        <dt>Grant</dt>
        <dd className="digest">
          {grant.grantId} · revision {grant.revision}
        </dd>
        <dt>Grant digest</dt>
        <dd className="digest">{grant.bindingSha256}</dd>
        <dt>Project revision / interview sequence</dt>
        <dd>
          {grant.baseline.projectRevision} / {grant.baseline.interviewSequence}
        </dd>
        <dt>Objective</dt>
        <dd className="digest">{grant.baseline.objectiveSha256}</dd>
        {grant.baseline.specification && (
          <>
            <dt>Specification</dt>
            <dd className="digest">
              v{grant.baseline.specification.revision} · {grant.baseline.specification.sha256}
            </dd>
          </>
        )}
        {grant.baseline.architectureSha256 && (
          <>
            <dt>Architecture</dt>
            <dd className="digest">{grant.baseline.architectureSha256}</dd>
          </>
        )}
        {grant.baseline.plan && (
          <>
            <dt>Plan</dt>
            <dd className="digest">
              r{grant.baseline.plan.revision} · {grant.baseline.plan.sha256}
            </dd>
          </>
        )}
        {grant.baseline.runId && (
          <>
            <dt>Baseline run</dt>
            <dd className="digest">{grant.baseline.runId}</dd>
          </>
        )}
        {grant.models.map((m) => (
          <div key={m.role}>
            <dt>
              {m.role} · {m.name}
            </dt>
            <dd className="digest">{m.digest}</dd>
          </div>
        ))}
      </dl>
      <div className="ef-coordination-ops">
        {grant.allowedOperations.map((name) => {
          const o = grant.operations.find((row) => row.operation === name);
          return (
            <article key={name}>
              <strong>{labels[name]}</strong>
              <small>
                {o
                  ? o.state + ' · Job ' + (o.jobState ?? 'missing')
                  : 'Unused budget; conditional on prerequisites'}
              </small>
              {o && (
                <>
                  <small className="digest">
                    Intent {o.id} · Job {o.jobId}
                  </small>
                  <small>
                    {o.durableSuccessPair ? 'Durable success pair' : 'No durable success pair'} ·{' '}
                    {o.receiptPresent ? 'Receipt present' : 'No terminal receipt recorded'}
                  </small>
                  {o.resultSha256 && <small className="digest">{o.resultSha256}</small>}
                  {o.stopReason && <small>{o.stopReason}</small>}
                </>
              )}
            </article>
          );
        })}
      </div>
      <p className="muted">
        A saved result is a record, not proof that the work is good. This approval never runs code,
        repairs code or repeats work.
      </p>
    </details>
  );
}

export function CoordinationPanel({
  query,
  sourceEligible,
  planningEligible,
  onBusy,
  onFloor,
}: {
  query: Query;
  sourceEligible: boolean;
  planningEligible: boolean;
  onBusy: (busy: boolean) => void;
  onFloor: () => void;
}) {
  const action = useOwnerAction(onBusy, query.reload);
  const [duration, setDuration] = useState(60),
    [source, setSource] = useState<SourcePreview | null>(null);
  const current = activeGrant(query.value);
  const latest =
    current ??
    (sourceEligible
      ? (query.value?.source ?? query.value?.planning)
      : (query.value?.planning ?? query.value?.source)) ??
    null;
  const fresh = !query.loading && !query.error && !!query.value;
  const disabled = !fresh || action.busy || action.uncertain;
  const grantRead = (g: Grant, s: AbortSignal) =>
    action.client.coordinationReconcile(action.projectId, g.phase, g.grantId, s);
  const statusRead = (s: AbortSignal) => action.client.coordinationStatus(action.projectId, s);
  const preview = async (phase: Phase) => {
    let captured: Grant | null = null;
    setSource(null);
    await action.run(
      async (s) => {
        captured = await action.client.coordinationPreview(
          action.projectId,
          { phase, durationMinutes: duration },
          s,
        );
      },
      statusRead,
      (saved) => {
        const g = phase === 'Planning' ? saved.planning : saved.source;
        return !!g && !!captured && sameGrant(g, captured) && g.state === 'Proposed';
      },
    );
  };
  const approve = (g: Grant) =>
    action.run(
      (s) =>
        action.client.coordinationApprove(action.projectId, coordinationDecision(g, 'APPROVE'), s),
      (s) => grantRead(g, s),
      (saved) => sameGrant(saved, g) && saved.state !== 'Proposed' && saved.state !== 'Revoked',
    );
  const revoke = async (g: Grant) => {
    if (
      await action.run(
        (s) =>
          action.client.coordinationRevoke(action.projectId, coordinationDecision(g, 'REVOKE'), s),
        (s) => grantRead(g, s),
        (saved) => sameGrant(saved, g) && saved.state === 'Revoked',
      )
    ) {
      setSource(null);
    }
  };
  const previewSource = async (g: Grant) => {
    let candidate: SourcePreview | null = null;
    const ok = await action.run(
      async (s) => {
        candidate = await action.client.coordinationSourcePreview(
          action.projectId,
          { grantId: g.grantId, revision: g.revision, bindingSha256: g.bindingSha256 },
          s,
        );
      },
      (s) => grantRead(g, s),
      (saved) => sameGrant(g, saved) && matchingSourcePreview(saved, candidate),
    );
    if (ok) setSource(candidate);
  };
  const confirmSource = async (g: Grant, p: SourcePreview) => {
    if (!matchingSourcePreview(g, p)) return;
    let jobId: string | null = null;
    const ok = await action.run(
      async (s) => {
        const result = await action.client.coordinationSourceConfirm(
          action.projectId,
          {
            grantId: g.grantId,
            revision: g.revision,
            grantSha256: g.bindingSha256,
            planRevision: p.planRevision,
            planSha256: p.planSha256,
            confirmation: p.confirmation,
          },
          s,
        );
        jobId = result.jobId;
      },
      (s) => grantRead(g, s),
      (saved) =>
        sameGrant(saved, g) &&
        saved.operations.some((o) => o.operation === 'AdmitInitialSource' && o.jobId === jobId),
    );
    setSource(null);
    if (ok) onFloor();
  };
  const pendingOp = current ? pending(current) : undefined;
  const sourceConfirmation =
    current?.state === 'Approved' &&
    current.phase === 'SourceAndReview' &&
    current.operations.length === 0;
  const exactPreview = current && matchingSourcePreview(current, source) ? source : null;
  const running = current?.state === 'Approved';
  const planning = current ? current.phase === 'Planning' : !sourceEligible;
  const eligible = sourceEligible || planningEligible;
  const stop: Option = {
    label: running ? 'Stop the team' : 'Do not allow it',
    note: running
      ? 'Cancels work that is still running. Everything that was saved stays.'
      : 'You keep starting every step yourself.',
    disabled,
    run: () => {
      if (current) void revoke(current);
    },
  };
  const outcome =
    latest &&
    (latest.state === 'Completed'
      ? latest.phase === 'SourceAndReview'
        ? latest.operations.some((o) => o.operation.startsWith('Prepare') && o.durableSuccessPair)
          ? 'The team finished. Repair proposals are ready for your decision under Quality & Delivery.'
          : 'The team finished writing and reviewing the code. The code has not been run or tested.'
        : 'The team finished the planning. Writing the code needs its own approval.'
      : (terminalReasons[latest.stopReason ?? ''] ?? latest.state));
  const work = planning
    ? 'write the requirements, recommend how to build it and write the plan'
    : 'write the code once, let the Lead and QA review it, and prepare repair proposals';
  const card = !fresh
    ? { title: 'Reading what the team may do', body: 'One moment.' }
    : !current
      ? eligible
        ? {
            title: 'You start every step yourself',
            body: `That is fine, and you can leave it like this. If you want, the team can go on by itself for a while and ${work}. ${
              planning
                ? 'You still answer the questions and approve the requirements, the choices and the plan.'
                : 'You still approve the start, and every repair.'
            }`,
          }
        : {
            title: 'You start every step yourself',
            body: 'There is nothing at this point that the team could do by itself.',
          }
      : current.state === 'Proposed'
        ? {
            title: 'Let the team go on by itself?',
            body: `Until ${new Date(current.expiresUtc).toLocaleString()} the team may do each of these at most once:`,
          }
        : pendingOp
          ? {
              title: `The ${roles[pendingOp.operation]} is working`,
              body: `${labels[pendingOp.operation]} · ${pendingOp.jobState}. You do not have to do anything now.`,
            }
          : sourceConfirmation
            ? {
                title: 'Let the team write the code?',
                body: 'You allowed the team to go on by itself. Writing the code still needs your approval.',
              }
            : {
                title: 'The team goes on by itself',
                body: `No work is running at this moment. The team goes on when the next step is ready, or waits for your decision. This ends ${new Date(current.expiresUtc).toLocaleString()}.`,
              };
  return (
    <section
      className="quality ef-coordination"
      aria-label="Engineering coordination"
      id="journey-coordination"
      tabIndex={-1}
    >
      {query.error && (
        <p role="alert" className="error">
          What the team may do could not be read. Nothing can be started until it is.{' '}
          <button onClick={query.reload}>Refresh</button>
        </p>
      )}
      {action.error && (
        <p role="alert" className="error">
          {refusal(action.error)}
        </p>
      )}
      {action.uncertain && (
        <p role="status">
          It is not certain what happened to your last click. Check it on the Overview first.
        </p>
      )}
      <StepCard
        eyebrow={current ? 'Your approval' : 'Optional'}
        title={card.title}
        body={card.body}
        options={current ? [stop] : []}
      >
        {fresh && !current && (
          <>
            {outcome && (
              <p className="flow-advice" role="status">
                {outcome}
              </p>
            )}
            {eligible && (
              <div className="button-row">
                <button
                  disabled={disabled}
                  onClick={() => void preview(sourceEligible ? 'SourceAndReview' : 'Planning')}
                >
                  Show what I would allow
                </button>
                <label className="choice-row">
                  for at most
                  <select
                    aria-label="How long the team may go on"
                    value={duration}
                    disabled={disabled}
                    onChange={(e) => setDuration(Number(e.target.value))}
                  >
                    {[15, 30, 60, 120, 240, 1440].map((n) => (
                      <option value={n} key={n}>
                        {n === 1440 ? '24 hours' : n + ' minutes'}
                      </option>
                    ))}
                  </select>
                </label>
              </div>
            )}
          </>
        )}
        {current?.state === 'Proposed' && (
          <>
            <ul>
              {current.allowedOperations.map((o) => (
                <li key={o}>{labels[o]}</li>
              ))}
            </ul>
            <p>
              {planning
                ? 'You still approve the requirements, the choices and the plan yourself.'
                : 'You still approve the start of the writing, and every repair. No code is run.'}
            </p>
            <button className="primary" disabled={disabled} onClick={() => void approve(current)}>
              Allow this
            </button>
          </>
        )}
        {sourceConfirmation &&
          (!exactPreview ? (
            <button
              className="primary"
              disabled={disabled}
              onClick={() => void previewSource(current)}
            >
              Show what will be written
            </button>
          ) : (
            <>
              <p>
                The Software Engineer writes the code for the approved plan, revision{' '}
                {exactPreview.planRevision}. Then the Lead and QA review it. Nothing is run, and no
                repair is made.
              </p>
              <button
                className="primary"
                disabled={disabled}
                onClick={() => void confirmSource(current, exactPreview)}
              >
                Write the code
              </button>
              <details>
                <summary>Show exactly what this click approves</summary>
                <p className="digest">Plan: {exactPreview.planSha256}</p>
                <p className="digest">Start: {exactPreview.admissionSha256}</p>
              </details>
            </>
          ))}
        {fresh && latest && <GrantDetails grant={latest} />}
      </StepCard>
    </section>
  );
}
