import type { JourneyState } from './journeyModel';
import { useState, useCallback } from 'react';
import { type ProductClient } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import {
  latestRun,
  runView,
  boundRun,
  resumable,
  messagePage,
  matchingAssignment,
  policyView,
  nullable,
  runDiagnosis,
  type Run,
} from './engineeringModel';
import { record, type Plan } from './planningModel';
import { DelegationAndCollaboration } from './TeamAuthorization';
import { captureTask, planForRun, type TaskInspection } from './floorModel';

export const readRun = async (c: ProductClient, p: string, s: AbortSignal) =>
  latestRun(await c.engineering('V9LatestEngineering', p, s), p);
export const readPlan = (c: ProductClient, p: string, s: AbortSignal) => c.plan(p, s);
export const readAssignments = (c: ProductClient, p: string, s: AbortSignal) =>
  c
    .engineering('V9EngineeringMessages', p, s, { query: { after: 0 } })
    .then((raw) => messagePage(raw, p, false, 0));
export const readCommunications = (c: ProductClient, p: string, s: AbortSignal) =>
  c
    .engineering('V9AgentCommunications', p, s, { query: { after: 0 } })
    .then((raw) => messagePage(raw, p, true, 0));
export const readPolicy = async (c: ProductClient, p: string, s: AbortSignal) =>
  nullable(record(await c.engineering('V9Delegation', p, s)).policy, (v) => policyView(v, p));

function MessageHistory({ run, agent }: { run: Run; agent: boolean }) {
  const [after, setAfter] = useState(0);
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      messagePage(
        await c.engineering(agent ? 'V9AgentCommunications' : 'V9EngineeringMessages', p, s, {
          query: { after },
        }),
        p,
        agent,
        after,
      ),
    [agent, after],
  );
  const q = useProjectQuery((agent ? 'agent' : 'engineering') + '-messages:' + after, read);
  const [onlyRun, setOnlyRun] = useState(true);
  const visible = q.value?.filter((m) => !onlyRun || m.runId === run.run.id) ?? [];
  return (
    <section className="next-step">
      <h3>{agent ? 'Agent communications' : 'Engineering assignment history'}</h3>
      <p className="muted">
        {agent
          ? 'Saved proposals carry no dispatch or write authority.'
          : 'Saved assignment and completion metadata; no invented message text.'}
      </p>
      <label className="choice-row">
        <input type="checkbox" checked={onlyRun} onChange={(e) => setOnlyRun(e.target.checked)} />
        Current displayed run only
      </label>
      {q.error && <p role="alert">{q.error}</p>}
      {q.loading && <p role="status">Reading saved messages…</p>}
      {!visible.length && q.value && <p>No matching messages in this page.</p>}
      {visible.map((m) => (
        <details key={m.sequence}>
          <summary>
            #{m.sequence} · {m.fromAgent} → {m.toAgent} · {m.kind}
          </summary>
          <p>
            {m.workItemId} · {m.createdUtc ?? 'Timestamp unavailable'}
          </p>
          {m.summary && <p className="saved-text">{m.summary}</p>}
          <p className="digest">
            Run: {m.runId} · Source: {m.sourceSha256}
          </p>
          {m.leaseId && (
            <p className="digest">
              Lease: {m.leaseId} · Session: {m.sessionId ?? 'Not recorded'}
            </p>
          )}
          {m.assignmentSequence !== null && <p>Assignment #{m.assignmentSequence}</p>}
        </details>
      ))}
      <div className="button-row">
        <button disabled={q.loading || after === 0} onClick={() => setAfter(0)}>
          First page
        </button>
        <button
          disabled={q.loading || !!q.error || !q.value?.length}
          onClick={() => setAfter(q.value!.at(-1)!.sequence)}
        >
          Read next page
        </button>
        <button onClick={q.reload}>Refresh</button>
      </div>
      <p className="muted">
        Cursor: {after}. A bounded page is not proof of complete conversation history.
      </p>
    </section>
  );
}

function TaskBoard({
  run,
  plan,
  planRead,
  onInspectTask,
}: {
  run: Run;
  plan: Plan | null;
  planRead: Awaited<ReturnType<typeof readPlan>> | null;
  onInspectTask?: (snapshot: TaskInspection) => void;
}) {
  const q = useProjectQuery('engineering-messages:0', readAssignments);
  const communications = useProjectQuery('agent-messages:0', readCommunications, !!onInspectTask);
  const [freeze, setFreeze] = useState<Run | null>(null);
  const displayed = freeze ?? run;
  const linked = boundRun(displayed, plan);
  return (
    <section className="next-step">
      <div className="section-heading">
        <h3>Engineering board</h3>
        <button onClick={() => setFreeze((old) => (old ? null : run))}>
          {freeze ? 'Return to live readback' : 'Freeze displayed run'}
        </button>
      </div>
      {freeze && (
        <p className="muted">
          Frozen browser snapshot at {freeze.run.updatedUtc}. This does not stop Host work.
        </p>
      )}
      {!linked && <p className="error">Run is not bound to the current approved plan.</p>}
      <div className="task-board">
        {['Pending', 'Running', 'Completed', 'Failed', 'Interrupted'].map((state) => (
          <section className="task-column" key={state}>
            <h4>{state}</h4>
            {displayed.tasks
              .filter((t) => t.state === state)
              .map((task) => {
                const assignment = freeze
                  ? undefined
                  : matchingAssignment(task.id, displayed, q.value ?? []);
                const item = linked ? plan?.outline.tasks.find((t) => t.id === task.id) : undefined;
                return (
                  <article className="task-card" key={task.id}>
                    {onInspectTask ? (
                      <button
                        onClick={() => {
                          const snapshot = captureTask(
                            displayed,
                            task.id,
                            planForRun(displayed, planRead),
                            !freeze && !q.loading && !q.error ? q.value : null,
                            !freeze && !communications.loading && !communications.error
                              ? communications.value
                              : null,
                          );
                          if (snapshot) onInspectTask(snapshot);
                        }}
                      >
                        {task.title}
                      </button>
                    ) : (
                      <strong>{task.title}</strong>
                    )}
                    <small>
                      {task.id} · {task.ordinal + 1}
                    </small>
                    {assignment ? (
                      <p className="muted">
                        Recorded assignment: {assignment.toAgent} · #{assignment.sequence}
                      </p>
                    ) : (
                      <p className="muted">Assignment not in displayed evidence.</p>
                    )}
                    {item && (
                      <p className="muted">Depends on: {item.dependsOn.join(', ') || 'None'}</p>
                    )}
                    {task.summary && <p>{task.summary}</p>}
                    {item && (
                      <details>
                        <summary>Acceptance criteria</summary>
                        <ul>
                          {item.acceptanceCriteria.map((c, i) => (
                            <li key={i}>{c}</li>
                          ))}
                        </ul>
                      </details>
                    )}
                  </article>
                );
              })}
            {!displayed.tasks.some((t) => t.state === state) && <p className="muted">—</p>}
          </section>
        ))}
      </div>
      {q.error && (
        <p role="alert">Assignment readback unavailable. Task states are still saved run data.</p>
      )}
      <p className="muted">Completed means source work saved, not tests passed.</p>
    </section>
  );
}

export function Engineering({
  journey,
  onBusy,
  onQuality,
  onPlanning,
  onKnowledge,
  onAdmitted,
  onInspectTask,
  manualDispatchBlocked = false,
}: {
  onInspectTask?: (snapshot: TaskInspection) => void;
  manualDispatchBlocked?: boolean;
  journey: JourneyState;
  onBusy: (busy: boolean) => void;
  onQuality: () => void;
  onPlanning: () => void;
  onKnowledge?: () => void;
  onAdmitted: () => void;
}) {
  const latest = useProjectQuery('latest-run', readRun),
    planning = useProjectQuery('implementation-plan', readPlan);
  const [confirm, setConfirm] = useState<{ kind: 'start' | 'resume' | 'stop'; key: string } | null>(
    null,
  );
  const action = useOwnerAction(onBusy, () => {
    latest.reload();
    planning.reload();
  });
  const readback = (s: AbortSignal) =>
    Promise.all([
      readRun(action.client, action.projectId, s),
      readPlan(action.client, action.projectId, s),
    ]);
  const run = latest.value,
    plan = planning.value?.plan ?? null;
  const diagnosis = run ? runDiagnosis(run) : null;
  const readError = latest.error || planning.error;
  const disabled =
    latest.loading || planning.loading || !!readError || action.busy || action.uncertain;
  const approved =
    !!plan &&
    plan.current &&
    plan.status === 'Approved' &&
    planning.value?.architecture.readyForSourceGeneration === true &&
    planning.value.architecture.architectureSha256 === plan.architectureSha256;
  const active = run?.run.state === 'Running';
  function key(kind: 'start' | 'resume' | 'stop') {
    return kind === 'stop'
      ? (run?.run.id ?? '')
      : (plan?.planSha256 ?? '') + ':' + (run?.run.id ?? 'none') + ':' + (run?.run.state ?? 'none');
  }
  function request(kind: 'start' | 'resume' | 'stop') {
    setConfirm({ kind, key: key(kind) });
  }
  function dispatch() {
    if (
      disabled ||
      !confirm ||
      confirm.key !== key(confirm.kind) ||
      (manualDispatchBlocked && confirm.kind !== 'stop')
    )
      return;
    const kind = confirm.kind;
    setConfirm(null);
    if (kind === 'stop' && active && run)
      void action.run(
        async (s) =>
          runView(
            await action.client.engineering('V9CancelEngineering', action.projectId, s, {
              path: { runId: run.run.id },
            }),
            action.projectId,
            run.run.id,
          ),
        readback,
      );
    if (
      kind !== 'stop' &&
      approved &&
      plan &&
      !active &&
      (kind === 'start' || resumable(run, plan))
    ) {
      let admitted: string | null = null;
      void action
        .run(
          async (s) => {
            const saved = runView(
              await action.client.engineering('V9StartEngineering', action.projectId, s, {
                body: {
                  planRevision: plan.revision,
                  planSha256: plan.planSha256,
                  resumeRunId: kind === 'resume' ? run!.run.id : null,
                },
              }),
              action.projectId,
            );
            admitted = saved.run.id;
            return saved;
          },
          readback,
          ([fresh, freshPlanning]) =>
            !!admitted &&
            !!fresh &&
            fresh.run.id === admitted &&
            fresh.run.planSha256 === plan.planSha256 &&
            fresh.run.planRevision === plan.revision &&
            boundRun(fresh, freshPlanning.plan),
        )
        .then((saved) => {
          if (saved) onAdmitted();
        });
    }
  }
  return (
    <section className="engineering-workroom">
      <div className="section-heading">
        <h2>Engineering workspace</h2>
        <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
          Refresh saved engineering
        </button>
      </div>
      <p className="muted">
        Source-only engineering · no generated application is built, run or tested.
      </p>
      {readError && (
        <p role="alert" className="error">
          {readError} New admission disabled.
        </p>
      )}
      {action.error && (
        <p role="alert" className="error">
          {action.error}
        </p>
      )}
      {action.busy && <p role="status">Waiting for local Host readback…</p>}
      {approved ? (
        <p>Current approved plan · revision {plan!.revision}</p>
      ) : (
        <div className="next-step">
          <p>Engineering requires an approved current implementation plan.</p>
          <button disabled={action.busy} onClick={onPlanning}>
            Review planning
          </button>
        </div>
      )}
      {plan && (
        <details>
          <summary>Identifiers for this plan</summary>
          <code className="digest">{plan.planSha256}</code>
        </details>
      )}
      <div className="button-row" id="journey-engineering" tabIndex={-1}>
        {!manualDispatchBlocked && !run && (
          <button
            className={journey.action === 'start-source' ? 'primary' : undefined}
            disabled={disabled || !approved || active || !!confirm}
            onClick={() => request('start')}
          >
            Start source-only engineering
          </button>
        )}
        {!manualDispatchBlocked && resumable(run, plan) && (
          <button
            className={journey.action === 'resume-source' ? 'primary' : undefined}
            disabled={disabled || !!confirm}
            onClick={() => request('resume')}
          >
            Resume from saved source
          </button>
        )}
        {!manualDispatchBlocked && run && !active && (
          <details>
            <summary>Other engineering operations</summary>
            <p>
              A new source-only run is distinct from resuming retained work. Inspect saved evidence
              before choosing this operation.
            </p>
            <button
              disabled={disabled || !approved || active || !!confirm}
              onClick={() => request('start')}
            >
              Start new source-only run
            </button>
          </details>
        )}
        {active && (
          <button disabled={disabled || !!confirm} onClick={() => request('stop')}>
            Stop engineering run
          </button>
        )}
      </div>
      {confirm && (
        <div className="confirmation">
          <p>
            {confirm.kind === 'stop'
              ? 'Stop this exact run? The Host will fence late writes.'
              : confirm.kind === 'resume'
                ? 'Resume from this exact latest stopped run? The Host validates the retained prefix and source.'
                : 'Admit a new source-only run using the exact approved plan? This invokes the configured local Software Engineer. It does not permit executing generated source.'}
          </p>
          <p className="digest">{confirm.key}</p>
          <button
            className="primary"
            disabled={disabled || confirm.key !== key(confirm.kind)}
            onClick={dispatch}
          >
            Confirm {confirm.kind}
          </button>
          <button disabled={action.busy} onClick={() => setConfirm(null)}>
            Cancel
          </button>
        </div>
      )}
      {!run && !latest.loading && !latest.error && <p>No saved engineering run.</p>}
      {run && (
        <>
          <section
            className="planning-card engineering-current"
            aria-label="Current engineering work"
          >
            <h3>Current work · {run.run.state}</h3>
            <p>
              {run.tasks.filter((task) => task.state === 'Completed').length} of {run.tasks.length}{' '}
              tasks complete · {run.files.length} retained source files
            </p>
            {diagnosis ? (
              <div className="engineering-diagnosis" role="status">
                <strong>{diagnosis.title}</strong>
                <p>{diagnosis.summary}</p>
                <p>{diagnosis.nextStep}</p>
              </div>
            ) : (
              <p>
                {run.run.state === 'Generated'
                  ? 'Source was saved for independent review.'
                  : 'The local Host is retaining the current run state.'}
              </p>
            )}
            <p className="muted">Last saved {new Date(run.run.updatedUtc).toLocaleString()}</p>
            <button onClick={onQuality} disabled={action.busy}>
              Inspect source and quality
            </button>
          </section>
          <details>
            <summary>Technical run details</summary>
            <p>
              {run.run.phase} · {run.run.model}
            </p>
            <p className="digest">Run: {run.run.id}</p>
            {run.run.errorCode && <p className="digest">Saved category: {run.run.errorCode}</p>}
          </details>
          <details>
            <summary>Inspect engineering board</summary>
            <TaskBoard
              key={run.run.id}
              run={run}
              plan={plan}
              planRead={!planning.loading && !planning.error ? planning.value : null}
              onInspectTask={onInspectTask}
            />
          </details>
          <details>
            <summary>Run event timeline ({run.events.length})</summary>
            {run.events.slice(-100).map((e) => (
              <article className="message" key={e.sequence}>
                <strong>
                  #{e.sequence} · {e.kind}
                </strong>
                <p>{e.detail}</p>
                <small>{e.createdUtc}</small>
              </article>
            ))}
            {run.events.length > 100 && <p>Showing the latest 100 recorded events.</p>}
          </details>
          <details>
            <summary>Engineering assignments and agent communications</summary>
            <MessageHistory key={'engineering-' + run.run.id} run={run} agent={false} />
            <MessageHistory key={'agents-' + run.run.id} run={run} agent />
          </details>
        </>
      )}
      <details>
        <summary>Advanced team authorization, collaboration and work graph</summary>
        <DelegationAndCollaboration onBusy={onBusy} plan={approved ? plan : null} run={run} />
      </details>
      {onKnowledge && !manualDispatchBlocked && (
        <details>
          <summary>Implementation references</summary>
          <p className="muted">
            Optional saved knowledge can inform implementation without changing the approved plan or
            granting execution.
          </p>
          <button disabled={action.busy} onClick={onKnowledge}>
            Select Knowledge for implementation
          </button>
        </details>
      )}
    </section>
  );
}
