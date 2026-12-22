import {
  createContext,
  useContext,
  useEffect,
  useRef,
  useState,
  useCallback,
  type ReactNode,
} from 'react';
import { useProjectQuery, useProjectScope } from './scope';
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
  floorRoles,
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
  | { kind: 'plan'; plan: Plan; taskId: string };
type FloorContextValue = {
  selection: Selection | null;
  selectionVersion: number;
  select: (selection: Selection) => void;
  clear: () => void;
  collapsed: boolean;
  toggle: () => void;
  width: string;
  setWidth: (value: string) => void;
};
const FloorContext = createContext<FloorContextValue | null>(null);
export function useFloor() {
  const c = useContext(FloorContext);
  if (!c) throw Error('Missing floor context');
  return c;
}
export function FloorScope({ children }: { children: ReactNode }) {
  const [selection, setSelection] = useState<Selection | null>(null),
    [collapsed, setCollapsed] = useState(false),
    [width, setWidth] = useState('normal'),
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
        },
        clear: () => setSelection(null),
        collapsed,
        toggle: () => setCollapsed((v) => !v),
        width,
        setWidth,
      }}
    >
      {children}
    </FloorContext.Provider>
  );
}
function useFloorEvidence(enabled = true) {
  const run = useProjectQuery('latest-run', readRun, enabled);
  const assignments = useProjectQuery(
    'engineering-messages:0',
    readAssignments,
    enabled && !!run.value,
  );
  const communications = useProjectQuery(
    'agent-messages:0',
    readCommunications,
    enabled && !!run.value,
  );
  return { run, assignments, communications };
}
export function EngineeringFloor({
  activity,
  journey,
  onEngineering,
  observatoryEnabled,
}: {
  activity: ActivityState;
  journey: JourneyState;
  onEngineering: () => void;
  observatoryEnabled: boolean;
}) {
  const { select, selection } = useFloor(),
    { projectId } = useProjectScope();
  const team = useProjectQuery('team', readTeam);
  const { run, assignments, communications } = useFloorEvidence();
  const planning = useProjectQuery('implementation-plan', readPlan);
  const fresh =
    activity.projectId === projectId &&
    activity.status !== 'Stale' &&
    activity.status !== 'Connecting' &&
    activity.status !== 'Catching up';
  const currentRun = fresh && !run.loading && !run.error ? run.value : null;
  const messages =
    !assignments.loading && !assignments.error
      ? currentMessages(currentRun, assignments.value ?? [])
      : [];
  const proposals =
    !communications.loading && !communications.error
      ? currentMessages(currentRun, communications.value ?? [])
      : [];
  const latest = messages.at(-1),
    latestProposal = proposals.at(-1);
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
  const handoffs = fresh ? floorHandoffs(activity.feed.events).slice(-3).reverse() : [];
  const teamFresh = fresh && !!team.value && !team.loading && !team.error;
  return (
    <section className="ef-floor" aria-label="Engineering Floor">
      <div className="ef-head">
        <div>
          <h2>Engineering Floor</h2>
          <p className="muted">Six workstations · saved Host evidence</p>
        </div>
        <button onClick={onEngineering}>Engineering controls</button>
      </div>
      <div className="ef-stage" aria-label="Current journey stage">
        {stageTitle[journey.stage]} <span>{statusTitle[journey.status]}</span>
      </div>
      <HubSpokeVisualization />
      {team.error && (
        <p role="alert" className="error">
          Team readback unavailable. Last saved metadata is not live activity.{' '}
          <button onClick={team.reload}>Refresh</button>
        </p>
      )}
      <div className="ef-stations">
        {floorRoles.map((role) => {
          const design = identities[role],
            saved = team.value?.find((r) => r.role === role);
          const active = teamFresh ? (saved?.leases.filter((l) => l.state === 'Active') ?? []) : [];
          const work = roleAssignments(currentRun, messages, role);
          return (
            <button
              className="ef-station"
              key={role}
              data-tone={design.tone}
              data-active={active.length > 0}
              aria-pressed={selection?.kind === 'role' && selection.role === role}
              onClick={() => select({ kind: 'role', role })}
            >
              <span className="ef-agent-top">
                <span className="ef-avatar">{design.mark}</span>
                <span>
                  <strong>{design.name}</strong>
                  <small>{saved?.model ?? 'Model unavailable'}</small>
                </span>
              </span>
              <span className="ef-agent-state">
                {!teamFresh
                  ? 'Reading / unavailable'
                  : active.length
                    ? active.length + ' active lease(s)'
                    : 'No active lease in readback'}
              </span>
              <span className="ef-assignment">
                {!fresh || run.loading || assignments.loading || assignments.error || run.error
                  ? 'Assignment readback pending / unavailable'
                  : work.length
                    ? work.map((t) => t.title).join(' · ')
                    : 'No running assignment in displayed evidence'}
              </span>
            </button>
          );
        })}
      </div>
      <section className="ef-handoffs">
        <div className="ef-head">
          <h3>Coordinator-mediated collaboration</h3>
          {observatoryEnabled && (
            <a
              href={'/observatory?project=' + projectId + '&view=workflow'}
              target="_blank"
              rel="noopener noreferrer"
            >
              Workflow Explorer ↗
            </a>
          )}
        </div>
        <p className="muted">
          Product Owner is the only communication hub. Host-generated task records remain visible as
          evidence; they are not peer-to-peer chat.
        </p>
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
      </section>
      <section className="ef-work">
        <div className="ef-head">
          <h3>Implementation work</h3>
          <span className="muted">{currentRun?.run.state ?? 'No current run readback'}</span>
        </div>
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
            <span>{t.state === 'Completed' ? 'Source saved' : t.state}</span>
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
      </section>
    </section>
  );
}
export function FloorInspector({
  activity,
  observatoryEnabled = false,
}: {
  activity: ActivityState;
  observatoryEnabled?: boolean;
}) {
  const { selection, selectionVersion, select, clear, collapsed, toggle, width, setWidth } =
    useFloor();
  const { projectId } = useProjectScope();
  const team = useProjectQuery('team', readTeam);
  const inspecting = !collapsed && (selection?.kind === 'role' || selection?.kind === 'task');
  const { run, assignments, communications } = useFloorEvidence(inspecting);
  const planning = useProjectQuery(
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
    <aside
      className={
        'inspector ef-inspector ef-inspector-' + width + (collapsed ? ' ef-collapsed' : '')
      }
      aria-label="Contextual inspector"
    >
      <div className="ef-head">
        <h2>Inspector</h2>
        <button aria-expanded={!collapsed} onClick={toggle}>
          {collapsed ? 'Expand' : 'Collapse'}
        </button>
      </div>
      {!collapsed && (
        <>
          <label className="ef-width">
            Inspector width
            <select value={width} onChange={(e) => setWidth(e.target.value)}>
              <option value="compact">Compact</option>
              <option value="normal">Normal</option>
              <option value="wide">Wide</option>
            </select>
          </label>
          {selection && <button onClick={clear}>Clear selection</button>}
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
          {projectId && <p className="muted">Project-scoped read-only inspection.</p>}
        </>
      )}
    </aside>
  );
}
export function EngineeringTerminal({ activity }: { activity: ActivityState }) {
  const { select, selection } = useFloor();
  const { projectId } = useProjectScope();
  const [filter, setFilter] = useState<FeedFilter>('All'),
    [frozen, setFrozen] = useState<ActivityState | null>(null),
    [follow, setFollow] = useState(true);
  const log = useRef<HTMLDivElement>(null);
  const displayed = frozen ?? activity;
  const rows =
    displayed.projectId === projectId
      ? displayed.feed.events.filter((e) => floorFilter(e, filter))
      : [];
  useEffect(() => {
    if (follow && !frozen && log.current) log.current.scrollTop = log.current.scrollHeight;
  }, [displayed.feed.cursor, filter, follow, frozen]);
  const onScroll = useCallback(() => {
    const el = log.current;
    if (el) setFollow(el.scrollHeight - el.clientHeight - el.scrollTop < 20);
  }, []);
  return (
    <section className="ef-terminal" aria-label="Engineering activity terminal">
      <div className="ef-terminal-head">
        <strong>⌘ Engineering activity</strong>
        <span className="muted">{frozen ? 'Frozen display' : activity.status}</span>
        <div className="ef-filters" aria-label="Activity filters">
          {(['All', 'Team', 'Engineering', 'Diagnostics'] as const).map((f) => (
            <button key={f} aria-pressed={f === filter} onClick={() => setFilter(f)}>
              {f}
            </button>
          ))}
        </div>
        <button onClick={() => setFrozen((old) => (old ? null : activity))}>
          {frozen ? 'Resume feed' : 'Freeze feed'}
        </button>
        <button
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
      <div className="ef-terminal-foot">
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
  const run = useProjectQuery('latest-run', readRun, open);
  const communications = useProjectQuery(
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
        Recorded coordination evidence{' '}
        {handoffs.length > 0 ? '· ' + handoffs.length + ' recent handoffs' : ''}
      </summary>
      <p className="muted">
        Saved coordinator-mediated handoffs and agent proposals. This is orchestration evidence, not
        peer chat. The Product Owner is the only communication hub; these records are separate from
        the Product Owner transcript and their sequence numbers are not interchangeable.
      </p>
      {activity.status === 'Stale' && (
        <p role="alert">Activity readback stale; displayed records are historical.</p>
      )}
      <h3>Host activity handoffs</h3>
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
      {!handoffs.length && (
        <p className="muted">No explicit handoffs in the current activity window.</p>
      )}
      <h3>Agent proposals for the displayed run</h3>
      {(run.error || communications.error) && <p role="alert">Saved proposals unavailable.</p>}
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
          <small>Proposal #{m.sequence} · no dispatch authority</small>
        </button>
      ))}
      {open &&
        !proposals.length &&
        !run.loading &&
        !communications.loading &&
        !run.error &&
        !communications.error && (
          <p className="muted">No matching proposals in this bounded message window.</p>
        )}
    </details>
  );
}
