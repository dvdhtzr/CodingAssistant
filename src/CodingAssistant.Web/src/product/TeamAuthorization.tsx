import { useState } from 'react';
import { type ProductClient, requestId } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import { record, text, type Plan } from './planningModel';
import {
  id,
  digest,
  flag,
  nullable,
  rows,
  date,
  noExecution,
  operations,
  operationLabel,
  policyView,
  policyCurrent,
  delegationReview,
  boundRun,
  type Run,
} from './engineeringModel';
import { safeInteger } from './model';
import { OperationalGraph, TeamAuthorizationReadback } from './AdvancedTeam';
import { DelegatedWork } from './DelegatedWork';
import { allowOperations } from './repairActions';
import { exactPolicy, refusal } from './reviewFlowModel';

const readPolicy = async (c: ProductClient, p: string, s: AbortSignal) =>
  nullable(record(await c.engineering('V9Delegation', p, s)).policy, (v) => policyView(v, p));
const readHistory = async (c: ProductClient, p: string, s: AbortSignal) =>
  rows(record(await c.engineering('V9DelegationHistory', p, s)).history, 1000, (v) =>
    policyView(v, p),
  );
type Binding = {
  projectId: string;
  runId: string;
  planSha256: string;
  sourceSha256: string;
  lineageSha256: string;
  policyRevision: number;
  policySha256: string;
};
function binding(value: unknown, p: string): Binding {
  const v = record(value),
    project = record(v.projectId).value;
  if (project !== p) throw Error('Wrong collaboration project');
  return {
    projectId: p,
    runId: id(v.runId),
    planSha256: digest(v.planSha256),
    sourceSha256: digest(v.sourceSha256),
    lineageSha256: digest(v.lineageSha256),
    policyRevision: safeInteger(v.policyRevision, 1),
    policySha256: digest(v.policySha256),
  };
}
type Preview = { binding: Binding; bindingSha256: string };
export function preview(value: unknown, p: string): Preview {
  const v = record(value);
  noExecution(v, ['repairAuthorized', 'executionEnabled']);
  return { binding: binding(v.binding, p), bindingSha256: digest(v.bindingSha256) };
}
export function session(value: unknown, p: string) {
  const v = record(value);
  noExecution(v, ['repairAuthorized', 'executionEnabled', 'verified']);
  return {
    id: id(v.id),
    revision: safeInteger(v.revision, 1),
    binding: binding(v.binding, p),
    bindingSha256: digest(v.bindingSha256),
    state: text(v.state, 80),
    current: flag(v.current),
    createdUtc: date(v.createdUtc),
    updatedUtc: date(v.updatedUtc),
  };
}
export const readSession = async (c: ProductClient, p: string, s: AbortSignal) =>
  nullable(record(await c.engineering('V9LatestCollaboration', p, s)).session, (v) =>
    session(v, p),
  );
const readAdaptive = async (c: ProductClient, p: string, s: AbortSignal) => {
  const raw = await c.engineering('V9AdaptiveWorkPlan', p, s);
  const v = record(raw);
  if (v.projectId !== p) throw Error('Wrong adaptive project');
  noExecution(v, [
    'executionEnabled',
    'sourceWriteAuthorized',
    'verified',
    'approvedPlanChanged',
    'planChangeAuthorized',
  ]);
  const graph = nullable(v.operationalGraph, record);
  const packages = graph
    ? rows(graph.packages ?? [], 1000, (value) => {
        const q = record(value);
        return {
          id: text(q.id, 80),
          priority: safeInteger(q.priority),
          completed: flag(q.completed),
          suspended: flag(q.suspended),
          mandatoryDependencies: rows(q.mandatoryDependencies, 1000, (x) => text(x, 80)),
          optionalDependencies: rows(q.optionalDependencies, 1000, (x) => text(x, 80)),
          scope: q.scope === null ? null : rows(q.scope, 1000, (x) => text(x, 140)),
        };
      })
    : [];
  return {
    planSha256: nullable(v.planSha256, digest),
    runId: nullable(v.runId, id),
    sourceSha256: nullable(v.sourceSha256, digest),
    revision: graph ? safeInteger(graph.revision) : null,
    packages,
    remediationPlans: rows(v.remediationPlans, 1000, (x) => {
      const r = record(x);
      return {
        proposalId: id(r.proposalId),
        refusal: nullable(r.refusal, (x) => text(x, 200)),
        remediation: r.remediation === null ? null : digest(record(r.remediation).bindingSha256),
      };
    }),
  };
};
function PolicyHistory() {
  const q = useProjectQuery('policy-history', readHistory);
  return (
    <>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value?.map((p) => (
        <details key={p.policySha256}>
          <summary>
            Revision {p.revision} · {p.effectiveStatus}
          </summary>
          <p>{p.operations.join(', ')}</p>
          <code className="digest">{p.policySha256}</code>
        </details>
      ))}
    </>
  );
}

export function DelegationAndCollaboration({
  onBusy,
  plan,
  run,
}: {
  onBusy: (busy: boolean) => void;
  plan: Plan | null;
  run: Run | null;
}) {
  const policy = useProjectQuery('delegation-policy', readPolicy),
    current = useProjectQuery('collaboration', readSession),
    adaptive = useProjectQuery('adaptive-plan', readAdaptive);
  const [selected, setSelected] = useState<string[]>([]);
  const [pre, setPre] = useState<Preview | null>(null);
  const [history, setHistory] = useState(false);
  const [advanced, setAdvanced] = useState(false);
  const action = useOwnerAction(onBusy, () => {
    policy.reload();
    current.reload();
    adaptive.reload();
  });
  const readback = (s: AbortSignal) =>
    Promise.all([
      readPolicy(action.client, action.projectId, s),
      readSession(action.client, action.projectId, s),
    ]);
  const p = policy.value,
    collab = current.value;
  const disabled =
    policy.loading ||
    current.loading ||
    !!policy.error ||
    !!current.error ||
    action.busy ||
    action.uncertain;
  const eligible = policyCurrent(p, plan),
    runBound = boundRun(run, plan);
  const canPreview =
    !!run &&
    runBound &&
    run.run.state === 'Generated' &&
    eligible &&
    p?.status === 'Approved' &&
    p.operations.includes('SendMessage') &&
    p.operations.includes('ScheduleWork');
  function matching(b: Binding) {
    return (
      !!run &&
      !!plan &&
      !!p &&
      eligible &&
      p.status === 'Approved' &&
      runBound &&
      b.runId === run.run.id &&
      b.planSha256 === plan.planSha256 &&
      b.policySha256 === p.policySha256 &&
      b.policyRevision === p.revision
    );
  }
  const allow = () => {
    if (disabled || !plan || !selected.length) return;
    const chosen = operations.filter((op) => selected.includes(op));
    void action
      .run(
        (s) => allowOperations(action.client, action.projectId, s, plan, chosen),
        readback,
        ([saved]) => saved?.status === 'Approved' && exactPolicy(saved, plan, chosen),
      )
      .then((saved) => {
        if (saved) setSelected([]);
      });
  };
  function review(verb: 'APPROVE' | 'REVOKE') {
    if (disabled || !p || (verb === 'APPROVE' && !eligible)) return;
    void action.run(
      async (s) =>
        policyView(
          await action.client.engineering(
            verb === 'APPROVE' ? 'V9ApproveDelegation' : 'V9RevokeDelegation',
            action.projectId,
            s,
            { body: delegationReview(p, verb) },
          ),
          action.projectId,
        ),
      readback,
    );
  }
  function prepare() {
    if (disabled || !canPreview || !run) return;
    setPre(null);
    void action.run(async (s) => {
      const result = preview(
        await action.client.engineering('V9CollaborationPreview', action.projectId, s, {
          query: { runId: run.run.id },
        }),
        action.projectId,
      );
      if (!matching(result.binding)) throw Error('Preview binding changed');
      setPre(result);
    }, readback);
  }
  function start() {
    if (disabled || !pre || !matching(pre.binding)) return;
    const exact = pre;
    setPre(null);
    void action.run(
      async (s) =>
        session(
          await action.client.engineering('V9StartCollaboration', action.projectId, s, {
            body: {
              requestId: requestId(),
              runId: exact.binding.runId,
              bindingSha256: exact.bindingSha256,
              confirmation: 'START ' + exact.bindingSha256,
            },
          }),
          action.projectId,
        ),
      readback,
    );
  }
  function change(verb: 'CANCEL' | 'RESUME') {
    if (disabled || !collab) return;
    if (verb === 'RESUME' && (!matching(collab.binding) || collab.state !== 'Interrupted')) return;
    void action.run(
      async (s) =>
        session(
          await action.client.engineering(
            verb === 'CANCEL' ? 'V9CancelCollaboration' : 'V9ResumeCollaboration',
            action.projectId,
            s,
            {
              path: { sessionId: collab.id },
              body: {
                expectedRevision: collab.revision,
                bindingSha256: collab.bindingSha256,
                confirmation: verb + ' ' + collab.bindingSha256,
              },
            },
          ),
          action.projectId,
        ),
      readback,
    );
  }
  return (
    <section id="journey-authorization" tabIndex={-1}>
      <div className="section-heading">
        <h3>Permission for the team</h3>
        <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
          Refresh
        </button>
      </div>
      <p className="muted">
        You do not need this for writing, reviewing or repairing the code. A permission never lets
        the team run code, publish anything, or approve its own work.
      </p>
      {(policy.error || current.error) && <p role="alert">{policy.error || current.error}</p>}
      {action.error && (
        <p role="alert" className="error">
          {refusal(action.error)}
        </p>
      )}
      {p && ['Proposed', 'Approved'].includes(p.status) ? (
        <article className="planning-card">
          <h4>
            {p.status === 'Approved'
              ? eligible
                ? 'The team may do this now'
                : 'This permission was for another plan and no longer counts'
              : 'This is saved, but not allowed yet'}
          </h4>
          <ul>
            {p.operations.map((op) => (
              <li key={op}>{operationLabel[op] ?? op}</li>
            ))}
          </ul>
          <div className="button-row">
            {eligible && p.status === 'Proposed' && (
              <button className="primary" disabled={disabled} onClick={() => review('APPROVE')}>
                Allow this
              </button>
            )}
            <button disabled={disabled} onClick={() => review('REVOKE')}>
              {p.status === 'Approved' ? 'Withdraw this permission' : 'Throw this away'}
            </button>
          </div>
          <details>
            <summary>Show the exact fingerprint</summary>
            <p>
              {p.operations.join(', ')} · revision {p.revision} · {p.effectiveStatus}
            </p>
            <p className="digest">{p.policySha256}</p>
          </details>
        </article>
      ) : (
        <p>The team has no permission now.</p>
      )}
      <details>
        <summary>
          {p?.status === 'Approved' ? 'Give a different permission' : 'Give the team a permission'}
        </summary>
        {!plan && <p>First approve the plan. A permission counts for one plan.</p>}
        <fieldset disabled={disabled || !plan}>
          <legend>The team may</legend>
          {operations.map((op) => (
            <label key={op} className="choice-row">
              <input
                type="checkbox"
                checked={selected.includes(op)}
                onChange={(e) =>
                  setSelected((old) =>
                    e.target.checked ? [...old, op] : old.filter((x) => x !== op),
                  )
                }
              />
              {operationLabel[op]}
            </label>
          ))}
          <button disabled={!selected.length} onClick={allow}>
            Allow only these
          </button>
          <p className="muted">
            {selected.length
              ? 'This click saves the permission and approves it, for plan revision ' +
                plan?.revision +
                (p?.status === 'Approved' ? '. It replaces the permission above.' : '.')
              : 'Tick what the team may do.'}
          </p>
        </fieldset>
      </details>
      {p && (
        <>
          <button onClick={() => setHistory((v) => !v)}>
            {history ? 'Hide' : 'Show'} earlier permissions
          </button>
          {history && <PolicyHistory />}
        </>
      )}
      <h3>Talk with the Technical Lead</h3>
      {collab ? (
        <article className="planning-card">
          <p>
            {collab.state === 'AwaitingDecision'
              ? 'Open'
              : collab.state === 'Interrupted'
                ? 'Interrupted by a restart'
                : collab.state === 'Cancelled'
                  ? 'Closed'
                  : collab.state}
            {collab.current ? '' : ' · not about the current code and permission'}
          </p>
          <div className="button-row">
            {!['Cancelled', 'Completed'].includes(collab.state) && (
              <button disabled={disabled} onClick={() => change('CANCEL')}>
                Close the talk
              </button>
            )}
            {collab.state === 'Interrupted' && matching(collab.binding) && (
              <button disabled={disabled} onClick={() => change('RESUME')}>
                Open it again
              </button>
            )}
          </div>
          <details>
            <summary>Show the exact fingerprints</summary>
            <p className="digest">
              Session: {collab.id} · revision {collab.revision} · {collab.bindingSha256}
            </p>
            <p className="digest">
              Run: {collab.binding.runId} · Code: {collab.binding.sourceSha256}
            </p>
          </details>
        </article>
      ) : (
        <p>There is none.</p>
      )}
      <p className="muted">
        The easy way to ask something is under Quality & Delivery, after the reviews: Ask the
        Technical Lead.
      </p>
      {canPreview && collab?.current !== true && !pre && (
        <button disabled={disabled} onClick={prepare}>
          Prepare a talk about the current code
        </button>
      )}
      {pre && (
        <div className="confirmation">
          <p>Open a talk about exactly this code? Opening it starts no model and no repair.</p>
          <p className="digest">
            Code {pre.binding.sourceSha256} · History {pre.binding.lineageSha256}
          </p>
          <p className="digest">Session {pre.bindingSha256}</p>
          <button className="primary" disabled={disabled || !matching(pre.binding)} onClick={start}>
            Open the talk
          </button>
          <button onClick={() => setPre(null)}>Cancel</button>
        </div>
      )}
      <details
        className="quality-fold"
        onToggle={(e) => {
          if (e.target === e.currentTarget) setAdvanced(e.currentTarget.open);
        }}
      >
        <summary>
          For experts <small>Permission records, work order and delegated work</small>
        </summary>
        {advanced && (
          <>
            <TeamAuthorizationReadback />
            <OperationalGraph plan={plan} policy={p} onBusy={onBusy} />
            {collab && (
              <DelegatedWork
                key={collab.id + ':' + collab.revision}
                session={collab}
                run={run}
                policy={p}
                onBusy={onBusy}
              />
            )}
            <h4>Work order</h4>
            <p className="muted">This is separate from the approved plan and does not change it.</p>
            {adaptive.error && <p role="alert">{adaptive.error}</p>}
            {adaptive.value && (
              <>
                <p>
                  Revision {adaptive.value.revision ?? 'not available'} ·{' '}
                  {adaptive.value.runId ?? 'No run'}
                </p>
                {adaptive.value.packages.map((pkg) => (
                  <article className="task-card" key={pkg.id}>
                    <strong>{pkg.id}</strong>
                    <p>
                      Priority {pkg.priority} ·{' '}
                      {pkg.completed ? 'Completed' : pkg.suspended ? 'Suspended' : 'Open'}
                    </p>
                    <p>
                      Needs first: {pkg.mandatoryDependencies.join(', ') || 'None'} · Better after:{' '}
                      {pkg.optionalDependencies.join(', ') || 'None'}
                    </p>
                    <p>Files: {pkg.scope?.join(', ') ?? 'Not recorded'}</p>
                  </article>
                ))}
                {adaptive.value.remediationPlans.map((r) => (
                  <p key={r.proposalId}>
                    Repair plan {r.proposalId}: {r.refusal ?? r.remediation ?? 'No plan'}
                  </p>
                ))}
              </>
            )}
          </>
        )}
      </details>
    </section>
  );
}
