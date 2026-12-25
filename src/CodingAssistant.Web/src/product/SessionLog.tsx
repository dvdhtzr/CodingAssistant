import { useCallback, useEffect, useRef, useState } from 'react';
import { useProjectScope } from './scope';
import { useFloor } from './FloorWorkspace';
import { useConsoleStream } from './consoleStream';
import { streamFilters } from './diagnosticsModel';
import type { Activity } from './model';

/** The session log across the foot of the shell: the saved activity ledger, nothing else.
 *
 * It draws only what the Host has already recorded and reads nothing of its own. Selecting
 * a row sets the shell's selection, which the inspector at the right then describes. */
export function SessionLog() {
  const { projectId } = useProjectScope();
  const { selection, select } = useFloor();
  const stream = useConsoleStream();
  const [collapsed, setCollapsed] = useState(false);
  const [follow, setFollow] = useState(true);
  const log = useRef<HTMLDivElement>(null);

  const cursor = stream?.displayed.feed.cursor;
  const paused = stream?.paused;
  const frozen = stream?.frozen;
  const filter = stream?.filter;
  useEffect(() => {
    if (follow && !frozen && !paused && !collapsed && log.current)
      log.current.scrollTop = log.current.scrollHeight;
  }, [cursor, filter, follow, frozen, paused, collapsed]);
  const onScroll = useCallback(() => {
    const el = log.current;
    if (el) setFollow(el.scrollHeight - el.clientHeight - el.scrollTop < 20);
  }, []);

  if (!stream)
    return (
      <section className="dx-session" aria-label="Session log">
        <p className="dx-note">Session log unavailable.</p>
      </section>
    );
  const { rows, displayed, behind, connection } = stream;

  return (
    <section
      className="dx-session"
      aria-label="Session log"
      data-connection={connection}
      data-collapsed={collapsed}
    >
      <div className="dx-session-head">
        <h2>
          <button
            className="dx-collapse"
            aria-expanded={!collapsed}
            onClick={() => setCollapsed((v) => !v)}
          >
            <span aria-hidden="true">{collapsed ? '▸' : '▾'}</span> Session log
          </button>
        </h2>
        <span className="dx-link" role="status">
          {connection}
        </span>
        <div className="dx-filters" aria-label="Event filters">
          {/* The labels name the filter, so a short visible word cannot collide with a
              navigation destination of the same name. */}
          {streamFilters.map((f) => (
            <button
              key={f}
              aria-label={'Show ' + f.toLowerCase() + ' events'}
              aria-pressed={f === stream.filter}
              onClick={() => stream.setFilter(f)}
            >
              {f}
            </button>
          ))}
        </div>
        <div className="dx-controls">
          <button
            aria-label={stream.paused ? 'Resume the event stream' : 'Pause the event stream'}
            aria-pressed={stream.paused}
            disabled={stream.frozen}
            onClick={() => stream.setPaused(!stream.paused)}
          >
            {stream.paused ? 'Resume' : 'Pause'}
          </button>
          <button
            aria-label={stream.frozen ? 'Release the frozen snapshot' : 'Freeze a snapshot'}
            aria-pressed={stream.frozen}
            onClick={stream.toggleFrozen}
          >
            {stream.frozen ? 'Unfreeze' : 'Freeze'}
          </button>
          <button
            aria-label="Scroll to the newest event"
            disabled={stream.frozen || stream.paused}
            onClick={() => {
              setFollow(true);
              if (log.current) log.current.scrollTop = log.current.scrollHeight;
            }}
          >
            Latest
          </button>
        </div>
      </div>
      <div className="dx-session-body" hidden={collapsed}>
        {behind > 0 && (
          <p className="dx-note" role="status">
            {behind} newer event{behind === 1 ? '' : 's'} held. The Host kept working.
          </p>
        )}
        {stream.frozen && (
          <p className="dx-note">Frozen snapshot. Readback and Host work continue.</p>
        )}
        {/* A log, not a plain region: new rows arrive at the end in time order and older
            ones fall off, which is what the role is for, and a reader can jump to it.
            It speaks only while the stream is actually live, so Pause and Freeze stop the
            announcements as well as the display — the one control governs both. */}
        <div
          className="dx-log"
          ref={log}
          onScroll={onScroll}
          role="log"
          aria-live={stream.paused || stream.frozen ? 'off' : 'polite'}
          aria-label="Saved activity events"
          tabIndex={0}
        >
          {displayed.feed.omitted > 0 && (
            <p className="dx-note">
              {displayed.feed.omitted} earlier event
              {displayed.feed.omitted === 1 ? '' : 's'} retained in Host history.
            </p>
          )}
          {!rows.length && (
            <p className="dx-note">
              {!projectId
                ? 'Select a project.'
                : displayed.checkedUtc
                  ? 'No matching saved events.'
                  : 'Waiting for saved activity.'}
            </p>
          )}
          {rows.map((event) => (
            <StreamRow key={event.sequence} event={event} onSelect={select} selected={selection} />
          ))}
        </div>
      </div>
    </section>
  );
}

function StreamRow({
  event,
  onSelect,
  selected,
}: {
  event: Activity;
  onSelect: ReturnType<typeof useFloor>['select'];
  selected: ReturnType<typeof useFloor>['selection'];
}) {
  return (
    <button
      className="dx-event"
      data-category={event.category}
      aria-pressed={selected?.kind === 'event' && selected.event.sequence === event.sequence}
      onClick={() => onSelect({ kind: 'event', event })}
    >
      <time dateTime={event.createdUtc}>{new Date(event.createdUtc).toLocaleTimeString()}</time>
      <b>{event.actor}</b>
      <span>{event.label}</span>
      <small>#{event.sequence}</small>
    </button>
  );
}
