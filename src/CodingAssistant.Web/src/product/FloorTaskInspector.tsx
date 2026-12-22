import { useState } from 'react';
import type { Run } from './engineeringModel';
import type { Plan } from './planningModel';
import { SavedFileText } from './SavedFileText';
import { taskReadbackStatus, type TaskInspection } from './floorModel';
import { TaskAtlas } from './AtlasWorkspace';
import { TaskQualityInspector } from './FloorQualityEvidence';

export function FloorTaskInspector({
  snapshot,
  latest,
  fresh,
}: {
  snapshot: TaskInspection;
  latest: Run | null;
  fresh: boolean;
}) {
  const { run, task, item, assignment, proposals, files } = snapshot;
  const [atlas, setAtlas] = useState(false),
    [quality, setQuality] = useState(false);
  return (
    <section aria-label="Selected saved task">
      <h3>{task.title}</h3>
      <p>{task.state === 'Completed' ? 'Source saved — not verified' : task.state}</p>
      <p className="muted">
        {taskReadbackStatus(snapshot, latest, fresh)}. Selection remains fixed; select the task
        again to inspect newer evidence.
      </p>
      <dl>
        <dt>Work item</dt>
        <dd>
          {task.id} · {task.ordinal + 1}
        </dd>
        <dt>Run</dt>
        <dd className="digest">{run.run.id}</dd>
        <dt>Plan revision {run.run.planRevision}</dt>
        <dd className="digest">{run.run.planSha256}</dd>
        <dt>Saved run updated</dt>
        <dd>{run.run.updatedUtc}</dd>
        <dt>Recorded assignment at selection</dt>
        <dd>
          {assignment
            ? assignment.toAgent + ' · #' + assignment.sequence
            : snapshot.assignmentsAvailable
              ? 'Not in bounded readback'
              : 'Assignment readback not available at selection'}
        </dd>
        {assignment && (
          <>
            <dt>Assignment source fingerprint</dt>
            <dd className="digest">{assignment.sourceSha256}</dd>
          </>
        )}
        {task.startedUtc && (
          <>
            <dt>Started</dt>
            <dd>{task.startedUtc}</dd>
          </>
        )}
        {task.completedUtc && (
          <>
            <dt>Completed</dt>
            <dd>{task.completedUtc}</dd>
          </>
        )}
      </dl>
      {task.summary && (
        <>
          <h4>Saved task output</h4>
          <p className="saved-text">{task.summary}</p>
        </>
      )}
      <h4>Implementation plan</h4>
      {item ? (
        <>
          <p>{snapshot.planStatus} · exact saved plan</p>
          <p>{item.description}</p>
          <p>Depends on: {item.dependsOn.join(', ') || 'None'}</p>
          <details>
            <summary>Acceptance criteria</summary>
            <ul>
              {item.acceptanceCriteria.map((c, i) => (
                <li key={i}>{c}</li>
              ))}
            </ul>
          </details>
        </>
      ) : (
        <p className="muted">
          Exact bound plan item was not available at selection. No newer plan is substituted.
        </p>
      )}
      <h4>Saved source last written by this task</h4>
      {!files.length && <p className="muted">No matching files in the selected run snapshot.</p>}
      {files.map((f) => (
        <details key={f.path}>
          <summary>{f.path}</summary>
          <SavedFileText file={f} />
        </details>
      ))}
      <details open={atlas} onToggle={(e) => setAtlas(e.currentTarget.open)}>
        <summary>Code Atlas checkpoints</summary>
        {atlas && <TaskAtlas runId={run.run.id} workItemId={task.id} />}
      </details>
      <h4>Recorded agent proposals at selection</h4>
      {proposals.map((m) => (
        <details key={m.sequence}>
          <summary>
            #{m.sequence} · {m.fromAgent} → {m.toAgent}
          </summary>
          <p>{m.kind} · proposal only</p>
          <p className="saved-text">{m.summary}</p>
          <p className="digest">Source {m.sourceSha256}</p>
          {m.leaseId && <p className="digest">Lease {m.leaseId}</p>}
          {m.messageId && <p className="digest">Message {m.messageId}</p>}
        </details>
      ))}
      {!proposals.length && (
        <p className="muted">
          {snapshot.proposalsAvailable
            ? 'No matching proposals in the bounded readback at selection.'
            : 'Proposal readback not available at selection.'}
        </p>
      )}
      <details open={quality} onToggle={(e) => setQuality(e.currentTarget.open)}>
        <summary>Independent findings, repair and rechecks</summary>
        {quality && <TaskQualityInspector snapshot={snapshot} />}
      </details>
      <p className="muted">
        Read-only snapshot. Source is inert text; no operation or approval is dispatched.
      </p>
    </section>
  );
}

export function PlanItemInspector({
  plan,
  taskId,
  latest,
  fresh,
}: {
  plan: Plan;
  taskId: string;
  latest: Plan | null;
  fresh: boolean;
}) {
  const item = plan.outline.tasks.find((t) => t.id === taskId);
  if (!item) return <p role="alert">Selected plan work item unavailable.</p>;
  return (
    <section aria-label="Selected saved plan item">
      <h3>{item.title}</h3>
      <p>{plan.effectiveStatus} at selection · planned work, not a dispatch receipt</p>
      <p className="muted">
        {!fresh
          ? 'Current plan readback unavailable'
          : latest?.planSha256 === plan.planSha256 && latest.revision === plan.revision
            ? 'Matches latest saved plan identity'
            : 'Historical plan identity'}
      </p>
      <p>{item.description}</p>
      <p>Depends on: {item.dependsOn.join(', ') || 'None'}</p>
      <h4>Acceptance criteria</h4>
      <ul>
        {item.acceptanceCriteria.map((c, i) => (
          <li key={i}>{c}</li>
        ))}
      </ul>
      <dl>
        <dt>Work item</dt>
        <dd>{item.id}</dd>
        <dt>Plan revision {plan.revision}</dt>
        <dd className="digest">{plan.planSha256}</dd>
        <dt>Specification v{plan.specificationVersion}</dt>
        <dd className="digest">{plan.specificationSha256}</dd>
        <dt>Architecture</dt>
        <dd className="digest">{plan.architectureSha256}</dd>
      </dl>
      <p className="muted">
        Selected saved plan remains fixed. Select again to inspect newer evidence.
      </p>
    </section>
  );
}
