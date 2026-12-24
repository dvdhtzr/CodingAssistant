import { FlowCanvas, FlowSummary } from './FlowCanvas.tsx';
import { engineeringFlow } from './pageFlows.ts';
import { useFloor } from './FloorWorkspace.tsx';
import type { JourneyState } from './journeyModel';
import { useState, useCallback, type ReactNode } from 'react';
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
  type Run,
} from './engineeringModel';
import { record, type Plan } from './planningModel';
import { DelegationAndCollaboration, readSession } from './TeamAuthorization';
import { engineeringStep, taskState, written } from './engineeringStep';
import { StepCard, reveal, type Option } from './NextStep';
import { closeSession } from './repairActions';
import { refusal } from './reviewFlowModel';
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
      <h3>{agent ? 'Messages between the team members' : 'Which task went to whom'}</h3>
      <p className="muted">
        {agent
          ? 'These are saved proposals. They start nothing by themselves.'
          : 'What was handed out, and when it was finished.'}
      </p>
      <label className="choice-row">
        <input type="checkbox" checked={onlyRun} onChange={(e) => setOnlyRun(e.target.checked)} />
        Only for the code on this page
      </label>
      {q.error && <p role="alert">{q.error}</p>}
      {q.loading && <p role="status">Reading the saved messages…</p>}
      {!visible.length && q.value && <p>Nothing here.</p>}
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
          Back to the first ones
        </button>
        <button
          disabled={q.loading || !!q.error || !q.value?.length}
          onClick={() => setAfter(q.value!.at(-1)!.sequence)}
        >
          Show the next ones
        </button>
        <button onClick={q.reload}>Refresh</button>
      </div>
      <p className="muted">This shows one part of the list at a time, from number {after + 1}.</p>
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
        <h3>Task board</h3>
        <button onClick={() => setFreeze((old) => (old ? null : run))}>
          {freeze ? 'Show live updates again' : 'Hold this view'}
        </button>
      </div>
      {freeze && (
        <p className="muted">
          This is how it was at {new Date(freeze.run.updatedUtc).toLocaleString()}. The work itself
          goes on.
        </p>
      )}
      {!linked && (
        <p className="error">This code was written for another plan than the approved one.</p>
      )}
      <div className="task-board">
        {['Pending', 'Running', 'Completed', 'Failed', 'Interrupted'].map((state) => (
          <section className="task-column" key={state}>
            <h4>{taskState(state)}</h4>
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
                        Given to: {assignment.toAgent} · #{assignment.sequence}
                      </p>
                    ) : (
                      <p className="muted">No assignment on this page.</p>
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
        <p role="alert">The assignments could not be read. The task states are correct.</p>
      )}
      <p className="muted">Written means that the code is saved. It has not been tested.</p>
    </section>
  );
}

function TaskProgress({ run }: { run: Run }) {
  return (
    <>
      <p role="status">
        <strong>
          {written(run)} of {run.tasks.length} tasks written
        </strong>
      </p>
      <ol className="step-tasks">
        {run.tasks.map((t) => (
          <li key={t.id} data-state={t.state}>
            {t.title} <span className="muted">· {taskState(t.state)}</span>
          </li>
        ))}
      </ol>
    </>
  );
}

export function Engineering({
  journey,
  shownJourney,
  onBusy,
  onQuality,
  onPlanning,
  onTeam,
  onFloor,
  onKnowledge,
  onInspectTask,
  manualDispatchBlocked = false,
  coordinationOwned = false,
}: {
  onInspectTask?: (snapshot: TaskInspection) => void;
  manualDispatchBlocked?: boolean;
  /** An approved coordination controls the work, so the owner starts nothing by hand here. */
  coordinationOwned?: boolean;
  journey: JourneyState;
  /** The last settled journey, for wording only. */
  shownJourney: JourneyState;
  onBusy: (busy: boolean) => void;
  onQuality: () => void;
  onPlanning: () => void;
  onTeam: () => void;
  onFloor: () => void;
  onKnowledge?: () => void;
}) {
  const latest = useProjectQuery('latest-run', readRun),
    planning = useProjectQuery('implementation-plan', readPlan),
    talk = useProjectQuery('collaboration', readSession);
  // Writing everything again is a separate step. It counts only for the run that was on screen.
  const [again, setAgain] = useState<string | null>(null);
  const action = useOwnerAction(onBusy, () => {
    latest.reload();
    planning.reload();
    talk.reload();
  });
  const readback = (s: AbortSignal) =>
    Promise.all([
      readRun(action.client, action.projectId, s),
      readPlan(action.client, action.projectId, s),
    ]);
  const run = latest.value,
    plan = planning.value?.plan ?? null;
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
  const { selection, select } = useFloor();
  // The canvas is a projection of the same readback this page already holds.
  const flow = engineeringFlow(run, !readError);
  // While the project is read again the last known step stays in place, but it starts nothing.
  const settled = !['waiting', 'uncertain'].includes(journey.status);
  const canWrite = settled && !disabled && !manualDispatchBlocked && approved && !active;
  // No saved run is an answer too, so only the first read counts as reading.
  const reading = (!latest.value && latest.loading && !latest.last) || !planning.value;
  const unread = readError && !planning.value;
  const step = unread
    ? {
        target: 'refresh' as const,
        title: 'Refresh the saved state',
        body: 'The saved plan or code could not be read.',
      }
    : reading
      ? { target: null, title: 'Reading the saved project', body: 'One moment.' }
      : engineeringStep(shownJourney, run, plan, approved, coordinationOwned);
  const restart =
    !!again && again === run?.run.id && ['quality', 'resume'].includes(step.target ?? '');

  function stop() {
    if (disabled || !active || !run) return;
    const runId = run.run.id;
    void action.run(
      async (s) =>
        runView(
          await action.client.engineering('V9CancelEngineering', action.projectId, s, {
            path: { runId },
          }),
          action.projectId,
          runId,
        ),
      readback,
    );
  }
  function write(resume: boolean) {
    if (!canWrite || !plan || (resume && !resumable(run, plan))) return;
    const exact = plan;
    const resumeRunId = resume ? run!.run.id : null;
    let admitted: string | null = null;
    setAgain(null);
    void action.run(
      async (s) => {
        const saved = runView(
          await action.client.engineering('V9StartEngineering', action.projectId, s, {
            body: {
              planRevision: exact.revision,
              planSha256: exact.planSha256,
              resumeRunId,
            },
          }),
          action.projectId,
        );
        admitted = saved.run.id;
      },
      readback,
      ([fresh, freshPlanning]) =>
        !!admitted &&
        !!fresh &&
        fresh.run.id === admitted &&
        fresh.run.planSha256 === exact.planSha256 &&
        fresh.run.planRevision === exact.revision &&
        boundRun(fresh, freshPlanning.plan),
    );
  }
  const refresh = (
    <button disabled={action.busy} onClick={() => void action.reconcile(readback)}>
      Refresh saved state
    </button>
  );
  const readPlanOption: Option = {
    label: 'Read the plan again',
    note: 'Shows every task and how it will be checked.',
    run: onPlanning,
  };
  const watch: Option = {
    label: 'Watch the team at work',
    note: 'Opens the Engineering Floor.',
    run: onFloor,
  };
  const reviews: Option = {
    label: 'Go to the reviews',
    note: 'Opens Quality & Delivery.',
    run: onQuality,
  };
  const rewrite: Option = {
    label: 'Write all the code again',
    note: 'Starts at the first task. You can still go back.',
    disabled: !canWrite,
    run: () => setAgain(run!.run.id),
  };
  const knowledge: Option[] = onKnowledge
    ? [
        {
          label: 'Give the engineer background knowledge first',
          note: 'Optional. It does not change the plan.',
          run: onKnowledge,
        },
      ]
    : [];
  const stopOption: Option = {
    label: 'Stop writing',
    note: 'The finished tasks stay saved.',
    disabled,
    run: stop,
  };
  const options: Option[] = restart
    ? [{ label: 'Go back', note: 'Keep the code as it is.', run: () => setAgain(null) }]
    : step.target === 'running'
      ? [stopOption, watch]
      : step.target === 'start'
        ? [readPlanOption, ...knowledge]
        : step.target === 'again'
          ? [readPlanOption, ...knowledge]
          : step.target === 'resume'
            ? [rewrite, readPlanOption]
            : step.target === 'session'
              ? [
                  { ...reviews, note: 'Leaves the talk open.' },
                  {
                    label: 'Look at the talk',
                    note: 'Opens it in the details below.',
                    run: () => reveal('journey-authorization'),
                  },
                ]
              : step.target === 'quality' && run && !active
                ? [
                    {
                      label: 'Look at the tasks',
                      note: 'Opens the task board in the details below.',
                      run: () => reveal('engineering-board'),
                    },
                    rewrite,
                  ]
                : active
                  ? [watch]
                  : [];
  const approves = plan && (
    <details>
      <summary>Show exactly what this click approves</summary>
      <p>
        One run of the local Software Engineer for the approved plan, revision {plan.revision}. It
        saves code and runs nothing.
      </p>
      <p className="digest">Plan: {plan.planSha256}</p>
      {step.target === 'resume' && !restart && run && (
        <p className="digest">Goes on from: {run.run.id}</p>
      )}
    </details>
  );
  return (
    <section className="quality engineering-workroom">
      <div className="section-heading">
        <h2>Engineering</h2>
        {step.target !== 'refresh' && refresh}
      </div>
      {readError && (
        <p role="alert" className="error">
          {readError} Nothing can be started until it is read.
        </p>
      )}
      {action.error && (
        <p role="alert" className="error">
          {refusal(action.error)}
        </p>
      )}
      <FlowCanvas
        flow={flow}
        label="Engineering flow"
        selectedId={selection?.kind === 'flow' ? selection.node.id : null}
        onSelect={(node) => select({ kind: 'flow', node, page: 'Engineering' })}
        footer="Task order is the order the run recorded. No dependency graph is saved."
      />
      <FlowSummary flow={flow} label="Engineering flow" />
      <StepCard
        id="journey-engineering"
        eyebrow={restart ? 'Your choice' : 'Next step'}
        title={restart ? 'Write all the code again?' : step.title}
        body={
          restart
            ? 'The Software Engineer starts at the first task of the approved plan. The code you have stays saved, but it is no longer the current code. The reviews and repairs start again on the new code.'
            : step.body
        }
        options={options}
      >
        {!restart && step.why && (
          <p className="flow-advice" role="status">
            {step.why}
          </p>
        )}
        {run && ['running', 'resume'].includes(step.target ?? '') && !restart && (
          <TaskProgress run={run} />
        )}
        {(restart || step.target === 'start' || step.target === 'again') && (
          <button className="primary" disabled={!canWrite} onClick={() => write(false)}>
            {restart ? 'Write all the code again' : 'Write the code'}
          </button>
        )}
        {!restart && step.target === 'resume' && (
          <button className="primary" disabled={!canWrite} onClick={() => write(true)}>
            Go on writing
          </button>
        )}
        {!restart && step.target === 'plan' && (
          <button className="primary" disabled={action.busy} onClick={onPlanning}>
            Go to the plan
          </button>
        )}
        {!restart && step.target === 'team' && (
          <button className="primary" disabled={action.busy} onClick={onTeam}>
            Go to Team
          </button>
        )}
        {!restart && step.target === 'quality' && (
          <button className="primary" disabled={action.busy} onClick={onQuality}>
            Go to Quality & Delivery
          </button>
        )}
        {!restart && step.target === 'session' && (
          <button
            className="primary"
            disabled={!settled || disabled || talk.loading || !!talk.error || !talk.value}
            onClick={() => {
              const shown = talk.value;
              if (shown)
                void action.run(
                  (s) => closeSession(action.client, action.projectId, s, shown),
                  readback,
                );
            }}
          >
            Close the talk
          </button>
        )}
        {step.target === 'refresh' && refresh}
        {(restart || ['start', 'again', 'resume'].includes(step.target ?? '')) && approves}
      </StepCard>
      <details className="quality-fold quality-details">
        <summary>
          Details <small>Tasks, history, messages and team permissions</small>
        </summary>
        {run ? (
          <>
            <section id="engineering-board" tabIndex={-1}>
              <TaskBoard
                key={run.run.id}
                run={run}
                plan={plan}
                planRead={!planning.loading && !planning.error ? planning.value : null}
                onInspectTask={onInspectTask}
              />
            </section>
            <details className="quality-fold">
              <summary>
                What happened, in order <small>{run.events.length} saved events</small>
              </summary>
              {run.events.slice(-100).map((e) => (
                <article className="message" key={e.sequence}>
                  <strong>
                    #{e.sequence} · {e.kind}
                  </strong>
                  <p>{e.detail}</p>
                  <small>{new Date(e.createdUtc).toLocaleString()}</small>
                </article>
              ))}
              {run.events.length > 100 && <p>These are the latest 100 events.</p>}
            </details>
            <Fold title="Messages" note="Assignments and proposals between the team members">
              <MessageHistory key={'engineering-' + run.run.id} run={run} agent={false} />
              <MessageHistory key={'agents-' + run.run.id} run={run} agent />
            </Fold>
            <details className="quality-fold">
              <summary>
                Technical details of this run <small>Model, state and fingerprints</small>
              </summary>
              <p>
                {run.run.state} · {run.run.phase} · {run.run.model} · last saved{' '}
                {new Date(run.run.updatedUtc).toLocaleString()}
              </p>
              <p className="digest">Run: {run.run.id}</p>
              <p className="digest">Plan: {run.run.planSha256}</p>
              {run.run.errorCode && <p className="digest">Saved reason: {run.run.errorCode}</p>}
            </details>
          </>
        ) : (
          <p className="muted">There is no code yet.</p>
        )}
        <details className="quality-fold">
          <summary>
            What the team may do on its own{' '}
            <small>Optional. The normal steps do not need it.</small>
          </summary>
          <DelegationAndCollaboration onBusy={onBusy} plan={approved ? plan : null} run={run} />
        </details>
      </details>
    </section>
  );
}
/** Reads its content only once it is opened. */
function Fold({ title, note, children }: { title: string; note: string; children: ReactNode }) {
  const [open, setOpen] = useState(false);
  return (
    <details className="quality-fold" onToggle={(e) => setOpen(e.currentTarget.open)}>
      <summary>
        {title} <small>{note}</small>
      </summary>
      {open && children}
    </details>
  );
}
