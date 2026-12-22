import { useState } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import type { Plan } from './planningModel';
import type { Policy } from './engineeringModel';
import { workGraph, graphRequest, teamAuthorization } from './advancedEngineeringModel';
import type { ProductSchemas as S } from './generated/engineering.generated';
const readGraph = async (c: ProductClient, p: string, s: AbortSignal) =>
  workGraph(await c.engineering('V9WorkPlan', p, s));
const readAuthorization = async (c: ProductClient, p: string, s: AbortSignal) =>
  teamAuthorization(await c.engineering('V9TeamAuthorization', p, s), p);
export function OperationalGraph({
  plan,
  policy,
  onBusy,
}: {
  plan: Plan | null;
  policy: Policy | null;
  onBusy: (busy: boolean) => void;
}) {
  const q = useProjectQuery('operational-work-plan', readGraph);
  const action = useOwnerAction(onBusy, q.reload);
  const [pending, setPending] = useState<{
    body: S['ProposeWorkPlanBody'];
    revision: number;
  } | null>(null);
  let body: S['ProposeWorkPlanBody'] | null = null;
  try {
    if (q.value) body = graphRequest(q.value, policy, plan);
  } catch {
    /* No current scheduling authority. */
  }
  const enabled = !!body && !q.loading && !q.error && !action.busy && !action.uncertain;
  const fresh = () =>
    !!pending &&
    !!body &&
    q.value?.revision === pending.revision &&
    JSON.stringify(body) === JSON.stringify(pending.body);
  const refresh = (s: AbortSignal) => readGraph(action.client, action.projectId, s);
  function submit() {
    if (!enabled || !fresh() || !pending) return;
    const approved = pending;
    setPending(null);
    void action.run(async (s) => {
      const current = await refresh(s);
      const exact = graphRequest(current, policy, plan);
      if (
        current.revision !== approved.revision ||
        JSON.stringify(exact) !== JSON.stringify(approved.body)
      )
        throw Error('Graph changed');
      return workGraph(
        await action.client.engineering('V9ProposeWorkPlan', action.projectId, s, {
          body: approved.body,
        }),
        approved.body.expectedPlanSha256,
      );
    }, refresh);
  }
  return (
    <section className="planning-card">
      <h4>Technical Lead — operational graph</h4>
      <p className="muted">
        The approved implementation outline stays immutable. Only the existing ScheduleWork
        delegation permits a local Technical Lead proposal; the Host validates and applies the
        revision. No caller-authored model reply or source write.
      </p>
      {q.error && <p role="alert">{q.error}</p>}
      {action.error && <p role="alert">{action.error}</p>}
      {q.value && (
        <>
          <p>Revision {q.value.revision}</p>
          <p className="digest">
            Plan {q.value.planSha256} · Source {q.value.sourceSha256}
          </p>
          {q.value.packages.map((p) => (
            <article key={p.id} className="task-card">
              <strong>{p.id}</strong>
              <p>
                Priority {p.priority} ·{' '}
                {p.completed ? 'Completed' : p.suspended ? 'Suspended' : 'Open'}
              </p>
              <p>
                Required: {p.mandatoryDependencies.join(', ') || 'None'} · Optional:{' '}
                {p.optionalDependencies.join(', ') || 'None'}
              </p>
              <p>Scope: {p.scope?.join(', ') ?? 'Not narrowed'}</p>
            </article>
          ))}
        </>
      )}
      {!body && <p>Current approved plan and ScheduleWork authority are required.</p>}
      <button
        disabled={!enabled || !!pending}
        onClick={() => {
          if (body && q.value) setPending({ body, revision: q.value.revision });
        }}
      >
        Review Technical Lead proposal request
      </button>
      {pending && (
        <div className="confirmation">
          <p>
            Request a local model proposal against exact operational graph revision{' '}
            {pending.revision} and the current approved delegation?
          </p>
          <p className="digest">
            Policy {pending.body.policySha256} · Source {pending.body.expectedSourceSha256}
          </p>
          <button className="primary" disabled={!enabled || !fresh()} onClick={submit}>
            Confirm operational proposal
          </button>
          <button onClick={() => setPending(null)}>Cancel</button>
        </div>
      )}
      <button disabled={action.busy} onClick={() => void action.reconcile(refresh)}>
        Refresh graph
      </button>
    </section>
  );
}
export function TeamAuthorizationReadback() {
  const q = useProjectQuery('team-authorization-readback', readAuthorization);
  return (
    <section className="planning-card">
      <h4>Saved team authorization evidence</h4>
      {q.error && <p role="alert">{q.error}</p>}
      {q.loading && <p role="status">Reading authorization ledger…</p>}
      {q.value && (
        <>
          <p>
            Approved plan: <code className="digest">{q.value.approvedPlanSha256 ?? 'None'}</code>
          </p>
          <p>
            Policy:{' '}
            {q.value.policy
              ? 'r' +
                q.value.policy.revision +
                ' · ' +
                q.value.policy.status +
                ' · ' +
                (q.value.policy.current ? 'Current' : 'Historical')
              : 'None'}
          </p>
          <p>
            Session:{' '}
            {q.value.session
              ? 'r' + q.value.session.revision + ' · ' + q.value.session.state
              : 'None'}
          </p>
          {q.value.authorizations.map((a) => (
            <details key={a.id}>
              <summary>
                {a.kind} · r{a.revision} · {a.revokedUtc ? 'Revoked' : 'Recorded'} ·{' '}
                {a.consumedAdmissions}/{a.maxAdmissions} used
              </summary>
              <p>Paths: {a.paths.join(', ')}</p>
              <p>
                In-scope additional concerns:{' '}
                {a.allowInScopeAdditionalConcerns ? 'Allowed by saved grant' : 'Not allowed'}
              </p>
              <p className="digest">
                Session {a.sessionId} · Binding {a.bindingSha256}
              </p>
              <p>
                Approved {a.approvedUtc}
                {a.revokedUtc ? ' · Revoked ' + a.revokedUtc : ''}
              </p>
            </details>
          ))}
          {!q.value.authorizations.length && <p>No saved repair authorizations.</p>}
        </>
      )}
      <p className="muted">
        This aggregate readback grants no authority; a recorded grant is not proof that it remains
        admissible.
      </p>
      <button disabled={q.loading} onClick={q.reload}>
        Refresh authorization evidence
      </button>
    </section>
  );
}
