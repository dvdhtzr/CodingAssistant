import { useCallback, useState } from 'react';
import { type ProductClient, requestId } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import {
  digest,
  id,
  rows,
  noExecution,
  messagePage,
  type Run,
  type Policy,
} from './engineeringModel';
import {
  currentSession,
  decisionList,
  decisionMessages,
  decisionMessage,
  hostChoice,
  proposalView,
  proposalCurrent,
  grantRoot,
  grantPreview,
  lineagePreview,
  repairAdmission,
  sessionEligible,
  type BoundSession,
} from './coordinationModel';
import type { ProductSchemas as A } from './generated/advanced.generated';

const compareStrings = (left: string, right: string) => (left < right ? -1 : left > right ? 1 : 0);

type Prepared = {
  label: string;
  phrase: string;
  execute: (signal: AbortSignal) => Promise<unknown>;
};
export function DelegatedWork({
  session,
  run,
  policy,
  onBusy,
}: {
  session: BoundSession;
  run: Run | null;
  policy: Policy | null;
  onBusy: (busy: boolean) => void;
}) {
  const sessionId = session.id;
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const path = { sessionId };
      const [saved, decisions, messages, assignments, reviews, grants, triage, ids, prop] =
        await Promise.all([
          c.engineering('V9Collaboration', p, s, { path }),
          c.advanced('V9Decisions', p, s, { path }),
          c.engineering('V9AgentCommunications', p, s, { query: { after: 0 } }),
          c.engineering('V9EngineeringMessages', p, s, { query: { after: 0 } }),
          c.advanced('V9DelegatedReviews', p, s, { path }),
          c.advanced('V9RepairGrants', p, s, { path }),
          c.advanced('V9DelegatedTriage', p, s, { path }),
          c.advanced('V9LineageIds', p, s, { path }),
          c.engineering('V9LatestRepair', p, s),
        ]);
      currentSession(saved, session);
      const authorizations = await Promise.all(
        rows(ids.authorizationIds, 1000, id).map((authorizationId) =>
          c.advanced('V9LineageAuthorization', p, s, { path: { authorizationId } }),
        ),
      );
      for (const r of reviews.reviews)
        noExecution(r as unknown as Record<string, unknown>, [
          'executionEnabled',
          'repairAuthorized',
          'verified',
        ]);
      for (const g of grants.grants) {
        id(g.binding.grantId);
        digest(g.bindingSha256);
        if (g.executionEnabled !== false || g.binding.sessionId !== sessionId)
          throw Error('Wrong grant ledger');
      }
      for (const l of authorizations) {
        id(l.approval.scope.root.grantId);
        digest(l.approvalSha256);
        if (
          l.executionEnabled !== false ||
          l.verified !== false ||
          l.sourceWriteAuthorized !== false
        )
          throw Error('Wrong lineage ledger');
      }
      for (const t of triage.classifications) {
        if (
          t.planChangeAuthorized !== false ||
          t.sourceWriteAuthorized !== false ||
          t.verified !== false
        )
          throw Error('Invalid triage authority');
      }
      const as = messagePage(assignments, p, false).filter(
        (m) =>
          m.runId === session.binding.runId &&
          m.planSha256 === session.binding.planSha256 &&
          m.kind === 'TaskAssignment',
      );
      return {
        decisions: decisionList(decisions, session),
        messages: decisionMessages(messages, session),
        assignments: as,
        reviews: reviews.reviews,
        grants: grants.grants,
        triage: triage.classifications,
        lineage: authorizations,
        proposal: proposalView(prop, session),
      };
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps -- these fields identify the session; the object is new on every read
    [sessionId, session.revision, session.bindingSha256, session.current],
  );
  const q = useProjectQuery('delegated-work:' + sessionId + ':' + session.revision, read);
  const action = useOwnerAction(onBusy, q.reload);
  const refresh = (signal: AbortSignal) => read(action.client, action.projectId, signal);
  const [assignment, setAssignment] = useState(0),
    [finding, setFinding] = useState(''),
    [paths, setPaths] = useState<string[]>([]),
    [budget, setBudget] = useState(1);
  const [additional, setAdditional] = useState(false),
    [decision, setDecision] = useState(''),
    [grant, setGrant] = useState(''),
    [prepared, setPrepared] = useState<Prepared | null>(null),
    [phrase, setPhrase] = useState('');
  const saved = q.value,
    prop = saved?.proposal ?? null,
    live = sessionEligible(session, run, policy);
  const disabled = q.loading || !!q.error || action.busy || action.uncertain || !!prepared;
  const repairReady =
    live &&
    proposalCurrent(prop, session) &&
    prop?.state === 'Classified' &&
    policy?.operations.includes('RequestRepair') &&
    policy.operations.includes('WriteSource');
  const choices = paths.filter((path) => prop?.paths.includes(path));
  const boundPath = { sessionId };
  const prepare = (label: string, confirmation: string, execute: Prepared['execute']) => {
    setPhrase('');
    setPrepared({ label, phrase: confirmation, execute });
  };
  function confirm() {
    if (
      !prepared ||
      phrase !== prepared.phrase ||
      action.busy ||
      action.uncertain ||
      q.loading ||
      q.error
    )
      return;
    const exact = prepared;
    setPrepared(null);
    setPhrase('');
    void action.run(async (signal) => {
      await refresh(signal);
      return exact.execute(signal);
    }, refresh);
  }
  function startDecision() {
    if (
      disabled ||
      !live ||
      !policy?.operations.includes('SendMessage') ||
      !saved?.assignments.some((a) => a.sequence === assignment)
    )
      return;
    const body = {
      requestId: requestId(),
      expectedRevision: session.revision,
      bindingSha256: session.bindingSha256,
      assignmentSequence: assignment,
    };
    prepare(
      'Request one local Technical Lead decision for assignment #' + assignment,
      'REQUEST DECISION ' + session.bindingSha256,
      (signal) =>
        action.client.advanced('V9StartDecision', action.projectId, signal, {
          path: boundPath,
          body,
        }),
    );
  }
  function startTriage() {
    const f = prop?.unclassified.find((f) => f.path + ':' + f.index === finding);
    if (disabled || !live || !prop || !proposalCurrent(prop, session) || !f) return;
    const body = {
      requestId: requestId(),
      expectedRevision: session.revision,
      bindingSha256: session.bindingSha256,
      proposalId: prop.id,
      proposalSha256: prop.hash,
      triageSha256: prop.triage,
      triageRevision: prop.revision,
      path: f.path,
      findingIndex: f.index,
    };
    prepare(
      'Request delegated Technical Lead classification for ' + f.path + ' finding ' + f.index,
      'CLASSIFY ' + prop.triage,
      (signal) =>
        action.client.advanced('V9StartDelegatedTriage', action.projectId, signal, {
          path: boundPath,
          body,
        }),
    );
  }
  function previewGrant(lineage: boolean) {
    if (disabled || !repairReady || !prop || choices.length < 1 || choices.length > 3) return;
    const grantId = requestId(),
      exactPaths = [...choices].sort(compareStrings);
    void action.run(async (signal) => {
      if (lineage) {
        const body: A['LineageRepairRequest'] = {
          authorizationId: grantId,
          proposalId: prop.id,
          proposalSha256: prop.hash,
          triageSha256: prop.triage,
          triageRevision: prop.revision,
          paths: exactPaths,
          maxAdmissions: budget,
          allowInScopeAdditionalConcerns: additional,
        };
        const value = await action.client.advanced('V9PreviewLineage', action.projectId, signal, {
          path: boundPath,
          body,
        });
        const hash = lineagePreview(value, session, body),
          confirmation = 'AUTHORIZE LINEAGE REPAIR ' + hash;
        prepare(
          'Authorize bounded lineage: ' +
            budget +
            ' admission(s), ' +
            exactPaths.join(', ') +
            (additional
              ? ' · in-scope additional concerns permitted'
              : ' · no additional concerns'),
          confirmation,
          async (s) => {
            const result = await action.client.advanced('V9ApproveLineage', action.projectId, s, {
              path: boundPath,
              body: { ...body, approvalSha256: hash, confirmation },
            });
            if (
              lineagePreview(result, session, body) !== hash ||
              result.executionEnabled !== false ||
              result.sourceWriteAuthorized !== false ||
              result.verified !== false
            )
              throw Error('Invalid saved lineage approval');
          },
        );
      } else {
        const value = await action.client.advanced(
          'V9PreviewRepairGrant',
          action.projectId,
          signal,
          { path: boundPath, body: { grantId, paths: exactPaths } },
        );
        const hash = grantPreview(value, session, grantId, exactPaths),
          confirmation = 'AUTHORIZE REPAIR ' + hash;
        prepare(
          'Authorize one repair grant for ' + exactPaths.join(', '),
          confirmation,
          async (s) => {
            const g = await action.client.advanced('V9ApproveRepairGrant', action.projectId, s, {
              path: boundPath,
              body: { grantId, paths: exactPaths, bindingSha256: hash, confirmation },
            });
            if (
              grantPreview(g, session, grantId, exactPaths) !== hash ||
              g.executionEnabled !== false
            )
              throw Error('Invalid saved grant');
          },
        );
      }
    }, refresh);
  }
  function admit() {
    if (disabled || !repairReady || !prop || !saved) return;
    const d = saved.decisions.find((d) => d.id === decision);
    if (!d) return;
    const g = saved.grants.find(
      (g) => g.binding.grantId === grant && g.canAdmit && !g.revokedUtc && !g.consumedJobId,
    );
    const l = saved.lineage.find(
      (l) =>
        l.approval.scope.root.grantId === grant &&
        l.current &&
        l.canAdmitFirstRepair &&
        !l.revokedUtc &&
        l.admissions.length === 0,
    );
    if (!g && !l) return;
    try {
      const root = grantRoot(g?.binding ?? l!.approval.scope.root, session, grant);
      const body = repairAdmission(
        session,
        prop,
        d,
        saved.messages,
        grant,
        g?.bindingSha256 ?? l!.approvalSha256,
        choices,
        root.paths,
        !!l,
      );
      prepare(
        'Admit exact delegated repair: ' + choices.join(', '),
        'ADMIT REPAIR ' + body.grantSha256,
        (signal) =>
          action.client.advanced(
            l ? 'V9AdmitLineage' : 'V9AdmitDelegatedRepair',
            action.projectId,
            signal,
            { path: boundPath, body },
          ),
      );
    } catch {
      /* A mismatched decision or stale grant cannot authorize source writes. */
    }
  }
  return (
    <section className="next-step">
      <h3>Delegated engineering and bounded repair authority</h3>
      <p className="muted">
        All controls use saved same-project assignments, decisions and current session revisions.
        Approval and admission are separate; no execution or product acceptance.
      </p>
      {(q.error || action.error) && (
        <p role="alert" className="error">
          {q.error || action.error}
        </p>
      )}
      <button disabled={action.busy} onClick={() => void action.reconcile(refresh)}>
        Refresh delegated evidence
      </button>
      {saved && (
        <>
          <label>
            Saved task assignment
            <select
              value={assignment}
              disabled={disabled || !live}
              onChange={(e) => setAssignment(Number(e.target.value))}
            >
              <option value={0}>Select assignment</option>
              {saved.assignments.map((a) => (
                <option key={a.sequence} value={a.sequence}>
                  #{a.sequence} · {a.workItemId} · {a.toAgent}
                </option>
              ))}
            </select>
          </label>
          <button
            disabled={
              disabled || !live || !assignment || !policy?.operations.includes('SendMessage')
            }
            onClick={startDecision}
          >
            Review Technical Lead decision request
          </button>
          {saved.decisions.map((d) => {
            const msg = decisionMessage(d, session, saved.messages);
            return (
              <article className="task-card" key={d.id}>
                <strong>
                  {d.jobState} · assignment #{d.assignmentSequence}
                </strong>
                <p>
                  {d.outcome} · {d.reviewDispatchState}
                </p>
                {msg && (
                  <p>
                    Product Owner hub route · {msg.kind} → {msg.to}: {msg.summary}
                  </p>
                )}
                {msg && hostChoice(msg) && <p>{hostChoice(msg)}</p>}
                {msg?.kind === 'BlockerRaised' &&
                  proposalCurrent(prop, session) &&
                  prop!.unclassified.length > 0 && (
                    <p>
                      A fix plan for the review findings is saved and waiting for you. Nothing is
                      repaired until you classify the findings and approve it.
                    </p>
                  )}
                {d.errorCode && <p>{d.errorCode}</p>}
                <p className="digest">
                  Decision {d.id} · Message {d.messageSequence ?? 'None'}
                </p>
                {msg &&
                  ['LeadSoftwareEngineer', 'QaEngineer'].includes(msg.to) &&
                  d.reviewDispatchState !== 'ReviewAdmitted' && (
                    <button
                      disabled={disabled || !live}
                      onClick={() =>
                        prepare(
                          'Dispatch exact structured independent review',
                          'DISPATCH REVIEW ' + d.id,
                          (s) =>
                            action.client.advanced('V9DispatchReview', action.projectId, s, {
                              path: { sessionId, decisionId: d.id },
                            }),
                        )
                      }
                    >
                      Review independent dispatch
                    </button>
                  )}
              </article>
            );
          })}
          {saved.reviews.map((r) => (
            <p key={r.reviewId}>
              {r.reviewer} · {r.jobState} · {r.reviewState} ·{' '}
              <code className="digest">{r.reviewId}</code>
            </p>
          ))}
          <h4>Delegated finding classification</h4>
          {prop && (
            <>
              <label>
                Unclassified exact occurrence
                <select
                  value={finding}
                  disabled={disabled || !live || !proposalCurrent(prop, session)}
                  onChange={(e) => setFinding(e.target.value)}
                >
                  <option value="">Select finding</option>
                  {prop.unclassified.map((f) => (
                    <option key={f.path + ':' + f.index} value={f.path + ':' + f.index}>
                      {f.path} · finding {f.index}
                    </option>
                  ))}
                </select>
              </label>
              <button
                disabled={disabled || !live || !finding || !proposalCurrent(prop, session)}
                onClick={startTriage}
              >
                Review delegated classification request
              </button>
            </>
          )}
          {saved.triage.map((t) => (
            <p key={t.id}>
              {t.path} · finding {t.findingIndex} · {t.jobState} ·{' '}
              {t.decision?.classification ?? t.errorCode ?? 'Pending'}
            </p>
          ))}
          {prop && prop.state === 'Classified' && (
            <AdaptiveRemediation
              key={prop.hash + ':' + prop.revision}
              sessionId={sessionId}
              proposalId={prop.id}
              proposalHash={prop.hash}
              triageHash={prop.triage}
            />
          )}
          <fieldset disabled={disabled || !repairReady}>
            <legend>Exact classified source paths</legend>
            {prop?.paths.map((path) => (
              <label className="choice-row" key={path}>
                <input
                  type="checkbox"
                  checked={choices.includes(path)}
                  disabled={!choices.includes(path) && choices.length === 3}
                  onChange={(e) =>
                    setPaths((old) =>
                      e.target.checked
                        ? [...old.filter((x) => prop.paths.includes(x)), path]
                        : old.filter((x) => x !== path),
                    )
                  }
                />
                {path}
              </label>
            ))}
            <button disabled={!choices.length} onClick={() => previewGrant(false)}>
              Preview single-cycle repair grant
            </button>
            <label>
              Lineage admission budget
              <select value={budget} onChange={(e) => setBudget(Number(e.target.value))}>
                {[1, 2, 3, 4, 5, 6, 7, 8].map((n) => (
                  <option key={n}>{n}</option>
                ))}
              </select>
            </label>
            <label className="choice-row">
              <input
                type="checkbox"
                checked={additional}
                onChange={(e) => setAdditional(e.target.checked)}
              />
              Permit additional concerns only within the authorized paths
            </label>
            <button disabled={!choices.length} onClick={() => previewGrant(true)}>
              Preview bounded lineage authorization
            </button>
          </fieldset>
          {saved.grants.map((g) => (
            <article className="task-card" key={g.binding.grantId}>
              <strong>
                Single-cycle grant ·{' '}
                {g.canAdmit ? 'Admissible' : g.revokedUtc ? 'Revoked' : 'Not admissible'}
              </strong>
              <p>{g.binding.allowedPaths.join(', ')}</p>
              <p className="digest">{g.bindingSha256}</p>
              {!g.revokedUtc && (
                <button
                  disabled={disabled}
                  onClick={() =>
                    prepare(
                      'Revoke saved single-cycle grant',
                      'REVOKE REPAIR ' + g.bindingSha256,
                      (s) =>
                        action.client.advanced('V9RevokeRepairGrant', action.projectId, s, {
                          path: { sessionId, grantId: g.binding.grantId },
                          body: {
                            expectedRevision: g.revision,
                            bindingSha256: g.bindingSha256,
                            confirmation: 'REVOKE REPAIR ' + g.bindingSha256,
                          },
                        }),
                    )
                  }
                >
                  Review grant revocation
                </button>
              )}
            </article>
          ))}
          {saved.lineage.map((l) => (
            <article className="task-card" key={l.approval.scope.root.grantId}>
              <strong>Bounded lineage · {l.convergence?.state ?? 'No convergence readback'}</strong>
              <p>
                {l.approval.scope.root.allowedPaths.join(', ')} · {l.admissions.length}/
                {l.approval.scope.maxAdmissions} admissions consumed
              </p>
              <p>{l.refusal ?? l.convergence?.reason ?? ''}</p>
              {l.admissions.map((a) => (
                <p className="digest" key={a.jobId}>
                  Admission {a.number} · {a.strategy} · Parent {a.parentRunId} · Child{' '}
                  {a.childRunId}
                </p>
              ))}
              {l.childReviews?.map((r) => (
                <p key={r.reviewId}>
                  {r.role} · {r.jobState} · {r.reviewState}
                </p>
              ))}
              {l.childInvestigation && (
                <p>
                  Child investigation: {l.childInvestigation.state} ·{' '}
                  {l.childInvestigation.classifiedCount}/{l.childInvestigation.findingCount}{' '}
                  classified · {l.childInvestigation.reason}
                </p>
              )}
              {l.continuation && (
                <p>
                  Continuation: {l.continuation.state} · {l.continuation.reason}
                </p>
              )}
              {l.coordinationHandoff && (
                <p className="digest">
                  Exact child session {l.coordinationHandoff.childSessionId} · Recheck{' '}
                  {l.coordinationHandoff.recheckJobId}
                </p>
              )}
              {!l.revokedUtc && (
                <button
                  disabled={disabled}
                  onClick={() =>
                    prepare(
                      'Revoke bounded lineage authority',
                      'REVOKE LINEAGE REPAIR ' + l.approvalSha256,
                      (s) =>
                        action.client.advanced('V9RevokeLineage', action.projectId, s, {
                          path: { authorizationId: l.approval.scope.root.grantId },
                          body: {
                            expectedRevision: l.revision,
                            bindingSha256: l.approvalSha256,
                            confirmation: 'REVOKE LINEAGE REPAIR ' + l.approvalSha256,
                          },
                        }),
                    )
                  }
                >
                  Review lineage revocation
                </button>
              )}
            </article>
          ))}
          <fieldset disabled={disabled || !repairReady}>
            <legend>Admit against exact saved decision and grant</legend>
            <label>
              Repair request decision
              <select value={decision} onChange={(e) => setDecision(e.target.value)}>
                <option value="">Select committed repair request</option>
                {saved.decisions
                  .filter(
                    (d) => decisionMessage(d, session, saved.messages)?.kind === 'RepairRequested',
                  )
                  .map((d) => (
                    <option key={d.id} value={d.id}>
                      {d.id}
                    </option>
                  ))}
              </select>
            </label>
            <label>
              Approved authority
              <select value={grant} onChange={(e) => setGrant(e.target.value)}>
                <option value="">Select authority</option>
                {saved.grants
                  .filter((g) => g.canAdmit && !g.revokedUtc)
                  .map((g) => (
                    <option key={g.binding.grantId} value={g.binding.grantId}>
                      Single cycle · {g.binding.allowedPaths.join(', ')}
                    </option>
                  ))}
                {saved.lineage
                  .filter((l) => l.canAdmitFirstRepair && l.current && !l.revokedUtc)
                  .map((l) => (
                    <option
                      key={l.approval.scope.root.grantId}
                      value={l.approval.scope.root.grantId}
                    >
                      Lineage · {l.approval.scope.root.allowedPaths.join(', ')}
                    </option>
                  ))}
              </select>
            </label>
            <button disabled={!decision || !grant || !choices.length} onClick={admit}>
              Review delegated repair admission
            </button>
          </fieldset>
        </>
      )}
      {prepared && (
        <div className="confirmation">
          <p>{prepared.label}</p>
          <p className="digest">{prepared.phrase}</p>
          <label>
            Enter exact confirmation
            <input
              value={phrase}
              onChange={(e) => setPhrase(e.target.value)}
              disabled={action.busy}
            />
          </label>
          <button
            className="primary"
            disabled={
              phrase !== prepared.phrase ||
              action.busy ||
              action.uncertain ||
              q.loading ||
              !!q.error
            }
            onClick={confirm}
          >
            Confirm exact operation
          </button>
          <button disabled={action.busy} onClick={() => setPrepared(null)}>
            Cancel
          </button>
        </div>
      )}
    </section>
  );
}
function AdaptiveRemediation({
  sessionId,
  proposalId,
  proposalHash,
  triageHash,
}: {
  sessionId: string;
  proposalId: string;
  proposalHash: string;
  triageHash: string;
}) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const r = await c.advanced('V9AdaptiveRemediation', p, s, {
        path: { sessionId },
        query: { proposalId },
      });
      if (
        r.plan.sessionId !== sessionId ||
        r.plan.proposalId !== proposalId ||
        r.plan.proposalSha256 !== proposalHash ||
        r.plan.triageSha256 !== triageHash ||
        r.plan.approvedPlanChanged !== false ||
        r.plan.executionEnabled !== false ||
        r.plan.sourceWriteAuthorized !== false ||
        r.plan.verified !== false
      )
        throw Error('Wrong remediation plan binding');
      digest(r.bindingSha256);
      return r;
    },
    [sessionId, proposalId, proposalHash, triageHash],
  );
  const q = useProjectQuery('delegated-remediation:' + proposalId + ':' + triageHash, read);
  return (
    <details>
      <summary>Adaptive remediation readback</summary>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <>
          <p className="digest">{q.value.bindingSha256}</p>
          <p>Candidate paths: {q.value.plan.repairCandidatePaths.join(', ')}</p>
          <p>
            Recorded remediation actions: {q.value.plan.actions.length}. No plan change or
            source-write authority.
          </p>
        </>
      )}
    </details>
  );
}
