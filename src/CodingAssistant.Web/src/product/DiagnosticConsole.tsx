import {
  createContext,
  Fragment,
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
import { useConsoleStream } from './consoleStream';
import { stageTitle, statusTitle } from './journeyPresentation';
import type { JourneyState } from './journeyModel';
import type { ActivityState } from './activity';
import { isKnowledgeActivity, type Destination } from './model';
import {
  diagnosticReport,
  knowledgeSummary,
  roleDisplayName,
  stationReading,
  stationsReadable,
  type StationReading,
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
  // Identifiers and states only: a node's own words stay on the page and out of the
  // copied diagnostic block.
  if (selection.kind === 'flow')
    return selection.page + ' · ' + selection.node.kind + ' · ' + selection.node.state;
  return 'Plan item · ' + selection.taskId;
}

/** The rows the inspector is showing for the selected object, for the copied block.
 *
 * This mirrors what FlowSelection and RoleSelection draw rather than reaching for
 * anything of its own: the copied block says what is on screen and no more. Objects the
 * inspector describes through the floor panel instead contribute no rows here, so the
 * block never gains detail the reader cannot see beside it.
 *
 * The node's own title is carried because a kind and a state alone do not say which
 * object a report is about. It is an identifier, path or recorded name the page already
 * drew; prose from a model or a source file never reaches a node, which the canary
 * tests in page-flows.test.ts hold to. */
function selectionFacts(
  selection: Selection,
  readings: Map<FloorRole, { state: string; detail: string }>,
  model: (role: FloorRole) => string,
): { label: string; value: string }[] {
  if (!selection) return [];
  if (selection.kind === 'flow') {
    const { node, page } = selection;
    const rows = [
      { label: 'Page', value: page },
      { label: 'Object', value: node.title },
      { label: 'Kind', value: node.kind },
      { label: 'State', value: node.state },
    ];
    if (!node.facts?.length && node.detail) rows.push({ label: 'Recorded', value: node.detail });
    if (!node.facts?.length && node.meta) rows.push({ label: 'Reference', value: node.meta });
    for (const fact of node.facts ?? []) rows.push({ label: fact.label, value: fact.value });
    return rows;
  }
  if (selection.kind === 'role') {
    const reading = readings.get(selection.role);
    const rows = [
      { label: 'Role', value: roleDisplayName[selection.role] },
      { label: 'Recorded as', value: selection.role },
      { label: 'State', value: reading?.state ?? 'UNAVAILABLE' },
    ];
    if (reading?.detail) rows.push({ label: 'Reading', value: reading.detail });
    rows.push({ label: 'Model', value: model(selection.role) });
    rows.push({
      label: 'Talks to',
      value:
        selection.role === 'ProductOwner' ? 'Every role; it is the hub' : 'The Product Owner only',
    });
    return rows;
  }
  return [];
}

/** What the inspector says about a node selected on a page's flow canvas.
 *
 * Every line here is already drawn on the canvas; selecting a node moves it into the
 * inspector rather than fetching anything, so this cannot reach saved content that the
 * page itself is not showing. */
function FlowSelection({ selection }: { selection: Extract<Selection, { kind: 'flow' }> }) {
  const { node, page } = selection;
  return (
    <dl className="dx-state" aria-label="Selected node">
      <dt>PAGE</dt>
      <dd>{page}</dd>
      <dt>OBJECT</dt>
      <dd>{node.title}</dd>
      <dt>KIND</dt>
      <dd>{node.kind}</dd>
      <dt>STATE</dt>
      <dd>{node.state}</dd>
      {/* What the node itself drew, for an object whose page derived nothing fuller.
          Where there are saved facts they say the same thing and more, so these two
          summary lines give way to them rather than repeating them. */}
      {!node.facts?.length && node.detail && (
        <>
          <dt>RECORDED</dt>
          <dd>{node.detail}</dd>
        </>
      )}
      {!node.facts?.length && node.meta && (
        <>
          <dt>REFERENCE</dt>
          <dd>{node.meta}</dd>
        </>
      )}
      {/* The saved detail the page derived for this object: identifiers, states, hashes,
          counts and timestamps. A long value wraps rather than being cut off. */}
      {(node.facts ?? []).map((fact) => (
        <Fragment key={fact.label}>
          <dt>{fact.label}</dt>
          <dd className={/sha256|digest|\bid\b/i.test(fact.label) ? 'digest' : undefined}>
            {fact.value}
          </dd>
        </Fragment>
      ))}
    </dl>
  );
}

/** What the inspector says about a role, wherever one is selected.
 *
 * It reports the reading the inspector already has for that role, so every page can
 * describe a selected role without reading anything of its own. */
function RoleSelection({
  role,
  reading,
  model,
}: {
  role: FloorRole;
  reading: { state: string; detail: string } | undefined;
  model: string;
}) {
  return (
    <dl className="dx-state" aria-label="Selected role">
      <dt>ROLE</dt>
      <dd>{roleDisplayName[role]}</dd>
      <dt>RECORDED AS</dt>
      <dd>{role}</dd>
      <dt>STATE</dt>
      <dd>{reading?.state ?? 'UNAVAILABLE'}</dd>
      {reading?.detail && (
        <>
          <dt>READING</dt>
          <dd>{reading.detail}</dd>
        </>
      )}
      <dt>MODEL</dt>
      <dd>{model}</dd>
      <dt>TALKS TO</dt>
      <dd>{role === 'ProductOwner' ? 'Every role; it is the hub' : 'The Product Owner only'}</dd>
    </dl>
  );
}

/** The inspector at the right of the shell: what is selected, and the saved state behind
 * it. The event stream itself lives in the session log at the foot of the shell; both read
 * one shared display state, so they can never disagree about what is on screen. */
export function DiagnosticConsole({
  activity,
  route,
  status,
  detail,
}: {
  activity: ActivityState;
  route: Destination;
  status: Status | null;
  /** Fuller evidence for the selected object, where the route has it to give. It belongs
   * with the selection, inside this one inspector, rather than in a second one. */
  detail?: ReactNode;
}) {
  const { projectId } = useProjectScope();
  const { selection, select } = useFloor();
  const { journey } = useConsoleFacts();
  const project = useProjectRecord();
  const { readings, model, run } = useRoleReadings(activity, journey);
  const stream = useConsoleStream();
  const [collapsed, setCollapsed] = useState(false);
  const [copied, setCopied] = useState('');

  const displayed = stream?.displayed ?? activity;
  const connection = stream?.connection ?? activity.status.toUpperCase();

  const copy = async () => {
    const report = diagnosticReport({
      capturedUtc: new Date().toISOString(),
      route,
      projectId,
      projectTitle: project.value?.title ?? '',
      projectObjective: project.value?.objective ?? null,
      runId: run.value?.run.id ?? null,
      runState: run.value?.run.state ?? null,
      runPhase: run.value?.run.phase ?? null,
      runErrorCode: run.value?.run.errorCode ?? null,
      runModel: run.value?.run.model ?? null,
      runCreatedUtc: run.value?.run.createdUtc ?? null,
      runUpdatedUtc: run.value?.run.updatedUtc ?? null,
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
      frozen: !!stream?.frozen,
      paused: !!stream?.paused,
      filter: stream?.filter ?? 'All',
      selection: selectionLabel(selection),
      selectionFacts: selectionFacts(selection, readings, model),
      tasks:
        run.value?.tasks.map((task) => ({
          ordinal: Number(task.ordinal),
          id: task.id,
          title: task.title,
          state: task.state,
          summary: task.summary ?? null,
          startedUtc: task.startedUtc ?? null,
          completedUtc: task.completedUtc ?? null,
        })) ?? [],
      runEvents:
        run.value?.events.map((event) => ({
          sequence: Number(event.sequence),
          kind: event.kind,
          detail: event.detail,
          createdUtc: event.createdUtc,
        })) ?? [],
      roles: floorRoles.map((role) => ({
        role: roleDisplayName[role],
        state: readings.get(role)?.state ?? 'UNAVAILABLE',
        detail: readings.get(role)?.detail ?? '',
        model: model(role),
      })),
      knowledgeEvents: displayed.feed.events
        .filter((event) => isKnowledgeActivity(event.kind))
        .slice(-50)
        .map((event) => ({
          sequence: event.sequence,
          kind: event.kind,
          referenceType: event.referenceType ?? null,
          referenceId: event.referenceId ?? null,
          createdUtc: event.createdUtc,
          knowledge: event.knowledge,
        })),
      events: stream?.rows ?? [],
    });
    try {
      await navigator.clipboard.writeText(report);
      setCopied('Diagnostics copied to the clipboard.');
    } catch {
      setCopied('The browser refused clipboard access. Nothing was copied.');
    }
  };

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
            <span aria-hidden="true">{collapsed ? '▸' : '▾'}</span> Inspector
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
        <section className="dx-block" aria-label="Knowledge diagnostics">
          <h3>Knowledge diagnostics</h3>
          {displayed.feed.events.some((event) => isKnowledgeActivity(event.kind)) ? (
            <ul>
              {displayed.feed.events
                .filter((event) => isKnowledgeActivity(event.kind))
                .slice(-8)
                .map((event) => (
                  <li key={event.sequence}>
                    #{event.sequence} · {event.kind} · {event.referenceType ?? 'no reference'}
                    {event.knowledge && knowledgeSummary(event.knowledge)
                      ? ' · ' + knowledgeSummary(event.knowledge)
                      : ''}
                  </li>
                ))}
            </ul>
          ) : (
            <p>No host-recorded knowledge diagnostics in the current readback.</p>
          )}
          <p>Copy Diagnostics includes only bounded knowledge event metadata.</p>
        </section>
        <section className="dx-block" aria-label="Console context">
          <h3>Selection</h3>
          <p className="dx-note">
            {selectionLabel(selection) ??
              'Nothing selected. Selecting a role, task or event here, on the page or in the session log sets this context.'}
          </p>
          {selection?.kind === 'flow' && <FlowSelection selection={selection} />}
          {selection?.kind === 'role' && (
            <RoleSelection
              role={selection.role}
              reading={readings.get(selection.role)}
              model={model(selection.role)}
            />
          )}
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
        {/* Fuller evidence for the selection, below the controls so they stay in reach. */}
        {detail}
      </div>
    </section>
  );
}
