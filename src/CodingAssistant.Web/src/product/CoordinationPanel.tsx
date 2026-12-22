import { useState } from 'react';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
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
  OwnerStopped: 'Owner stopped this grant. Saved evidence is retained.',
  Expired: 'The grant expired. No further work is authorized.',
  HostRestart: 'The Host restarted. No work is replayed.',
  ScopeChanged: 'The saved requirements, plan or source changed.',
  ModelChanged: 'An approved local model identity changed or became unavailable.',
  ConflictingOperation: 'A competing operation prevented safe continuation.',
  FailedPredecessor: 'An earlier operation did not succeed.',
  UncertainOutcome:
    'The exact saved outcome could not be established. Inspect the receipts before choosing new work.',
  BudgetExhausted: 'The one-use operation budget is exhausted.',
  NeedsOwnerAuthority: 'Further work requires separate owner authority.',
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
      reason: 'Coordination authority is not yet confirmed. Refresh saved state before dispatch.',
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
      reason: 'Review the exact proposed coordination authority before approval or withdrawal.',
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
      reason: 'Host coordination: ' + labels[op.operation] + ' · ' + op.jobState + '.',
      action: null,
    };
  if (grant.phase === 'SourceAndReview')
    return {
      stage: grant.operations.length ? 'review' : 'implementation',
      status: grant.operations.length ? 'waiting' : 'owner-action',
      destination: grant.operations.length ? 'floor' : 'engineering',
      role: 'Engineering team',
      reason: grant.operations.length
        ? 'Waiting for the Host to establish the next durable outcome. No manual dispatch.'
        : 'Approve the separate exact source-only admission below. No source generation has started.',
      action: null,
    };
  if (state.action && automaticPlanning.includes(state.action))
    return {
      ...state,
      status: 'waiting',
      reason:
        'Host coordination owns this proposal. Waiting for the durable outcome; no manual dispatch.',
      action: null,
    };
  return state;
}

function GrantDetails({ grant }: { grant: Grant }) {
  return (
    <details className="ef-grant-details">
      <summary>Exact authority, model pins and saved receipts</summary>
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
        Receipt presence is readback, not independent verification. No replay, repair execution,
        generated-source execution, Knowledge or MCP authority is conferred.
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
  const [stop, setStop] = useState<string | null>(null);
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
    setStop(null);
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
      setStop(null);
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
  return (
    <section
      className="ef-coordination"
      aria-label="Engineering coordination"
      id="journey-coordination"
      tabIndex={-1}
    >
      <div className="ef-head">
        <h3>Team coordination</h3>
        <span className="muted">
          {fresh ? (current?.state ?? 'No active grant') : 'Reading saved authority'}
        </span>
      </div>
      {query.error && (
        <p role="alert" className="error">
          Authority readback unavailable. Refresh before dispatch.{' '}
          <button onClick={query.reload}>Refresh</button>
        </p>
      )}
      {action.error && (
        <p role="alert" className="error">
          {action.error}
        </p>
      )}
      {action.uncertain && (
        <p role="status">
          Use Reconcile saved operation above before any new decision. No automatic retry.
        </p>
      )}
      {fresh && !current && (
        <>
          <p className="muted">
            Optional bounded automation. Existing projects remain manual until an exact grant is
            approved.
          </p>
          {latest && (
            <>
              <p role="status">
                {latest.state === 'Completed'
                  ? latest.phase === 'SourceAndReview'
                    ? latest.operations.some(
                        (o) => o.operation.startsWith('Prepare') && o.durableSuccessPair,
                      )
                      ? 'Repair proposals prepared. Review findings and authorize any repair separately.'
                      : 'Source preparation completed; independent testing remains required.'
                    : 'Planning coordination completed. Source approval is separate.'
                  : (terminalReasons[latest.stopReason ?? ''] ?? latest.state)}
              </p>
              <GrantDetails grant={latest} />
            </>
          )}
          {(sourceEligible || planningEligible) && (
            <details>
              <summary>
                {sourceEligible
                  ? 'Coordinate source and independent reviews'
                  : 'Coordinate planning proposals'}
              </summary>
              <p>
                {sourceEligible
                  ? 'One confirmed source-only run, independent Lead and QA reviews, and grounded repair proposals.'
                  : 'Prepare missing requirements, architecture recommendations and plan, one at a time. Your answers and exact approvals remain required.'}
              </p>
              <label>
                Grant lifetime
                <select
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
              <button
                disabled={disabled}
                onClick={() => void preview(sourceEligible ? 'SourceAndReview' : 'Planning')}
              >
                Preview {sourceEligible ? 'source and review' : 'planning'} authority
              </button>
            </details>
          )}
        </>
      )}
      {current && (
        <>
          <p>
            {current.phase === 'Planning'
              ? 'Planning proposals only'
              : 'Source and independent static reviews only'}{' '}
            · Expires {new Date(current.expiresUtc).toLocaleString()}
          </p>
          {current.state === 'Proposed' && (
            <>
              <p>
                Review the exact scope before approval.{' '}
                {current.phase === 'Planning'
                  ? 'Requirements, architecture choices and plan still need your approval.'
                  : 'Source generation will still need its own exact confirmation.'}
              </p>
              <ul className="ef-grant-budget">
                {current.allowedOperations.map((o) => (
                  <li key={o}>{labels[o]} · at most once</li>
                ))}
              </ul>
              <GrantDetails grant={current} />
              <button className="primary" disabled={disabled} onClick={() => void approve(current)}>
                Approve coordination grant
              </button>
            </>
          )}
          {current.state === 'Approved' && (
            <>
              <p role="status">
                {pendingOp
                  ? roles[pendingOp.operation] +
                    ' · ' +
                    labels[pendingOp.operation] +
                    ' · ' +
                    pendingOp.jobState
                  : sourceConfirmation
                    ? 'Waiting for separate source-only confirmation.'
                    : 'No active job in saved coordination readback; awaiting the next eligible Host transition or owner decision.'}
              </p>
              <p className="muted">
                {current.allowedOperations.length - current.operations.length} unused conditional
                operation slots. No generated source execution.
              </p>
              {sourceConfirmation &&
                (!exactPreview ? (
                  <button
                    className="primary"
                    disabled={disabled}
                    onClick={() => void previewSource(current)}
                  >
                    Review exact source admission
                  </button>
                ) : (
                  <div className="confirmation">
                    <p>
                      Generate source for approved plan r{exactPreview.planRevision}, then perform
                      independent static reviews? No build, tests or repair writes are authorized.
                    </p>
                    <p className="digest">
                      Plan {exactPreview.planSha256}
                      <br />
                      Admission {exactPreview.admissionSha256}
                    </p>
                    <button
                      className="primary"
                      disabled={disabled}
                      onClick={() => void confirmSource(current, exactPreview)}
                    >
                      Confirm source-only generation
                    </button>
                    <button disabled={action.busy} onClick={() => setSource(null)}>
                      Cancel confirmation
                    </button>
                  </div>
                ))}
              <GrantDetails grant={current} />
            </>
          )}
          {stop === current.bindingSha256 ? (
            <div className="confirmation">
              <p>
                Stop this exact grant and cancel outstanding work? Saved artifacts remain; no
                automatic replay.
              </p>
              <button className="danger" disabled={disabled} onClick={() => void revoke(current)}>
                Confirm stop coordination
              </button>
              <button disabled={action.busy} onClick={() => setStop(null)}>
                Keep grant
              </button>
            </div>
          ) : (
            <button
              className="danger"
              disabled={disabled}
              onClick={() => setStop(current.bindingSha256)}
            >
              Stop coordination
            </button>
          )}
        </>
      )}
    </section>
  );
}
