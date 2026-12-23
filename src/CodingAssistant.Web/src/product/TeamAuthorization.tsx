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
  policyView,
  policyCurrent,
  delegationReview,
  boundRun,
  type Run,
} from './engineeringModel';
import { safeInteger } from './model';
import { OperationalGraph, TeamAuthorizationReadback } from './AdvancedTeam';
import { DelegatedWork } from './DelegatedWork';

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
  const [confirm, setConfirm] = useState<{ verb: 'APPROVE' | 'REVOKE'; hash: string } | null>(null);
  const [pre, setPre] = useState<Preview | null>(null);
  const [sessionAction, setSessionAction] = useState<{
    verb: 'CANCEL' | 'RESUME';
    id: string;
    revision: number;
    hash: string;
  } | null>(null);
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
  const propose = () => {
    if (disabled || !plan || !selected.length) return;
    void action.run(
      async (s) =>
        policyView(
          await action.client.engineering('V9ProposeDelegation', action.projectId, s, {
            body: {
              expectedRevision: p?.revision ?? 0,
              planSha256: plan.planSha256,
              operations: selected,
            },
          }),
          action.projectId,
        ),
      readback,
    );
  };
  function review() {
    if (
      disabled ||
      !p ||
      !confirm ||
      confirm.hash !== p.policySha256 ||
      (confirm.verb === 'APPROVE' && !eligible)
    )
      return;
    const verb = confirm.verb;
    setConfirm(null);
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
  function change() {
    if (
      disabled ||
      !collab ||
      !sessionAction ||
      sessionAction.id !== collab.id ||
      sessionAction.hash !== collab.bindingSha256 ||
      sessionAction.revision !== collab.revision
    )
      return;
    const verb = sessionAction.verb;
    if (verb === 'RESUME' && (!matching(collab.binding) || collab.state !== 'Interrupted')) return;
    setSessionAction(null);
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
    <section className="next-step" id="journey-authorization" tabIndex={-1}>
      <div className="section-heading">
        <h3>Team authorization</h3>
        <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
          Refresh authorization
        </button>
      </div>
      <p className="muted">
        Delegation, collaboration and exact source-write grants are separate. No permission to
        execute, deploy, approve itself or expand scope.
      </p>
      {(policy.error || current.error) && <p role="alert">{policy.error || current.error}</p>}
      {action.error && (
        <p role="alert" className="error">
          {action.error}
        </p>
      )}
      {p ? (
        <article className="planning-card">
          <h4>
            Policy r{p.revision} · {p.effectiveStatus}
          </h4>
          <p>{p.operations.join(', ')}</p>
          <p className="digest">{p.policySha256}</p>
          {eligible && p.status === 'Proposed' && (
            <button
              disabled={disabled || !!confirm}
              onClick={() => setConfirm({ verb: 'APPROVE', hash: p.policySha256 })}
            >
              Review delegation approval
            </button>
          )}
          {['Proposed', 'Approved'].includes(p.status) && (
            <button
              disabled={disabled || !!confirm}
              onClick={() => setConfirm({ verb: 'REVOKE', hash: p.policySha256 })}
            >
              Review revocation
            </button>
          )}
          {confirm && (
            <div className="confirmation">
              <p>
                {confirm.verb} the exact policy revision {p.revision} and listed operations?
              </p>
              <button
                className="primary"
                disabled={disabled || p.policySha256 !== confirm.hash}
                onClick={review}
              >
                Confirm {confirm.verb.toLowerCase()}
              </button>
              <button onClick={() => setConfirm(null)}>Cancel</button>
            </div>
          )}
          <button onClick={() => setHistory((v) => !v)}>
            {history ? 'Hide' : 'View'} policy history
          </button>
          {history && <PolicyHistory />}
        </article>
      ) : (
        <p>No saved delegation policy.</p>
      )}
      <details>
        <summary>Propose delegation policy</summary>
        <fieldset disabled={disabled || !plan}>
          <legend>Owner-selected routine operations</legend>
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
              {op}
            </label>
          ))}
          <button disabled={!selected.length} onClick={propose}>
            Save proposal (not approval)
          </button>
        </fieldset>
      </details>
      <h4>Collaboration session</h4>
      {collab ? (
        <article className="planning-card">
          <p>
            {collab.state} · revision {collab.revision} ·{' '}
            {collab.current ? 'Current' : 'Historical or interrupted'}
          </p>
          <p className="digest">
            Session: {collab.id} · Binding: {collab.bindingSha256}
          </p>
          <p className="digest">
            Run: {collab.binding.runId} · Source: {collab.binding.sourceSha256}
          </p>
          {!['Cancelled', 'Completed'].includes(collab.state) && (
            <button
              disabled={disabled || !!sessionAction}
              onClick={() =>
                setSessionAction({
                  verb: 'CANCEL',
                  id: collab.id,
                  revision: collab.revision,
                  hash: collab.bindingSha256,
                })
              }
            >
              Review session stop
            </button>
          )}
          {collab.state === 'Interrupted' && matching(collab.binding) && (
            <button
              disabled={disabled || !!sessionAction}
              onClick={() =>
                setSessionAction({
                  verb: 'RESUME',
                  id: collab.id,
                  revision: collab.revision,
                  hash: collab.bindingSha256,
                })
              }
            >
              Review session resume
            </button>
          )}
          {sessionAction && (
            <div className="confirmation">
              <p>{sessionAction.verb} this exact session revision?</p>
              <button disabled={disabled} onClick={change}>
                Confirm {sessionAction.verb.toLowerCase()}
              </button>
              <button onClick={() => setSessionAction(null)}>Cancel</button>
            </div>
          )}
        </article>
      ) : (
        <p>No saved session.</p>
      )}
      <button disabled={disabled || !canPreview || collab?.current === true} onClick={prepare}>
        Preview collaboration binding
      </button>
      {pre && (
        <div className="confirmation">
          <p>
            Admit this exact session? Admission alone does not dispatch a model or authorize repair.
          </p>
          <p className="digest">
            Source {pre.binding.sourceSha256} · Lineage {pre.binding.lineageSha256}
          </p>
          <p className="digest">Binding {pre.bindingSha256}</p>
          <button className="primary" disabled={disabled || !matching(pre.binding)} onClick={start}>
            Start collaboration
          </button>
          <button onClick={() => setPre(null)}>Cancel</button>
        </div>
      )}
      <button onClick={() => setAdvanced((v) => !v)} disabled={action.busy}>
        {advanced ? 'Hide' : 'Inspect'} advanced team authorization and operational graph
      </button>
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
        </>
      )}
      <h4>Operational work graph</h4>
      <p className="muted">Readback separate from the immutable approved plan.</p>
      {adaptive.error && <p role="alert">{adaptive.error}</p>}
      {adaptive.value && (
        <>
          <p>
            Graph revision {adaptive.value.revision ?? 'Not available'} ·{' '}
            {adaptive.value.runId ?? 'No bound run'}
          </p>
          {adaptive.value.packages.map((pkg) => (
            <article className="task-card" key={pkg.id}>
              <strong>{pkg.id}</strong>
              <p>
                Priority {pkg.priority} ·{' '}
                {pkg.completed ? 'Completed' : pkg.suspended ? 'Suspended' : 'Open'}
              </p>
              <p>
                Mandatory: {pkg.mandatoryDependencies.join(', ') || 'None'} · Optional:{' '}
                {pkg.optionalDependencies.join(', ') || 'None'}
              </p>
              <p>Scope: {pkg.scope?.join(', ') ?? 'Not recorded'}</p>
            </article>
          ))}
          {adaptive.value.remediationPlans.map((r) => (
            <p key={r.proposalId}>
              Remediation {r.proposalId}: {r.refusal ?? r.remediation ?? 'No plan'}
            </p>
          ))}
        </>
      )}
    </section>
  );
}
