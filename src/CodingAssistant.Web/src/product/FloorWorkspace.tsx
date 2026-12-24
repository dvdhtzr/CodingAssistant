import type { FlowNode } from './flowModel.ts';
import {
  createContext,
  useContext,
  useEffect,
  useRef,
  useState,
  useCallback,
  type ReactNode,
} from 'react';
import { useProjectDisplay, useProjectScope } from './scope';
import { readTeam, HubSpokeVisualization } from './TeamPanel';
import { readRun, readPlan, readAssignments, readCommunications } from './Engineering';
import { FloorTaskInspector, PlanItemInspector } from './FloorTaskInspector';
import {
  ExactRunInspection,
  RoleSavedOutput,
  ProjectDeliveryInspection,
  EventEvidence,
} from './FloorEvidence';
import type { Message } from './engineeringModel';
import type { Plan } from './planningModel';
import type { ActivityState } from './activity';
import type { Activity } from './model';
import type { JourneyState } from './journeyModel';
import { stageTitle, statusTitle } from './journeyPresentation';
import {
  floorFilter,
  floorHandoffs,
  currentMessages,
  roleAssignments,
  recordedRoleTasks,
  captureTask,
  planForRun,
  type TaskInspection,
  type FloorRole,
  type FeedFilter,
} from './floorModel';

const identities: Record<FloorRole, { name: string; mark: string; tone: string }> = {
  ProductOwner: { name: 'Product Owner', mark: 'PO', tone: 'violet' },
  SolutionArchitect: { name: 'Solution Architect', mark: 'SA', tone: 'blue' },
  TechnicalLead: { name: 'Technical Lead', mark: 'TL', tone: 'amber' },
  SoftwareEngineer: { name: 'Software Engineer', mark: 'SE', tone: 'mint' },
  LeadSoftwareEngineer: { name: 'Lead Software Engineer', mark: 'LE', tone: 'indigo' },
  QaEngineer: { name: 'QA Engineer', mark: 'QA', tone: 'rose' },
};
type Selection =
  | { kind: 'role'; role: FloorRole }
  | { kind: 'event'; event: Activity }
  | { kind: 'handoff'; message: Message; proposal: boolean }
  | { kind: 'task'; snapshot: TaskInspection }
  | { kind: 'plan'; plan: Plan; taskId: string }
  // A node on a page's flow canvas. It carries only what the canvas already draws, so
  // selecting one can never bring anything new into the inspector.
  | { kind: 'flow'; node: FlowNode; page: string };
type FloorContextValue = {
  selection: Selection | null;
  selectionVersion: number;
  select: (selection: Selection) => void;
  clear: () => void;
  collapsed: boolean;
  toggle: () => void;
  closed: ReadonlySet<SidePanel>;
  togglePanel: (panel: SidePanel) => void;
};
type SidePanel = 'work' | 'collaboration' | 'inspector';
const FloorContext = createContext<FloorContextValue | null>(null);
export function useFloor() {
  const c = useContext(FloorContext);
  if (!c) throw Error('Missing floor context');
  return c;
}
export function FloorScope({ children }: { children: ReactNode }) {
  const [selection, setSelection] = useState<Selection | null>(null),
    [collapsed, setCollapsed] = useState(false),
    [closed, setClosed] = useState<ReadonlySet<SidePanel>>(() => new Set()),
    [selectionVersion, setSelectionVersion] = useState(0);
  return (
    <FloorContext.Provider
      value={{
        selection,
        selectionVersion,
        select: (s) => {
          setSelection(s);
          setSelectionVersion((v) => v + 1);
          setCollapsed(false);
          setClosed((old) => new Set([...old].filter((p) => p !== 'inspector')));
        },
        clear: () => setSelection(null),
        collapsed,
        toggle: () => setCollapsed((v) => !v),
        closed,
        togglePanel: (panel) =>
          setClosed((old) =>
            old.has(panel)
              ? new Set([...old].filter((p) => p !== panel))
              : new Set([...old, panel]),
          ),
      }}
    >
      {children}
    </FloorContext.Provider>
  );
}
function useFloorEvidence(enabled = true) {
  const run = useProjectDisplay('latest-run', readRun, enabled);
  const assignments = useProjectDisplay(
    'engineering-messages:0',
    readAssignments,
    enabled && !!run.value,
  );
  const communications = useProjectDisplay(
    'agent-messages:0',
    readCommunications,
    enabled && !!run.value,
  );
  return { run, assignments, communications };
}
/** The saved run, messages and plan that the floor and its side panels show together. */
function useFloorReadback(activity: ActivityState) {
  const { projectId } = useProjectScope();
  const { run, assignments, communications } = useFloorEvidence();
  const planning = useProjectDisplay('implementation-plan', readPlan);
  const fresh =
    activity.projectId === projectId &&
    !['Stale', 'Connecting', 'Catching up'].includes(activity.status);
  const currentRun = fresh && !run.loading && !run.error ? run.value : null;
  const messages =
    !assignments.loading && !assignments.error
      ? currentMessages(currentRun, assignments.value ?? [])
      : [];
  return { run, assignments, communications, planning, fresh, currentRun, messages };
}
export function EngineeringFloor({
  activity,
  journey,
  projectTitle,
  details,
  onEngineering,
}: {
  activity: ActivityState;
  journey: JourneyState;
  projectTitle: string;
  details: ReactNode;
  onEngineering: () => void;
}) {
  const { select, selection } = useFloor();
  const team = useProjectDisplay('team', readTeam);
  const { run, assignments, fresh, currentRun, messages } = useFloorReadback(activity);
  const teamFresh = fresh && !!team.value && !team.loading && !team.error;
  return (
    <section className="ef-floor" aria-label="Engineering Floor">
      <div className="ef-floor-head">
        <div className="ef-floor-title">
          <h1>{projectTitle}</h1>
          <h2>Engineering Floor</h2>
        </div>
        <div className="ef-stage" aria-label="Current journey stage" data-status={journey.status}>
          <strong>{stageTitle[journey.stage]}</strong>
          <span>{statusTitle[journey.status]}</span>
        </div>
        <div className="ef-floor-actions">
          {details}
          <button onClick={onEngineering}>Engineering controls</button>
        </div>
      </div>
      <HubSpokeVisualization
        station={(role) => {
          const design = identities[role as FloorRole],
            saved = team.value?.find((r) => r.role === role);
          const active = teamFresh ? (saved?.leases.filter((l) => l.state === 'Active') ?? []) : [];
          const work = roleAssignments(currentRun, messages, role as FloorRole);
          return {
            tone: design.tone,
            active: active.length > 0,
            pressed: selection?.kind === 'role' && selection.role === role,
            onSelect: () => select({ kind: 'role', role: role as FloorRole }),
            model: saved?.model ?? 'Model unavailable',
            state: !teamFresh
              ? 'Reading / unavailable'
              : active.length
                ? active.length + ' active lease(s)'
                : 'No active lease in readback',
            assignment:
              !fresh || run.loading || assignments.loading || assignments.error || run.error
                ? 'Assignment readback pending / unavailable'
                : work.length
                  ? work.map((t) => t.title).join(' · ')
                  : undefined,
          };
        }}
      />
      {team.error && (
        <p role="alert" className="error">
          Team readback unavailable. Last saved metadata is not live activity.{' '}
          <button onClick={team.reload}>Refresh</button>
        </p>
      )}
    </section>
  );
}
function Chevron() {
  return (
    <svg className="ef-chevron" viewBox="0 0 16 16" aria-hidden="true">
      <path d="M4 6l4 4 4-4" />
    </svg>
  );
}
function AccordionPanel({
  panel,
  title,
  note,
  children,
}: {
  panel: SidePanel;
  title: string;
  note?: ReactNode;
  children: ReactNode;
}) {
  const { closed, togglePanel } = useFloor();
  const open = !closed.has(panel);
  const id = 'ef-panel-' + panel;
  return (
    <section className="ef-panel" data-panel={panel} data-open={open} aria-label={title}>
      <h2>
        <button aria-expanded={open} aria-controls={id} onClick={() => togglePanel(panel)}>
          <Chevron />
          <span>{title}</span>
          {note && <small>{note}</small>}
        </button>
      </h2>
      <div className="ef-panel-body" id={id} hidden={!open}>
        {open && children}
      </div>
    </section>
  );
}
function WorkPanel({ readback }: { readback: ReturnType<typeof useFloorReadback> }) {
  const { select, selection } = useFloor();
  const { assignments, communications, planning, fresh, currentRun } = readback;
  function inspectTask(taskId: string) {
    if (!currentRun) return;
    const snapshot = captureTask(
      currentRun,
      taskId,
      planForRun(currentRun, !planning.loading && !planning.error ? planning.value : null),
      !assignments.loading && !assignments.error ? assignments.value : null,
      !communications.loading && !communications.error ? communications.value : null,
    );
    if (snapshot) select({ kind: 'task', snapshot });
  }
  const savedPlan =
    fresh && !planning.loading && !planning.error ? (planning.value?.plan ?? null) : null;
  return (
    <AccordionPanel panel="work" title="Implementation work" note={currentRun?.run.state}>
      {currentRun?.tasks.map((t) => (
        <button
          className="ef-task"
          key={t.id}
          aria-pressed={
            selection?.kind === 'task' &&
            selection.snapshot.run.run.id === currentRun.run.id &&
            selection.snapshot.task.id === t.id
          }
          onClick={() => inspectTask(t.id)}
        >
          <span>{t.title}</span>
          <span data-state={t.state}>{t.state === 'Completed' ? 'Source saved' : t.state}</span>
        </button>
      ))}
      {!currentRun && (
        <>
          <p className="muted">The team has not reported a current readable source run.</p>
          {savedPlan && (
            <>
              <p className="muted">
                Saved plan r{savedPlan.revision} · {savedPlan.effectiveStatus} · not admitted work
              </p>
              {savedPlan.outline.tasks.map((t) => (
                <button
                  className="ef-task"
                  key={t.id}
                  aria-pressed={
                    selection?.kind === 'plan' &&
                    selection.plan.planSha256 === savedPlan.planSha256 &&
                    selection.taskId === t.id
                  }
                  onClick={() => select({ kind: 'plan', plan: savedPlan, taskId: t.id })}
                >
                  <span>{t.title}</span>
                  <span>Planned</span>
                </button>
              ))}
            </>
          )}
        </>
      )}
    </AccordionPanel>
  );
}
function CollaborationPanel({
  activity,
  observatoryEnabled,
  readback,
}: {
  activity: ActivityState;
  observatoryEnabled: boolean;
  readback: ReturnType<typeof useFloorReadback>;
}) {
  const { select } = useFloor(),
    { projectId } = useProjectScope();
  const { run, assignments, communications, fresh, currentRun, messages } = readback;
  const proposals =
    !communications.loading && !communications.error
      ? currentMessages(currentRun, communications.value ?? [])
      : [];
  const latest = messages.at(-1),
    latestProposal = proposals.at(-1);
  const handoffs = fresh ? floorHandoffs(activity.feed.events).slice(-3).reverse() : [];
  return (
    <AccordionPanel panel="collaboration" title="Coordinator-mediated collaboration">
      {(assignments.error || communications.error || run.error) && (
        <p role="alert">Some collaboration readback is unavailable.</p>
      )}
      {(assignments.loading || communications.loading) && currentRun && (
        <p className="muted">Reading saved collaboration…</p>
      )}
      {handoffs.map(({ event, edge }) => (
        <button
          className="ef-edge"
          key={edge.sequence}
          onClick={() => select({ kind: 'event', event })}
        >
          <span>{edge.from}</span>
          <span>
            {event.kind} · {edge.classification === 'recorded-proposal' ? 'proposal' : 'event'} #
            {edge.sequence} →
          </span>
          <span>{edge.to}</span>
        </button>
      ))}
      {handoffs.length > 0 && (latest || latestProposal) && (
        <p className="muted">Separate saved engineering-message records</p>
      )}
      {latest && (
        <button
          className="ef-edge"
          onClick={() => select({ kind: 'handoff', message: latest, proposal: false })}
        >
          <span>{latest.fromAgent}</span>
          <span>
            {latest.kind} · #{latest.sequence} →
          </span>
          <span>{latest.toAgent}</span>
        </button>
      )}
      {latestProposal && (
        <button
          className="ef-edge"
          onClick={() => select({ kind: 'handoff', message: latestProposal, proposal: true })}
        >
          <span>{latestProposal.fromAgent}</span>
          <span>
            {latestProposal.kind} · proposal #{latestProposal.sequence} →
          </span>
          <span>{latestProposal.toAgent}</span>
        </button>
      )}
      {!latest && !latestProposal && !handoffs.length && (
        <p className="muted">
          No matching handoff or proposal in the bounded saved activity/message windows.
        </p>
      )}
      <p className="muted">
        Product Owner is the only communication hub. Host-generated task records remain visible as
        evidence; they are not peer-to-peer chat.
      </p>
      {observatoryEnabled && (
        <a
          href={'/observatory?project=' + projectId + '&view=workflow'}
          target="_blank"
          rel="noopener noreferrer"
        >
          Workflow Explorer ↗
        </a>
      )}
    </AccordionPanel>
  );
}
/** The column to the right of the floor: work, collaboration and the inspector, each collapsible.
 * History uses the same column with the inspector alone. */
export function FloorSide({
  activity,
  observatoryEnabled = false,
  panels,
}: {
  activity: ActivityState;
  observatoryEnabled?: boolean;
  panels: boolean;
}) {
  const { collapsed, toggle } = useFloor();
  const label = collapsed ? 'Show side panel' : 'Hide side panel';
  return (
    <div className={'inspector ef-side' + (collapsed ? ' ef-collapsed' : '')}>
      <button
        className="ef-side-toggle"
        aria-label={label}
        title={label}
        aria-expanded={!collapsed}
        onClick={toggle}
      >
        <svg viewBox="0 0 20 20" aria-hidden="true">
          <rect x="2.5" y="3.5" width="15" height="13" rx="2" />
          <path
            d={
              collapsed ? 'M12.5 3.5v13M9 7.5L6.5 10L9 12.5' : 'M12.5 3.5v13M6.5 7.5L9 10l-2.5 2.5'
            }
          />
        </svg>
      </button>
      {!collapsed && (
        <>
          {panels && <FloorPanels activity={activity} observatoryEnabled={observatoryEnabled} />}
          <FloorInspector activity={activity} observatoryEnabled={observatoryEnabled} />
        </>
      )}
    </div>
  );
}
function FloorPanels({
  activity,
  observatoryEnabled,
}: {
  activity: ActivityState;
  observatoryEnabled: boolean;
}) {
  const readback = useFloorReadback(activity);
  return (
    <>
      <WorkPanel readback={readback} />
      <CollaborationPanel
        activity={activity}
        observatoryEnabled={observatoryEnabled}
        readback={readback}
      />
    </>
  );
}
function FloorInspector({
  activity,
  observatoryEnabled,
}: {
  activity: ActivityState;
  observatoryEnabled: boolean;
}) {
  const { selection, selectionVersion, select, clear, closed } = useFloor();
  const collapsed = closed.has('inspector');
  const { projectId } = useProjectScope();
  const team = useProjectDisplay('team', readTeam);
  const inspecting = !collapsed && (selection?.kind === 'role' || selection?.kind === 'task');
  const { run, assignments, communications } = useFloorEvidence(inspecting);
  const planning = useProjectDisplay(
    'implementation-plan',
    readPlan,
    inspecting || (!collapsed && selection?.kind === 'plan'),
  );
  const fresh =
    activity.projectId === projectId &&
    !['Stale', 'Connecting', 'Catching up'].includes(activity.status) &&
    !run.loading &&
    !run.error;
  const messages =
    fresh && !assignments.loading && !assignments.error
      ? currentMessages(run.value, assignments.value ?? [])
      : [];
  const role =
    selection?.kind === 'role' ? team.value?.find((r) => r.role === selection.role) : null;
  const inspectTask = (snapshot: TaskInspection) => select({ kind: 'task', snapshot });
  return (
    <aside className="ef-inspector" aria-label="Contextual inspector" data-open={!collapsed}>
      <AccordionPanel panel="inspector" title="Inspector">
        {selection && (
          <button className="ef-clear" onClick={clear}>
            Clear selection
          </button>
        )}
        {!selection && (
          <p className="muted">
            Select an agent, task, handoff or terminal event to inspect its saved evidence. No
            action is dispatched.
          </p>
        )}
        {selection?.kind === 'role' && (
          <>
            <h3>{identities[selection.role].name}</h3>
            {(team.error || activity.status === 'Stale') && (
              <p role="alert">Team readback unavailable; retained metadata only.</p>
            )}
            {team.loading && <p role="status">Refreshing team evidence…</p>}
            {role ? (
              <>
                <p>{role.goal}</p>
                <dl>
                  <dt>Configured model</dt>
                  <dd>{role.model}</dd>
                  <dt>Model source</dt>
                  <dd>{role.source}</dd>
                  <dt>Recorded leases (up to five)</dt>
                  <dd>
                    {role.leases.length
                      ? role.leases
                          .slice(-5)
                          .reverse()
                          .map((l) => (
                            <p key={l.id}>
                              {l.state} · {l.model}
                              <br />
                              {l.startedUtc}
                              <br />
                              <span className="digest">{l.id}</span>
                            </p>
                          ))
                      : 'None in bounded readback'}
                  </dd>
                </dl>
              </>
            ) : (
              <p>Role metadata unavailable.</p>
            )}
            <h4>Recorded assignments in saved run</h4>
            {!fresh || assignments.loading || assignments.error ? (
              <p className="muted">Assignment readback pending or unavailable.</p>
            ) : (
              <>
                {recordedRoleTasks(run.value, messages, selection.role).map((task) => (
                  <button
                    className="ef-task"
                    key={task.id}
                    onClick={() => {
                      if (!run.value) return;
                      const snapshot = captureTask(
                        run.value,
                        task.id,
                        planForRun(
                          run.value,
                          !planning.loading && !planning.error ? planning.value : null,
                        ),
                        !assignments.loading && !assignments.error ? assignments.value : null,
                        !communications.loading && !communications.error
                          ? communications.value
                          : null,
                      );
                      if (snapshot) inspectTask(snapshot);
                    }}
                  >
                    {task.title} · {task.state}
                  </button>
                ))}
                {!recordedRoleTasks(run.value, messages, selection.role).length && (
                  <p className="muted">No recorded assignment in bounded saved evidence.</p>
                )}
              </>
            )}
            <RoleSavedOutput
              key={selectionVersion}
              role={selection.role}
              name={identities[selection.role].name}
            />
          </>
        )}
        {selection?.kind === 'task' && (
          <FloorTaskInspector
            key={selectionVersion}
            snapshot={selection.snapshot}
            latest={run.value}
            fresh={fresh}
          />
        )}
        {selection?.kind === 'plan' && (
          <PlanItemInspector
            key={selectionVersion}
            plan={selection.plan}
            taskId={selection.taskId}
            latest={!planning.loading && !planning.error ? (planning.value?.plan ?? null) : null}
            fresh={
              !planning.loading &&
              !planning.error &&
              activity.projectId === projectId &&
              activity.status !== 'Stale'
            }
          />
        )}
        {selection?.kind === 'event' && (
          <>
            <h3>{selection.event.label}</h3>
            <dl>
              <dt>Actor</dt>
              <dd>{selection.event.actor}</dd>
              <dt>Kind / category</dt>
              <dd>
                {selection.event.kind} · {selection.event.category}
              </dd>
              <dt>Origin</dt>
              <dd>{selection.event.origin}</dd>
              {selection.event.toActor && (
                <>
                  <dt>Recorded recipient</dt>
                  <dd>{selection.event.toActor}</dd>
                </>
              )}
              {selection.event.referenceType && selection.event.referenceId && (
                <>
                  <dt>Exact reference</dt>
                  <dd>
                    {selection.event.referenceType} ·{' '}
                    <span className="digest">{selection.event.referenceId}</span>
                  </dd>
                </>
              )}
              <dt>Saved sequence</dt>
              <dd>#{selection.event.sequence}</dd>
              <dt>Timestamp</dt>
              <dd>{selection.event.createdUtc}</dd>
            </dl>
            <p className="muted">Selected saved event, not inferred current state.</p>
            <EventEvidence
              key={selectionVersion}
              event={selection.event}
              observatoryEnabled={observatoryEnabled}
              onTask={inspectTask}
            />
          </>
        )}
        {selection?.kind === 'handoff' && (
          <>
            <h3>{selection.message.kind}</h3>
            <p>
              {selection.proposal
                ? 'Recorded proposal — no dispatch authority'
                : 'Recorded engineering message'}
            </p>
            <dl>
              <dt>Sender / recipient</dt>
              <dd>
                {selection.message.fromAgent} → {selection.message.toAgent}
              </dd>
              <dt>Work item</dt>
              <dd>{selection.message.workItemId}</dd>
              <dt>Message sequence</dt>
              <dd>#{selection.message.sequence}</dd>
              <dt>Run</dt>
              <dd className="digest">{selection.message.runId}</dd>
              <dt>Plan</dt>
              <dd className="digest">{selection.message.planSha256}</dd>
              <dt>Source fingerprint</dt>
              <dd className="digest">{selection.message.sourceSha256}</dd>
              {selection.message.messageId && (
                <>
                  <dt>Message identity</dt>
                  <dd className="digest">{selection.message.messageId}</dd>
                </>
              )}
              {selection.message.leaseId && (
                <>
                  <dt>Lease</dt>
                  <dd className="digest">{selection.message.leaseId}</dd>
                </>
              )}
              {selection.message.assignmentSequence !== null && (
                <>
                  <dt>Assignment sequence</dt>
                  <dd>#{selection.message.assignmentSequence}</dd>
                </>
              )}
              {selection.message.summary && (
                <>
                  <dt>Saved proposal</dt>
                  <dd>{selection.message.summary}</dd>
                </>
              )}
            </dl>
            <p className="muted">Historical selection retained; not current authorization.</p>
            <ExactRunInspection
              key={selectionVersion}
              runId={selection.message.runId}
              planSha256={selection.message.planSha256}
              workItemId={selection.message.workItemId}
              onTask={inspectTask}
            />
          </>
        )}
        <ProjectDeliveryInspection selected={selection !== null} />
      </AccordionPanel>
    </aside>
  );
}
export function EngineeringTerminal({ activity }: { activity: ActivityState }) {
  const { select, selection } = useFloor();
  const { projectId } = useProjectScope();
  const [filter, setFilter] = useState<FeedFilter>('All'),
    [frozen, setFrozen] = useState<ActivityState | null>(null),
    [collapsed, setCollapsed] = useState(false),
    [follow, setFollow] = useState(true);
  const log = useRef<HTMLDivElement>(null);
  const displayed = frozen ?? activity;
  const rows =
    displayed.projectId === projectId
      ? displayed.feed.events.filter((e) => floorFilter(e, filter))
      : [];
  useEffect(() => {
    if (follow && !frozen && !collapsed && log.current)
      log.current.scrollTop = log.current.scrollHeight;
  }, [displayed.feed.cursor, filter, follow, frozen, collapsed]);
  const onScroll = useCallback(() => {
    const el = log.current;
    if (el) setFollow(el.scrollHeight - el.clientHeight - el.scrollTop < 20);
  }, []);
  return (
    <section
      className="ef-terminal"
      data-collapsed={collapsed}
      aria-label="Engineering activity terminal"
    >
      <div className="ef-terminal-head">
        <button
          className="ef-terminal-toggle"
          aria-expanded={!collapsed}
          onClick={() => setCollapsed((v) => !v)}
        >
          <span aria-hidden="true">{collapsed ? '▸' : '▾'}</span> ⌘ Engineering activity
        </button>
        <span className="muted">{frozen ? 'Frozen display' : activity.status}</span>
        {collapsed && (
          <span className="muted">
            {rows.length} shown · {filter}
          </span>
        )}
        <div className="ef-filters" aria-label="Activity filters" hidden={collapsed}>
          {(['All', 'Team', 'Engineering', 'Diagnostics'] as const).map((f) => (
            <button key={f} aria-pressed={f === filter} onClick={() => setFilter(f)}>
              {f}
            </button>
          ))}
        </div>
        <button hidden={collapsed} onClick={() => setFrozen((old) => (old ? null : activity))}>
          {frozen ? 'Resume feed' : 'Freeze feed'}
        </button>
        <button
          hidden={collapsed}
          disabled={!!frozen}
          onClick={() => {
            setFollow(true);
            if (log.current) log.current.scrollTop = log.current.scrollHeight;
          }}
        >
          Latest
        </button>
      </div>
      <div
        className="ef-log"
        hidden={collapsed}
        ref={log}
        onScroll={onScroll}
        role="region"
        aria-label="Saved activity events"
      >
        {displayed.feed.omitted > 0 && (
          <p className="muted">Earlier events retained in Host history.</p>
        )}
        {!rows.length && (
          <p className="muted">
            {displayed.checkedUtc ? 'No matching saved events.' : 'Waiting for saved activity.'}
          </p>
        )}
        {rows.map((e) => (
          <button
            className="ef-event"
            key={e.sequence}
            aria-pressed={selection?.kind === 'event' && selection.event.sequence === e.sequence}
            onClick={() => select({ kind: 'event', event: e })}
          >
            <time dateTime={e.createdUtc}>{new Date(e.createdUtc).toLocaleTimeString()}</time>
            <b>{e.actor}</b>
            <span>{e.label}</span>
            <small>#{e.sequence}</small>
          </button>
        ))}
      </div>
      <div className="ef-terminal-foot" hidden={collapsed}>
        {frozen
          ? 'Display paused only; Host work and readback continue.'
          : 'Saved metadata · bounded latest 500 records'}
        {activity.status === 'Stale' ? ' · live readback stale' : ''}
      </div>
    </section>
  );
}

/** A read-only shared team conversation, not an unrestricted chat endpoint.
 * Transcript, activity and agent proposal sequence spaces remain separate. */
export function TeamConversation({ activity }: { activity: ActivityState }) {
  const [open, setOpen] = useState(false);
  const { select } = useFloor();
  const { projectId } = useProjectScope();
  const run = useProjectDisplay('latest-run', readRun, open);
  const communications = useProjectDisplay(
    'agent-messages:0',
    readCommunications,
    open && !!run.value,
  );
  const handoffs =
    activity.projectId === projectId
      ? floorHandoffs(activity.feed.events).slice(-12).reverse()
      : [];
  const proposals =
    !run.loading && !run.error && !communications.loading && !communications.error
      ? currentMessages(run.value, communications.value ?? [])
          .slice(-12)
          .reverse()
      : [];
  return (
    <details
      className="ef-team-conversation"
      open={open}
      onToggle={(e) => setOpen(e.currentTarget.open)}
    >
      <summary>
        Messages between the team members{' '}
        {handoffs.length > 0 ? '· ' + handoffs.length + ' recent handoffs' : ''}
      </summary>
      <p className="muted">
        Every message goes through the Product Owner. Your own conversation with the Product Owner
        is on its own page.
      </p>
      {activity.status === 'Stale' && (
        <p role="alert">The list could not be refreshed. This is what was read last.</p>
      )}
      <h3>Work that was passed on</h3>
      {handoffs.map(({ event, edge }) => (
        <button
          className="ef-communication"
          key={edge.sequence}
          onClick={() => select({ kind: 'event', event })}
        >
          <strong>
            {edge.from} → {edge.to}
          </strong>
          <span>{event.label}</span>
          <small>
            {edge.classification === 'recorded-proposal' ? 'Proposal' : 'Observed handoff'} · event
            #{edge.sequence}
          </small>
        </button>
      ))}
      {!handoffs.length && <p className="muted">None in the latest history.</p>}
      <h3>Proposals about the current code</h3>
      {(run.error || communications.error) && <p role="alert">The proposals could not be read.</p>}
      {open && (run.loading || communications.loading) && (
        <p role="status">Reading saved proposals…</p>
      )}
      {proposals.map((m) => (
        <button
          className="ef-communication"
          key={m.sequence}
          onClick={() => select({ kind: 'handoff', message: m, proposal: true })}
        >
          <strong>
            {m.fromAgent} → {m.toAgent}
          </strong>
          <span>{m.summary ?? m.kind}</span>
          <small>Proposal #{m.sequence} · starts nothing by itself</small>
        </button>
      ))}
      {open &&
        !proposals.length &&
        !run.loading &&
        !communications.loading &&
        !run.error &&
        !communications.error && <p className="muted">None in the latest messages.</p>}
    </details>
  );
}
