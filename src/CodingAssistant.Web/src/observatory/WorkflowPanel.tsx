import { useMemo, useState } from 'react';
import {
  workflowActors,
  workflowProjection,
  type WorkflowMode,
  type WorkflowRecord,
} from './workflow';
import type { ActivityEvent } from './observation';
import type { ObservationSnapshot } from './useObservations';

const actorName = (id: string) => workflowActors.find(([actor]) => actor === id)?.[1] ?? 'Unknown';
const modes: readonly [WorkflowMode, string][] = [
  ['timeline', 'Timeline'],
  ['flow', 'Flow diagram'],
  ['sequence', 'Sequence diagram'],
];
const pageSize = 100;

export function WorkflowPanel({
  projectId,
  snapshot,
  selected,
  onSelect,
  mode,
  onMode,
  onFreeze,
}: {
  projectId: string;
  snapshot: ObservationSnapshot;
  selected: ActivityEvent | null;
  onSelect: (event: ActivityEvent) => void;
  mode: WorkflowMode;
  onMode: (mode: WorkflowMode) => void;
  onFreeze: () => void;
}) {
  const [actor, setActor] = useState('');
  const [page, setPage] = useState(0);
  const projected = useMemo(
    () => workflowProjection(projectId, snapshot.projectId, snapshot.feed.events, snapshot.links),
    [projectId, snapshot.projectId, snapshot.feed.events, snapshot.links],
  );
  const matches = useMemo(
    () =>
      projected.records.filter(
        (record) => !actor || record.event.actor === actor || record.edge?.to === actor,
      ),
    [projected, actor],
  );
  const maxPage = Math.max(0, Math.ceil(matches.length / pageSize) - 1);
  const currentPage = Math.min(page, maxPage);
  const end = matches.length - currentPage * pageSize;
  // A common bounded chronological page; switching visualization never changes selection.
  const shown = matches.slice(Math.max(0, end - pageSize), end);
  const recordButton = (record: WorkflowRecord) => (
    <button
      type="button"
      className={'workflow-event ' + (selected?.sequence === record.event.sequence ? 'chosen' : '')}
      aria-pressed={selected?.sequence === record.event.sequence}
      data-workflow-sequence={record.event.sequence}
      data-workflow-edge={record.edge?.classification}
      data-workflow-from={record.edge?.from}
      data-workflow-to={record.edge?.to}
      onClick={() => onSelect(record.event)}
    >
      <strong>
        #{record.event.sequence} · {record.stage ?? record.event.label}
      </strong>
      <small>
        {record.event.kind} · {record.event.origin}
      </small>
      {record.round !== null && (
        <small>
          Round {record.round} · Attempt {record.attempt}
        </small>
      )}
      {record.outcome && <small>{record.outcome}</small>}
      {record.edge && (
        <small>
          {record.edge.classification === 'recorded-proposal'
            ? 'Recorded proposal · not dispatch'
            : 'Recorded handoff'}
        </small>
      )}
    </button>
  );
  return (
    <section className="feed workflow" aria-label="Workflow Explorer">
      <div className="panel-header">
        <h2>Workflow Explorer</h2>
        <span>{matches.length} recorded events</span>
      </div>
      <div className="pagebar workflow-controls">
        {modes.map(([id, label]) => (
          <button key={id} aria-pressed={mode === id} onClick={() => onMode(id)}>
            {label}
          </button>
        ))}
        <label>
          Workflow actor{' '}
          <select
            value={actor}
            onChange={(e) => {
              setActor(e.target.value);
              setPage(0);
            }}
          >
            <option value="">All recorded actors</option>
            {workflowActors.map(([id, name]) => (
              <option key={id} value={id}>
                {name}
              </option>
            ))}
          </select>
        </label>
      </div>
      <div className="pagebar">
        <button disabled={currentPage === 0} onClick={() => setPage((n) => Math.max(0, n - 1))}>
          Newer workflow events
        </button>
        <span>
          Page {currentPage + 1} / {maxPage + 1}
        </span>
        <button
          disabled={currentPage === maxPage}
          onClick={() => {
            onFreeze();
            setPage((n) => n + 1);
          }}
        >
          Older workflow events
        </button>
        {selected && !shown.some((record) => record.event.sequence === selected.sequence) && (
          <span>Selected event #{selected.sequence} is outside this page or filter.</span>
        )}
      </div>
      <p className="notice">
        Recorded order, not inferred causation. Arrows require a persisted sender, recipient and
        reference. Proposals are not dispatch or approval; missing edges are unavailable.{' '}
        {projected.rejected > 0 && (
          <span>{projected.rejected} invalid or duplicate rows withheld.</span>
        )}
      </p>
      <div className="scroll workflow-content" aria-label={modes.find(([id]) => id === mode)?.[1]}>
        {projected.scopeUnavailable ? (
          <p className="notice">Project-scoped workflow evidence unavailable.</p>
        ) : shown.length === 0 ? (
          <p className="notice">No matching recorded workflow events.</p>
        ) : mode === 'timeline' ? (
          <ol className="workflow-timeline">
            {shown.map((record) => (
              <li key={record.event.sequence}>
                <span>
                  {actorName(record.event.actor)}
                  {record.edge ? ' → ' + actorName(record.edge.to) : ''}
                </span>
                {recordButton(record)}
              </li>
            ))}
          </ol>
        ) : mode === 'flow' ? (
          <div className="workflow-flow">
            {shown.map((record) => (
              <div
                className={
                  'workflow-flow-row ' +
                  (record.edge?.classification === 'recorded-proposal' ? 'workflow-proposal' : '')
                }
                key={record.event.sequence}
              >
                <span className="workflow-node">{actorName(record.event.actor)}</span>
                {recordButton(record)}
                {record.edge ? (
                  <>
                    <span className="workflow-arrow" aria-hidden="true">
                      →
                    </span>
                    <span className="workflow-node">{actorName(record.edge.to)}</span>
                  </>
                ) : (
                  <span className="subtle">No recorded recipient edge</span>
                )}
              </div>
            ))}
          </div>
        ) : (
          <table className="workflow-sequence">
            <caption>Chronological actor lanes · each row is one persisted event</caption>
            <thead>
              <tr>
                {workflowActors.map(([id, name]) => (
                  <th scope="col" key={id}>
                    {name}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {shown.map((record) => (
                <tr
                  key={record.event.sequence}
                  className={
                    record.edge?.classification === 'recorded-proposal' ? 'workflow-proposal' : ''
                  }
                >
                  {workflowActors.map(([id]) => (
                    <td key={id}>
                      {record.event.actor === id ? (
                        recordButton(record)
                      ) : record.edge?.to === id ? (
                        <button
                          className="workflow-recipient"
                          data-workflow-recipient={record.event.sequence}
                          aria-pressed={selected?.sequence === record.event.sequence}
                          onClick={() => onSelect(record.event)}
                        >
                          #{record.event.sequence} ·{' '}
                          {record.edge.classification === 'recorded-proposal'
                            ? 'Proposed to'
                            : 'Recipient'}
                          <small>From {actorName(record.edge.from)}</small>
                        </button>
                      ) : null}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </section>
  );
}
