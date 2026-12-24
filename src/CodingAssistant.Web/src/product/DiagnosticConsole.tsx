import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from 'react';
import { useProjectDisplay, useProjectRecord, useProjectScope } from './scope';
import { readTeam } from './TeamPanel';
import { readAssignments, readRun } from './Engineering';
import { roleAssignments, currentMessages, floorRoles, type FloorRole } from './floorModel';
import { useFloor } from './FloorWorkspace';
import { stageTitle, statusTitle } from './journeyPresentation';
import type { JourneyState } from './journeyModel';
import type { ActivityState } from './activity';
import type { Activity, Destination } from './model';
import {
  diagnosticReport,
  roleDisplayName,
  stationReading,
  stationsReadable,
  streamFilters,
  streamMatches,
  type StationReading,
  type StreamFilter,
} from './diagnosticsModel';
import type { ProductSchemas } from './generated/product.generated';

type Status = ProductSchemas['StatusView'];

/** The journey the pages are displaying, published once so the console never derives a
 * second, possibly different, authority for the same saved state. */
type ConsoleFacts = { journey: JourneyState | null };
type ConsoleContextValue = ConsoleFacts & { publish: (journey: JourneyState) => void };
const ConsoleContext = createContext<ConsoleContextValue | null>(null);
export function ConsoleScope({ children }: { children: ReactNode }) {
  const [journey, setJourney] = useState<JourneyState | null>(null);
  const held = useRef<string>('');
  const publish = useCallback((next: JourneyState) => {
    const encoded = JSON.stringify(next);
    if (encoded === held.current) return;
    held.current = encoded;
    setJourney(next);
  }, []);
  const value = useMemo(() => ({ journey, publish }), [journey, publish]);
  return <ConsoleContext.Provider value={value}>{children}</ConsoleContext.Provider>;
}
/** Pages call this with the journey they are showing. It starts no read and no work. */
export function usePublishConsoleJourney(journey: JourneyState) {
  const context = useContext(ConsoleContext);
  const publish = context?.publish;
  useEffect(() => {
    publish?.(journey);
  }, [publish, journey]);
}
function useConsoleFacts(): ConsoleFacts {
  return useContext(ConsoleContext) ?? { journey: null };
}

/** The one derivation of role state, shared by the Overview map and the console so the
 * two can never disagree. Every read key is already in use by the pages. */
export function useRoleReadings(activity: ActivityState, journey: JourneyState | null) {
  const { projectId } = useProjectScope();
  const run = useProjectDisplay('latest-run', readRun);
  const team = useProjectDisplay('team', readTeam);
  const assignments = useProjectDisplay('engineering-messages:0', readAssignments, !!run.value);
  const readable =
    stationsReadable(
      activity.status,
      activity.projectId === projectId && !run.loading && !run.error,
    ) &&
    !!journey &&
    !!team.value;
  const messages =
    !assignments.loading && !assignments.error
      ? currentMessages(run.value ?? null, assignments.value ?? [])
      : [];
  const readings = new Map<FloorRole, StationReading>();
  for (const role of floorRoles) {
    const saved = team.value?.find((r) => r.role === role);
    readings.set(
      role,
      journey
        ? stationReading(
            role,
            {
              activeLeases: saved?.leases.filter((l) => l.state === 'Active').length ?? 0,
              recordedLeases: saved?.leases.length ?? 0,
              assignments: roleAssignments(run.value ?? null, messages, role).map((t) => t.title),
            },
            { stage: journey.stage, status: journey.status, role: journey.role },
            readable,
          )
        : { state: 'UNAVAILABLE', detail: 'Readback unavailable' },
    );
  }
  const model = (role: FloorRole) =>
    team.value?.find((r) => r.role === role)?.model ?? 'Model unavailable';
  return { readings, model, run, team, readable };
}

type Selection = ReturnType<typeof useFloor>['selection'];
/** Names the selected object without quoting any of its saved content. */
function selectionLabel(selection: Selection): string | null {
  if (!selection) return null;
  if (selection.kind === 'role') return 'Role · ' + roleDisplayName[selection.role];
  if (selection.kind === 'event') return 'Event · #' + selection.event.sequence;
  if (selection.kind === 'handoff')
    return (
      (selection.proposal ? 'Proposal · #' : 'Handoff · #') +
      selection.message.sequence +
      ' · ' +
      selection.message.fromAgent +
      ' → ' +
      selection.message.toAgent
    );
  if (selection.kind === 'task') return 'Task · ' + selection.snapshot.task.id;
  return 'Plan item · ' + selection.taskId;
}

export function DiagnosticConsole({
  activity,
  route,
  status,
}: {
  activity: ActivityState;
  route: Destination;
  status: Status | null;
}) {
  const { projectId } = useProjectScope();
  const { selection, select } = useFloor();
  const { journey } = useConsoleFacts();
  const project = useProjectRecord();
  const { readings, model, run } = useRoleReadings(activity, journey);
  const [collapsed, setCollapsed] = useState(false);
  const [filter, setFilter] = useState<StreamFilter>('All');
  const [paused, setPaused] = useState(false);
  const [frozen, setFrozen] = useState<ActivityState | null>(null);
  const [held, setHeld] = useState<ActivityState | null>(null);
  const [follow, setFollow] = useState(true);
  const [copied, setCopied] = useState('');
  const log = useRef<HTMLDivElement>(null);

  // Pause holds the display at the events already shown; the Host keeps working and the
  // readback keeps running, so resuming reveals everything that arrived meanwhile.
  useEffect(() => {
    if (paused) setHeld((old) => old ?? activity);
    else setHeld(null);
  }, [paused, activity]);
  const displayed = frozen ?? (paused ? (held ?? activity) : activity);
  const scoped = displayed.projectId === projectId;
  const rows = scoped ? displayed.feed.events.filter((e) => streamMatches(e, filter)) : [];
  const behind = paused && held ? Math.max(0, activity.feed.cursor - held.feed.cursor) : 0;

  useEffect(() => {
    if (follow && !frozen && !paused && !collapsed && log.current)
      log.current.scrollTop = log.current.scrollHeight;
  }, [displayed.feed.cursor, filter, follow, frozen, paused, collapsed]);
  const onScroll = useCallback(() => {
    const el = log.current;
    if (el) setFollow(el.scrollHeight - el.clientHeight - el.scrollTop < 20);
  }, []);

  const copy = async () => {
    const report = diagnosticReport({
      capturedUtc: new Date().toISOString(),
      route,
      projectId,
      projectTitle: project.value?.title ?? '',
      runId: run.value?.run.id ?? null,
      runState: run.value?.run.state ?? null,
      runPhase: run.value?.run.phase ?? null,
      runModel: run.value?.run.model ?? null,
      planSha256: run.value?.run.planSha256 ?? null,
      specificationSha256: run.value?.run.specificationSha256 ?? null,
      architectureSha256: run.value?.run.architectureSha256 ?? null,
      stage: journey ? stageTitle[journey.stage] + ' (' + journey.stage + ')' : '—',
      status: journey ? statusTitle[journey.status] + ' (' + journey.status + ')' : '—',
      activeRole: journey?.role ?? '—',
      hostLocalOnly: status?.localOnly ?? true,
      hostExecutionEnabled: status?.executionEnabled ?? false,
      connection: displayed === activity ? activity.status : 'Held display · ' + activity.status,
      checkedUtc: displayed.checkedUtc,
      omitted: displayed.feed.omitted,
      frozen: !!frozen,
      paused,
      filter,
      selection: selectionLabel(selection),
      roles: floorRoles.map((role) => ({
        role: roleDisplayName[role],
        state: readings.get(role)?.state ?? 'UNAVAILABLE',
        detail: readings.get(role)?.detail ?? '',
        model: model(role),
      })),
      events: rows,
    });
    try {
      await navigator.clipboard.writeText(report);
      setCopied('Diagnostics copied to the clipboard.');
    } catch {
      setCopied('The browser refused clipboard access. Nothing was copied.');
    }
  };

  const connection = frozen
    ? 'FROZEN'
    : paused
      ? 'PAUSED'
      : activity.status === 'Live'
        ? 'LIVE'
        : activity.status === 'Degraded'
          ? 'DEGRADED'
          : activity.status === 'Stale'
            ? 'STALE'
            : activity.status.toUpperCase();

  return (
    <section
      className="dx-console"
      data-collapsed={collapsed}
      aria-label="Diagnostic console"
      data-connection={connection}
    >
      <div className="dx-head">
        <h2>
          <button
            className="dx-collapse"
            aria-expanded={!collapsed}
            onClick={() => setCollapsed((v) => !v)}
          >
            <span aria-hidden="true">{collapsed ? '▸' : '▾'}</span> Diagnostics
          </button>
        </h2>
        <span className="dx-link" role="status">
          {connection}
        </span>
      </div>
      <div className="dx-body" hidden={collapsed}>
        <section className="dx-block" aria-label="Current state">
          <h3>Current state</h3>
          <dl className="dx-state">
            <dt>Project</dt>
            <dd>{project.value?.title ?? (projectId ? 'Reading…' : 'None selected')}</dd>
            <dt>Project id</dt>
            <dd className="digest">{projectId || '—'}</dd>
            <dt>Route</dt>
            <dd>{route}</dd>
            <dt>Run</dt>
            <dd className="digest">{run.value?.run.id ?? '—'}</dd>
            <dt>Run state</dt>
            <dd>
              {run.value ? run.value.run.state + ' · ' + run.value.run.phase : 'No saved run'}
            </dd>
            <dt>Workflow</dt>
            <dd>{journey ? stageTitle[journey.stage] : 'Reading…'}</dd>
            <dt>Workflow state</dt>
            <dd>{journey ? statusTitle[journey.status] : '—'}</dd>
            <dt>Active role</dt>
            <dd>{journey?.role ?? '—'}</dd>
            <dt>Host</dt>
            <dd>
              {status?.localOnly === false ? 'Not local-only' : 'Local-only'} ·{' '}
              {status?.executionEnabled ? 'Execution enabled' : 'Execution disabled'}
            </dd>
            <dt>Run model</dt>
            <dd>{run.value?.run.model ?? '—'}</dd>
            <dt>Last read</dt>
            <dd>
              {displayed.checkedUtc
                ? new Date(displayed.checkedUtc).toLocaleTimeString()
                : 'Not yet'}
            </dd>
          </dl>
        </section>
        <section className="dx-block" aria-label="Role states">
          <h3>Roles</h3>
          <ul className="dx-roles">
            {floorRoles.map((role) => {
              const reading = readings.get(role)!;
              return (
                <li key={role} data-state={reading.state}>
                  <button
                    aria-pressed={selection?.kind === 'role' && selection.role === role}
                    onClick={() => select({ kind: 'role', role })}
                  >
                    <span className="dx-role-name">{roleDisplayName[role]}</span>
                    <span className="dx-role-state">{reading.state}</span>
                    <small>{model(role)}</small>
                  </button>
                </li>
              );
            })}
          </ul>
        </section>
        <section className="dx-block dx-stream-block" aria-label="Event stream">
          <div className="dx-stream-head">
            <h3>Events</h3>
            <div className="dx-filters" aria-label="Event filters">
              {/* The labels name the filter, so a short visible word cannot collide with a
                  navigation destination of the same name. */}
              {streamFilters.map((f) => (
                <button
                  key={f}
                  aria-label={'Show ' + f.toLowerCase() + ' events'}
                  aria-pressed={f === filter}
                  onClick={() => setFilter(f)}
                >
                  {f}
                </button>
              ))}
            </div>
            <div className="dx-controls">
              <button
                aria-label={paused ? 'Resume the event stream' : 'Pause the event stream'}
                aria-pressed={paused}
                disabled={!!frozen}
                onClick={() => setPaused((v) => !v)}
              >
                {paused ? 'Resume' : 'Pause'}
              </button>
              <button
                aria-label={frozen ? 'Release the frozen snapshot' : 'Freeze a snapshot'}
                aria-pressed={!!frozen}
                onClick={() => setFrozen((old) => (old ? null : displayed))}
              >
                {frozen ? 'Unfreeze' : 'Freeze'}
              </button>
              <button
                aria-label="Scroll to the newest event"
                disabled={!!frozen || paused}
                onClick={() => {
                  setFollow(true);
                  if (log.current) log.current.scrollTop = log.current.scrollHeight;
                }}
              >
                Latest
              </button>
            </div>
          </div>
          {behind > 0 && (
            <p className="dx-note" role="status">
              {behind} newer event{behind === 1 ? '' : 's'} held. The Host kept working.
            </p>
          )}
          {frozen && <p className="dx-note">Frozen snapshot. Readback and Host work continue.</p>}
          <div
            className="dx-log"
            ref={log}
            onScroll={onScroll}
            role="region"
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
              <StreamRow
                key={event.sequence}
                event={event}
                onSelect={select}
                selected={selection}
              />
            ))}
          </div>
        </section>
        <section className="dx-block" aria-label="Console context">
          <h3>Selection</h3>
          <p className="dx-note">
            {selectionLabel(selection) ??
              'Nothing selected. Selecting a role, task or event here or on the page sets this context.'}
          </p>
          <div className="dx-actions">
            <button className="dx-copy" onClick={() => void copy()}>
              COPY DIAGNOSTICS
            </button>
          </div>
          <p role="status" className="dx-note">
            {copied}
          </p>
          <p className="dx-note">
            Identifiers, states, hashes and event metadata only. No prompts, model responses, source
            text, tokens or protected capture contents.
          </p>
        </section>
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
