import { useEffect, useMemo, useState } from 'react';
import { ApiError, getJson, projectPath } from '../shared/api';
import {
  eventRun,
  leaseRun,
  observedOperation,
  observedWorkBinding,
  workReference,
  operationalTrace,
  knowledgeSaveEvidence,
  roleArtifactEvidence,
  ordinaryArtifactOperation,
  ordinaryArtifactReceipt,
  type OrdinaryArtifactScope,
  type OrdinaryArtifactReceipt,
  lineageReceipt,
  type LineageReceipt,
  ordinaryRecheckReceipt,
  type OrdinaryRecheckReceipt,
  roleContext,
  providerMetadata,
  contextManifest,
  decisionReceipt,
  roleState,
  roles,
  sourceWriteReceipt,
  visibleEvents,
  type SourceWriteReceipt,
  type ActivityEvent,
  type Filters,
  type Project,
} from './observation';
import { useObservations, type ObservationSnapshot } from './useObservations';
import { RecordingPanel } from './RecordingPanel';
import { WorkflowPanel } from './WorkflowPanel';
import { readWorkspaceLayout, type WorkspaceLayout, type WorkflowMode } from './workflow';
import {
  findInvocations,
  implementationPointer,
  invocationGroups,
  invocationRoundLink,
  operationContract,
} from './debugger';
import { historyPage, historyDetail, type HistoryPage, type HistoryDetail } from './history';

const defaults: Filters = { role: '', category: '', search: '', run: '' };
const clock = (utc: string | null) => (utc ? new Date(utc).toLocaleTimeString() : 'Unavailable');
const ageAtReadback = (start: string, checked: string | null) =>
  checked
    ? Math.max(0, Math.floor((Date.parse(checked) - Date.parse(start)) / 1000)) + 's at readback'
    : 'age unavailable';
const pageSize = 100;

export function Observatory() {
  const [projects, setProjects] = useState<Project[]>([]);
  const [projectId, selectProject] = useState('');
  const requestedProject = useMemo(() => new URLSearchParams(location.search).get('project'), []);
  const [projectError, setProjectError] = useState(false);
  const [refresh, setRefresh] = useState(0);
  useEffect(() => {
    const abort = new AbortController();
    setProjectError(false);
    getJson<Project[]>('/api/projects?limit=100', abort.signal)
      .then((list) => {
        if (abort.signal.aborted) return;
        setProjects(list);
        selectProject((previous) =>
          list.some((p) => p.id === previous)
            ? previous
            : requestedProject === null
              ? (list[0]?.id ?? '')
              : list.some((p) => p.id === requestedProject)
                ? requestedProject
                : '',
        );
      })
      .catch(() => {
        if (!abort.signal.aborted) setProjectError(true);
      });
    return () => abort.abort();
  }, [refresh, requestedProject]);
  return (
    <main className="workspace">
      <header className="topbar">
        <a href="/" className="brand">
          CodingAssistant v2
        </a>
        <h1>Agent Observatory</h1>
        <label>
          <span id="observatory-project-label">Project</span>{' '}
          <select
            aria-labelledby="observatory-project-label"
            value={projectId}
            onChange={(e) => selectProject(e.target.value)}
          >
            <option value="">Select project</option>
            {projects.map((project) => (
              <option key={project.id} value={project.id}>
                {project.title}
              </option>
            ))}
          </select>
        </label>
        <button onClick={() => setRefresh((n) => n + 1)}>Refresh projects</button>
        {projectId && (
          <a href={'/#project=' + projectId + '&view=activity'}>Return to project studio</a>
        )}
        <a href="/observatory?workspace=coordination#coordination">Repair coordination</a>
        <a href="/observatory?workspace=knowledge#knowledge">Agent Knowledge</a>
        <a href="/observatory?workspace=mcp#mcp">Agent Capabilities</a>
        <span className="subtle">Operational · Read only · latest 100 projects</span>
      </header>
      {projectError && (
        <p role="alert">
          Project readback unavailable. Open through the Windows v2 host and retry. No operation was
          started.
        </p>
      )}
      <ProjectWorkspace key={projectId} projectId={projectId} />
    </main>
  );
}

function ProjectWorkspace({ projectId }: { projectId: string }) {
  const live = useObservations(projectId);
  const [frozen, setFrozen] = useState<ObservationSnapshot | null>(null);
  const [filters, setFilters] = useState(defaults);
  const [page, setPage] = useState(0);
  const [selected, setSelected] = useState<ActivityEvent | null>(null);
  const [layout, setLayout] = useState<WorkspaceLayout>(() => {
    try {
      return readWorkspaceLayout(window.localStorage.getItem('ca.observatory.layout.v1'));
    } catch {
      return readWorkspaceLayout(null);
    }
  });
  const { width, collapsed, pane } = layout;
  const setWidth = (value: number) => setLayout((previous) => ({ ...previous, width: value }));
  const setCollapsed = (value: boolean) =>
    setLayout((previous) => ({
      ...previous,
      collapsed: value,
      pane: value && previous.pane === 'inspector' ? 'normal' : previous.pane,
    }));
  const [workflowMode, setWorkflowMode] = useState<WorkflowMode>('timeline');
  useEffect(() => {
    try {
      window.localStorage.setItem('ca.observatory.layout.v1', JSON.stringify(layout));
    } catch {
      /* Layout is optional; never store project, selection or credentials. */
    }
  }, [layout]);
  const [view, setView] = useState<'live' | 'debugger' | 'history' | 'recording' | 'workflow'>(
    () =>
      new URLSearchParams(location.search).get('view') === 'workflow'
        ? 'workflow'
        : new URLSearchParams(location.search).get('view') === 'history'
          ? 'history'
          : 'live',
  );
  const [historical, setHistorical] = useState<{
    event: ActivityEvent;
    events: ActivityEvent[];
  } | null>(null);
  const recordingEvent = historical?.event ?? selected;
  const recordingInvocation =
    recordingEvent?.referenceType === 'ObservatoryInvocation'
      ? (recordingEvent.referenceId ?? undefined)
      : undefined;
  const display = frozen ?? live;
  const stale = display.status !== 'Live' || frozen !== null;
  const runIds = useMemo(() => {
    const ids = new Set<string>();
    for (const event of display.feed.events) {
      const id = eventRun(event, display.links);
      if (id) ids.add(id);
    }
    for (const lease of display.leases) {
      const id = leaseRun(lease);
      if (id) ids.add(id);
    }
    return [...ids];
  }, [display.feed.events, display.links, display.leases]);
  const matches = useMemo(
    () => visibleEvents(display.feed.events, filters, display.links),
    [display.feed.events, filters, display.links],
  );
  const maxPage = Math.max(0, Math.ceil(matches.length / pageSize) - 1);
  const currentPage = Math.min(page, maxPage);
  const end = matches.length - currentPage * pageSize;
  const rows = matches.slice(Math.max(0, end - pageSize), end).reverse();
  const change = (key: keyof Filters, value: string) => {
    setFilters((f) => ({ ...f, [key]: value }));
    setPage(0);
  };
  const scopedLeases = filters.run
    ? display.leases.filter((l) => leaseRun(l) === filters.run)
    : display.leases;
  return (
    <>
      <div className="statusline">
        <nav aria-label="Observatory views">
          <button
            aria-current={view === 'live' ? 'page' : undefined}
            onClick={() => setView('live')}
          >
            Live
          </button>
          <button
            aria-current={view === 'debugger' ? 'page' : undefined}
            onClick={() => setView('debugger')}
          >
            Debugger
          </button>
          <button
            aria-current={view === 'history' ? 'page' : undefined}
            onClick={() => {
              setHistorical(null);
              setView('history');
            }}
          >
            History
          </button>
          <button
            aria-current={view === 'recording' ? 'page' : undefined}
            onClick={() => setView('recording')}
          >
            Recording
          </button>
          <button
            aria-current={view === 'workflow' ? 'page' : undefined}
            onClick={() => setView('workflow')}
          >
            Workflow
          </button>
        </nav>
        <span role="status" className={live.status === 'Live' ? 'live' : 'warning'}>
          {projectId ? live.status : 'No project selected'}
        </span>
        <span>Last readback: {clock(live.checkedUtc)}</span>
        <button
          disabled={!projectId}
          onClick={() => {
            setFrozen(frozen ? null : live);
            setPage(0);
          }}
        >
          {frozen ? 'Return live' : 'Pause display'}
        </button>
        <span>{frozen ? 'Presentation frozen; engine unaffected' : 'Presentation live'}</span>
        <button
          onClick={() =>
            setLayout((previous) => ({
              ...previous,
              pane: previous.pane === 'workspace' ? 'normal' : 'workspace',
            }))
          }
        >
          {pane === 'workspace' ? 'Restore workspace layout' : 'Maximize workspace'}
        </button>
        {pane === 'inspector' && (
          <button onClick={() => setLayout((previous) => ({ ...previous, pane: 'normal' }))}>
            Restore split layout
          </button>
        )}
      </div>
      {view === 'live' && (
        <>
          <section className="agent-strip" aria-label="Six-agent status">
            {roles.map(([role, name]) => {
              const active = scopedLeases.filter((l) => l.role === role && l.state === 'Active');
              const last = display.feed.events.findLast(
                (e) =>
                  e.actor === role && (!filters.run || eventRun(e, display.links) === filters.run),
              );
              const state = !projectId
                ? 'Unknown'
                : frozen
                  ? 'Frozen snapshot'
                  : roleState(role, scopedLeases, stale);
              return (
                <button
                  key={role}
                  className={'agent ' + (filters.role === role ? 'chosen' : '')}
                  onClick={() => change('role', filters.role === role ? '' : role)}
                >
                  <strong>{name}</strong>
                  <span className={active.length && !stale ? 'live' : 'subtle'}>{state}</span>
                  <span>
                    {active.length
                      ? active.map((l) => l.model).join(', ')
                      : (display.models.find((m) => m.role === role)?.model ?? 'Model unknown')}
                  </span>
                  <small
                    title={
                      active.map((l) => l.referenceId + ' · ' + l.id).join('; ') || last?.label
                    }
                  >
                    {active.length
                      ? active.length +
                        ' active lease(s) · ' +
                        ageAtReadback(active[0].startedUtc, display.checkedUtc)
                      : (last?.label ?? 'No recorded event in view')}
                  </small>
                </button>
              );
            })}
          </section>
          <div className="filters">
            <label>
              <span id="observatory-run-label">Run</span>{' '}
              <select
                aria-labelledby="observatory-run-label"
                value={filters.run}
                onChange={(e) => change('run', e.target.value)}
              >
                <option value="">All project activity</option>
                {runIds.map((id) => (
                  <option key={id} value={id}>
                    {id}
                  </option>
                ))}
              </select>
            </label>
            <label>
              <span id="observatory-actor-label">Actor</span>{' '}
              <select
                aria-labelledby="observatory-actor-label"
                value={filters.role}
                onChange={(e) => change('role', e.target.value)}
              >
                <option value="">All actors</option>
                {roles.map(([id, name]) => (
                  <option key={id} value={id}>
                    {name}
                  </option>
                ))}
                <option>Host</option>
                <option value="HumanOwner">Human owner</option>
              </select>
            </label>
            <label>
              <span id="observatory-category-label">Category</span>{' '}
              <select
                aria-labelledby="observatory-category-label"
                value={filters.category}
                onChange={(e) => change('category', e.target.value)}
              >
                <option value="">All categories</option>
                {['Team', 'Engineering', 'Diagnostics', 'System'].map((c) => (
                  <option key={c}>{c}</option>
                ))}
              </select>
            </label>
            <label>
              Search{' '}
              <input
                value={filters.search}
                onChange={(e) => change('search', e.target.value)}
                placeholder="Kind, ID, actor, label"
              />
            </label>
            <button
              onClick={() => {
                setFilters(defaults);
                setPage(0);
              }}
            >
              Clear filters
            </button>
          </div>
          {filters.run && (
            <p className="notice">
              Run filter uses explicit persisted references only. Unlinked project observations are
              excluded.
            </p>
          )}
        </>
      )}
      {!frozen &&
        (view === 'live' || view === 'debugger') &&
        ((live.liveRounds?.length ?? 0) > 0 || live.liveUnavailable) && (
          <section className="live-rounds" aria-label="Live local inference">
            <h2>Live local inference</h2>
            {live.liveUnavailable && (
              <span className="warning">
                Live counters unavailable; engineering continues independently.
              </span>
            )}
            {(live.liveRounds ?? [])
              .filter((round) => !filters.run || round.runId === filters.run)
              .map((round) => (
                <div key={round.leaseId} className="live-round">
                  <strong>
                    {round.workItemId} · Round {round.round} ·{' '}
                    {round.streaming ? 'Streaming' : 'Nonstreaming'}
                  </strong>
                  <span>
                    {round.state === 'Receiving'
                      ? 'Receiving provider data'
                      : round.state === 'TransportReceived'
                        ? 'Transport received · not source verification'
                        : round.state}
                  </span>
                  <span>
                    {round.frames} frames · {round.wireBytes.toLocaleString()} bytes ·{' '}
                    {round.contentCharacters.toLocaleString()} content characters
                  </span>
                  <small>
                    {(round.elapsedMilliseconds / 1000).toFixed(1)}s at observation · offset{' '}
                    {round.offset} · {round.coalesced} coalesced updates
                  </small>
                </div>
              ))}
            <small>
              Actual provider readback. Partial text withheld; counters are not tokens. No replay
              animation.
            </small>
          </section>
        )}
      <div className={'panes width-' + width + (collapsed ? ' collapsed' : '') + ' pane-' + pane}>
        {view === 'recording' ? (
          <RecordingPanel projectId={projectId} initialInvocationId={recordingInvocation} />
        ) : view === 'history' ? (
          <HistoryPanel projectId={projectId} onSelect={setHistorical} />
        ) : view === 'debugger' ? (
          <DebuggerPanel
            snapshot={display}
            selected={selected}
            onSelect={(event) => {
              setSelected(event);
              setCollapsed(false);
            }}
          />
        ) : view === 'workflow' ? (
          <WorkflowPanel
            projectId={projectId}
            snapshot={display}
            selected={selected}
            onSelect={(event) => {
              setSelected(event);
              setCollapsed(false);
            }}
            mode={workflowMode}
            onMode={setWorkflowMode}
            onFreeze={() => setFrozen((previous) => previous ?? live)}
          />
        ) : (
          <section className="feed" aria-label="Durable activity feed">
            <div className="panel-header">
              <h2>Activity</h2>
              <span>
                {matches.length} matching / {display.feed.events.length} retained in view
              </span>
            </div>
            <div className="pagebar">
              <button
                disabled={currentPage === 0}
                onClick={() => setPage((n) => Math.max(0, n - 1))}
              >
                Newer
              </button>
              <span>
                Page {currentPage + 1} / {maxPage + 1}
              </span>
              <button
                disabled={currentPage === maxPage}
                onClick={() => {
                  if (!frozen) setFrozen(live);
                  setPage((n) => n + 1);
                }}
              >
                Older
              </button>
              <button onClick={() => setPage(0)}>Latest</button>
            </div>
            <div className="scroll">
              {!rows.length && (
                <p className="notice">
                  {projectId
                    ? 'No matching recorded events. Agent activity may be idle, unknown or not yet observed.'
                    : 'Choose a project to read recorded events.'}
                </p>
              )}
              {rows.map((event) => (
                <button
                  className={'event ' + (selected?.sequence === event.sequence ? 'chosen' : '')}
                  key={event.sequence}
                  onClick={() => setSelected(event)}
                >
                  <span className="event-seq">#{event.sequence}</span>
                  <time>{clock(event.createdUtc)}</time>
                  <span className="event-actor">
                    {event.actor}
                    {event.toActor ? ' → ' + event.toActor : ''}
                  </span>
                  <strong>{operationalTrace(event)?.stage ?? event.label}</strong>
                  <small>
                    {event.kind} · {event.origin}
                  </small>
                </button>
              ))}
            </div>
          </section>
        )}
        <section className="inspector" aria-label="Event inspector">
          <div className="panel-header">
            <h2>Inspector</h2>
            <button onClick={() => setCollapsed(!collapsed)}>
              {collapsed ? 'Expand' : 'Collapse'}
            </button>
            {!collapsed && (
              <button
                onClick={() =>
                  setLayout((previous) => ({
                    ...previous,
                    pane: previous.pane === 'inspector' ? 'normal' : 'inspector',
                  }))
                }
              >
                {pane === 'inspector' ? 'Restore inspector' : 'Maximize inspector'}
              </button>
            )}
          </div>
          {!collapsed && (
            <>
              <label className="resize">
                Inspector width{' '}
                <input
                  aria-label="Inspector width"
                  type="range"
                  min="1"
                  max="4"
                  value={width}
                  onChange={(e) => setWidth(Number(e.target.value))}
                />
              </label>
              <div className="scroll">
                {view === 'history' ? (
                  historical ? (
                    <EventDetail
                      event={historical.event}
                      snapshot={{
                        ...display,
                        feed: { ...display.feed, events: historical.events },
                      }}
                      projectId={projectId}
                    />
                  ) : (
                    <p className="notice">Select a persisted history observation.</p>
                  )
                ) : selected ? (
                  <EventDetail event={selected} snapshot={display} projectId={projectId} />
                ) : (
                  <p className="notice">
                    Select a recorded activity event to inspect its persisted metadata.
                  </p>
                )}
              </div>
            </>
          )}
        </section>
      </div>
      <footer>
        <span>
          Cursor #{display.feed.cursor} · {display.feed.evicted} older events outside client window
        </span>
        <span>
          {scopedLeases.filter((l) => l.state === 'Active').length} active leases observed · latest
          200 lease snapshot
        </span>
        <span>Local Ollama · Operational metadata only · No streaming</span>
      </footer>
    </>
  );
}

function HistoryPanel({
  projectId,
  onSelect,
}: {
  projectId: string;
  onSelect: (selection: { event: ActivityEvent; events: ActivityEvent[] } | null) => void;
}) {
  const [prefix, setPrefix] = useState(() => {
    const value = new URLSearchParams(location.search).get('invocation') ?? '';
    return /^[a-f0-9]{32}$/.test(value) ? value : '';
  });
  const [request, setRequest] = useState<{
    prefix: string;
    watermark: number | null;
    before: number | null;
  } | null>(null);
  const [page, setPage] = useState<HistoryPage | null>(null);
  const [detailRequest, setDetailRequest] = useState<{
    id: string;
    watermark: number;
    after: number;
  } | null>(null);
  const [detail, setDetail] = useState<HistoryDetail | null>(null);
  const [status, setStatus] = useState('Request history to begin.');
  const [detailStatus, setDetailStatus] = useState('');
  useEffect(() => {
    if (!request || !projectId) return;
    const abort = new AbortController();
    const params = new URLSearchParams({ limit: '25' });
    if (request.prefix) params.set('prefix', request.prefix);
    if (request.watermark !== null) params.set('watermark', String(request.watermark));
    if (request.before !== null) params.set('before', String(request.before));
    getJson<unknown>(projectPath(projectId) + '/observatory/invocations?' + params, abort.signal)
      .then((raw) => {
        if (abort.signal.aborted) return;
        const result = historyPage(raw, request.watermark, request.before, request.prefix);
        setPage(result);
        setStatus(
          result.invocations.length
            ? 'Persisted history readback'
            : 'No matching persisted invocations',
        );
      })
      .catch(() => {
        if (!abort.signal.aborted) setStatus('History unavailable');
      });
    return () => abort.abort();
  }, [projectId, request]);
  useEffect(() => {
    if (!detailRequest || !projectId) return;
    const abort = new AbortController();
    const params = new URLSearchParams({
      watermark: String(detailRequest.watermark),
      after: String(detailRequest.after),
      limit: '100',
    });
    getJson<unknown>(
      projectPath(projectId) + '/observatory/invocations/' + detailRequest.id + '?' + params,
      abort.signal,
    )
      .then((raw) => {
        if (abort.signal.aborted) return;
        const result = historyDetail(
          raw,
          detailRequest.id,
          detailRequest.watermark,
          detailRequest.after,
        );
        setDetail(result);
        setDetailStatus(
          result.events.length
            ? 'Persisted observations'
            : 'No persisted observations in this page',
        );
      })
      .catch(() => {
        if (!abort.signal.aborted) setDetailStatus('Invocation readback unavailable');
      });
    return () => abort.abort();
  }, [projectId, detailRequest]);
  const load = (next: NonNullable<typeof request>) => {
    setPage(null);
    setDetail(null);
    setDetailRequest(null);
    onSelect(null);
    setStatus('Reading history');
    setDetailStatus('');
    setRequest(next);
  };
  const inspect = (id: string, watermark: number, after = 0) => {
    setDetail(null);
    onSelect(null);
    setDetailStatus('Reading invocation');
    setDetailRequest({ id, watermark, after });
  };
  return (
    <section className="feed" aria-label="Persistent invocation history">
      <div className="panel-header">
        <h2>Persistent invocation history</h2>
        <span>Read only</span>
      </div>
      <p className="notice">
        Independent database readback, not the live or paused client window. Results are bounded to
        a fixed sequence watermark; missing observations are unknown.
      </p>
      <div className="pagebar">
        <label>
          Invocation ID prefix{' '}
          <input value={prefix} maxLength={32} onChange={(e) => setPrefix(e.target.value)} />
        </label>
        <button
          disabled={!projectId || !/^[a-f0-9]{0,32}$/.test(prefix)}
          onClick={() => load({ prefix, watermark: null, before: null })}
        >
          Read history
        </button>
        <button
          disabled={!page || page.nextBefore === null || !request}
          onClick={() => {
            if (page && request && page.nextBefore !== null)
              load({ prefix: request.prefix, watermark: page.watermark, before: page.nextBefore });
          }}
        >
          Older history
        </button>
      </div>
      <div className="scroll debug-tree">
        <p className="notice" role="status">
          {status}
          {page ? ' · Through #' + page.watermark : ''}
        </p>
        {page?.invocations.map((row) => (
          <button
            key={row.invocationId}
            className={
              'debug-invocation ' + (detailRequest?.id === row.invocationId ? 'chosen' : '')
            }
            onClick={() => inspect(row.invocationId, page.watermark)}
          >
            <strong>{row.invocationId}</strong>
            <small>
              #{row.firstSequence}–#{row.lastSequence} · {row.observationCount} recorded
              observations
            </small>
          </button>
        ))}
        {detailRequest && (
          <section aria-label="Persisted invocation observations">
            <h3>{detailRequest.id}</h3>
            <p className="notice">{detailStatus}</p>
            {detail?.events.map((event) => (
              <button
                className="debug-step"
                key={event.sequence}
                onClick={() => onSelect({ event, events: detail.events })}
              >
                #{event.sequence} · {operationalTrace(event)?.stage} · Round{' '}
                {operationalTrace(event)?.round}
              </button>
            ))}
            <button
              disabled={!detail || detail.nextAfter === null}
              onClick={() => {
                if (detail && detail.nextAfter !== null)
                  inspect(detailRequest.id, detailRequest.watermark, detail.nextAfter);
              }}
            >
              Next observations
            </button>
            <button onClick={() => inspect(detailRequest.id, detailRequest.watermark)}>
              First observations
            </button>
          </section>
        )}
      </div>
    </section>
  );
}

function DebuggerPanel({
  snapshot,
  selected,
  onSelect,
}: {
  snapshot: ObservationSnapshot;
  selected: ActivityEvent | null;
  onSelect: (event: ActivityEvent) => void;
}) {
  const [query, setQuery] = useState('');
  const [page, setPage] = useState(0);
  const [mode, setMode] = useState<'tree' | 'chronological'>('tree');
  const [role, setRole] = useState('');
  const groups = useMemo(
    () => invocationGroups(snapshot.feed.events, snapshot.links),
    [snapshot.feed.events, snapshot.links],
  );
  const matches = useMemo(
    () => findInvocations(groups, query).filter((group) => !role || group.role === role),
    [groups, query, role],
  );
  const limit = 25;
  const maxPage = Math.max(0, Math.ceil(matches.length / limit) - 1);
  const currentPage = Math.min(page, maxPage);
  const shown = matches.slice(currentPage * limit, (currentPage + 1) * limit);
  const [focusId, setFocusId] = useState<string | null>(null);
  const chosenId =
    (selected && operationalTrace(selected) ? selected.referenceId : null) ?? focusId;
  const focus = shown.find((group) => group.id === chosenId) ?? shown[0];
  const stepButton = (event: ActivityEvent) => {
    const trace = operationalTrace(event)!;
    return (
      <button
        className={'debug-step ' + (selected?.sequence === event.sequence ? 'chosen' : '')}
        key={event.sequence}
        onClick={() => onSelect(event)}
      >
        <span>
          #{event.sequence} · {trace.stage}
        </span>
        <small>
          Attempt {trace.attempt} · {clock(event.createdUtc)}
        </small>
      </button>
    );
  };
  return (
    <section className="feed" aria-label="Agent debugger">
      <div className="panel-header">
        <h2>Agent Debugger</h2>
        <span>{matches.length} observed invocations</span>
      </div>
      <p className="notice">
        Current retained activity window only. Missing or evicted evidence is unknown. No protected
        content.
      </p>
      <div className="pagebar">
        <label>
          Search invocations{' '}
          <input
            value={query}
            onChange={(e) => {
              setQuery(e.target.value);
              setPage(0);
              setFocusId(null);
            }}
            placeholder="Invocation, work, job, model, stage or lease"
          />
        </label>
        <label>
          Role{' '}
          <select
            value={role}
            onChange={(e) => {
              setRole(e.target.value);
              setPage(0);
              setFocusId(null);
            }}
          >
            <option value="">All six roles</option>
            {roles.map(([id, name]) => (
              <option key={id} value={id}>
                {name}
              </option>
            ))}
          </select>
        </label>
        <button aria-pressed={mode === 'tree'} onClick={() => setMode('tree')}>
          Invocation tree
        </button>
        <button aria-pressed={mode === 'chronological'} onClick={() => setMode('chronological')}>
          Chronological
        </button>
      </div>
      <div className="pagebar">
        <button disabled={currentPage === 0} onClick={() => setPage((n) => Math.max(0, n - 1))}>
          Newer invocations
        </button>
        <span>
          Page {currentPage + 1} / {maxPage + 1}
        </span>
        <button disabled={currentPage === maxPage} onClick={() => setPage((n) => n + 1)}>
          Older invocations
        </button>
      </div>
      <div className="scroll debug-tree">
        {!shown.length && (
          <p className="notice">No matching invocation observations in this window.</p>
        )}
        {shown.map((group) => (
          <div className="debug-group" key={group.id}>
            <button
              className={'debug-invocation ' + (focus?.id === group.id ? 'chosen' : '')}
              aria-expanded={focus?.id === group.id}
              onClick={() => {
                setFocusId(group.id);
                onSelect(group.steps[0].event);
              }}
            >
              <strong>
                {roles.find(([id]) => id === group.role)?.[1] ?? group.role} ·{' '}
                {group.operation ?? 'Operation unavailable'}
              </strong>
              <small>{group.id}</small>
              <span>{group.workReference ?? 'Work reference unavailable or conflicting'}</span>
              {group.jobId && <small>Job {group.jobId}</small>}
              <small>
                {group.outcome} · {group.steps.length} observed steps · #{group.firstSequence}–#
                {group.lastSequence}
              </small>
            </button>
            {focus?.id === group.id &&
              (mode === 'tree'
                ? group.rounds.map((round) => (
                    <details key={round.round} open>
                      <summary>
                        {round.round === 0 ? 'Invocation lifecycle' : 'Round ' + round.round} ·{' '}
                        {round.steps.length} observations
                      </summary>
                      {round.steps.map((step) => stepButton(step.event))}
                    </details>
                  ))
                : group.steps.map((step) => stepButton(step.event)))}
          </div>
        ))}
      </div>
    </section>
  );
}

function EventDetail({
  event,
  snapshot,
  projectId,
}: {
  event: ActivityEvent;
  snapshot: ObservationSnapshot;
  projectId: string;
}) {
  const trace = operationalTrace(event);
  const provider = providerMetadata(event);
  const operation = trace ? observedOperation(event) : null;
  const context = contextManifest(event);
  const selectedContext = roleContext(event);
  const decision = decisionReceipt(event);
  const invocationEvent =
    event.kind === 'ObservatoryInvocationObserved' &&
    event.referenceType === 'ObservatoryInvocation';
  const related = invocationEvent
    ? snapshot.feed.events.filter(
        (e) =>
          e.kind === 'ObservatoryInvocationObserved' &&
          e.referenceType === 'ObservatoryInvocation' &&
          e.referenceId === event.referenceId,
      )
    : [];
  const binding = observedWorkBinding(event);
  const group = trace
    ? invocationGroups(
        related.some((e) => e.sequence === event.sequence) ? related : [...related, event],
        snapshot.links,
      )[0]
    : undefined;
  const consistent =
    binding &&
    group &&
    group.workReference === workReference(binding) &&
    group.jobId === binding.jobId
      ? binding
      : null;
  const roundLink = invocationRoundLink(group, event);
  const linkedLeaseId = roundLink ? operationalTrace(roundLink)?.leaseId : null;
  const leaseId = invocationEvent
    ? linkedLeaseId
    : event.referenceType === 'OllamaRequest'
      ? event.referenceId
      : null;
  const cachedLease = leaseId ? snapshot.links.get(leaseId) : undefined;
  const lease =
    cachedLease &&
    cachedLease.role === event.actor &&
    cachedLease.model === event.model &&
    (cachedLease.sourceSha256 === undefined || cachedLease.sourceSha256 === event.sourceSha256)
      ? cachedLease
      : undefined;
  const savedKnowledge = roundLink
    ? knowledgeSaveEvidence(roundLink, lease, snapshot.feed.events)
    : null;
  const savedArtifact = roundLink
    ? roleArtifactEvidence(roundLink, lease, snapshot.feed.events)
    : null;
  const currentModel = snapshot.models.find((m) => m.role === event.actor);
  const receiptLease =
    event.actor === 'SoftwareEngineer' &&
    /^[a-f0-9]{32}$/.test(leaseId ?? '') &&
    (roundLink || (!invocationEvent && lease))
      ? leaseId
      : null;
  const fields = [
    ['Sequence', String(event.sequence)],
    ['Kind', event.kind],
    ['Category', event.category],
    ['Origin', event.origin],
    ['Actor', event.actor],
    ['Recipient', event.toActor],
    ['Created UTC', event.createdUtc],
    ['Reference type', event.referenceType],
    ['Reference ID', event.referenceId],
    [
      'Reference sequence',
      event.referenceSequence == null ? null : String(event.referenceSequence),
    ],
    ['Explicit run ID', trace ? (consistent?.runId ?? null) : eventRun(event, snapshot.links)],
    ...(trace
      ? [
          ['Assigned work item', consistent?.workItemId ?? null],
          ['Durable job ID', consistent?.jobId ?? null],
          ['Observed work reference', group?.workReference],
        ]
      : []),
    ['Observed model', event.model],
    ['Current configured role model', currentModel?.model],
    ['Current model configuration source', currentModel?.source],
    ['Current model override', currentModel ? (currentModel.overridden ? 'Yes' : 'No') : null],
    ['Source SHA-256', event.sourceSha256],
    ...(operation
      ? [
          ['Observed operation', operation.id],
          ['Observation path', operation.path],
          ['Purpose', operation.purpose],
          ['Contract / bound operation', operationContract(operation.id)?.[0]],
          ['Current operation source pointer', operationContract(operation.id)?.[1]],
          ['Work reference SHA-256', operation.referenceSha256],
          ['Knowledge context SHA-256', operation.knowledgeContextSha256],
          ['Host policy and role instruction SHA-256', operation.policySha256],
          [
            'Observed contract attempt limit',
            operation.maxAttempts == null ? null : String(operation.maxAttempts),
          ],
          [
            'Observed contract consultation limit',
            operation.maxConsultations == null ? null : String(operation.maxConsultations),
          ],
          ['Bound recheck job ID', operation.jobId],
        ]
      : []),
    ['Lease state (at readback)', lease?.state],
    ['Lease work reference', lease?.referenceId],
    ['Observed lease model digest', lease?.modelDigest],
    ['Observed accepted response SHA-256', lease?.responseSha256],
    ['Invocation outcome', group?.outcome],
    ['Lease started UTC', lease?.startedUtc],
    ['Lease finished UTC', lease?.finishedUtc],
    ...(trace
      ? [
          ['Invocation ID', event.referenceId],
          ['Observed stage', trace.stage],
          ['Model round', String(trace.round)],
          ['Correction attempt', String(trace.attempt)],
          ['Linked lease ID', trace.leaseId],
          [
            'Host message count',
            trace.hostMessageCount == null ? null : String(trace.hostMessageCount),
          ],
        ]
      : []),
  ];
  return (
    <div className="details">
      <h3>{event.label}</h3>
      <dl>
        {fields.map(([key, value]) => (
          <div key={key}>
            <dt>{key}</dt>
            <dd>{value ?? 'Unavailable'}</dd>
          </div>
        ))}
      </dl>
      {trace && implementationPointer(trace.stage, operation?.path === 'DirectRound') && (
        <section aria-label="Implementation reference">
          <h3>Current implementation reference</h3>
          <p className="notice">
            {implementationPointer(trace.stage, operation?.path === 'DirectRound')}
          </p>
          <p className="notice">
            Current code reference only; running build revision is not established.
          </p>
        </section>
      )}
      {group?.identityConflict && (
        <p role="alert">Conflicting invocation evidence. Lease and artifact joins are withheld.</p>
      )}
      {trace && (
        <>
          <h3>Retained invocation observations</h3>
          <p className="notice">
            Only recorded stages in the current inspected event window or history page. Missing
            stages are unknown; this is not a complete trace or a commit receipt.
          </p>
          <ol>
            {related
              .filter((e) => operationalTrace(e))
              .slice(-100)
              .map((e) => {
                const fact = operationalTrace(e)!;
                return (
                  <li key={e.sequence}>
                    #{e.sequence} · Round {fact.round} · Attempt {fact.attempt} · {fact.stage}
                  </li>
                );
              })}
          </ol>
          {related.length > 100 && <p>Showing the latest 100 invocation observations.</p>}
        </>
      )}
      {decision && (
        <section aria-label="Structured decision receipt">
          <h3>Host decision</h3>
          <dl>
            {[
              ['Decision phase', decision.phase],
              ['Decision outcome', decision.outcome],
              ['Error code', decision.code],
              ['Rejection category', decision.category],
              ['Atlas operation', decision.tool],
              ['Atlas source revision', decision.sourceRevision],
              ['Atlas result count', decision.resultCount],
              ['Consultation ordinal', decision.consultationOrdinal],
              ['Consultation limit', decision.consultationLimit],
              [
                'Retry disposition',
                decision.willRetry === null
                  ? null
                  : decision.willRetry
                    ? 'Correction appended or another attempt permitted'
                    : 'No retry',
              ],
            ].map(([name, value]) => (
              <div key={String(name)}>
                <dt>{name}</dt>
                <dd>{value == null ? 'Unavailable / not applicable' : String(value)}</dd>
              </div>
            ))}
          </dl>
          <p className="notice">
            Host decision evidence only. Atlas arguments/results and rejected response text are not
            captured. Acceptance is not source persistence or verification.
          </p>
        </section>
      )}
      {context && (
        <section aria-label="Semantic context manifest">
          <h3>Host context selection</h3>
          <p className="notice">
            Ordered host message categories before framework serialization. Source hashes identify
            saved files; paths and content are not captured. Character counts are not token counts.
          </p>
          <ol>
            {context.categories.map((category, i) => (
              <li key={i}>{category}</li>
            ))}
          </ol>
          <dl>
            {[
              ['Plan SHA-256', context.planSha256],
              ['Specification SHA-256', context.specificationSha256],
              ['Architecture SHA-256', context.architectureSha256],
              [
                'Selection profile',
                context.launchPreparation ? 'Launch preparation' : 'Standard implementation',
              ],
            ].map(([name, value]) => (
              <div key={String(name)}>
                <dt>{name}</dt>
                <dd>{String(value)}</dd>
              </div>
            ))}
          </dl>
          <p>
            Source budget: {context.totalBudget} characters total · {context.perFileLimit} per file
          </p>
          <ol>
            {context.sourceFiles.map((file, i) => (
              <li key={i}>
                {file.includedCharacters === file.originalCharacters
                  ? 'Included'
                  : file.includedCharacters === 0
                    ? 'Content omitted'
                    : 'Truncated'}
                {' · ' +
                  file.includedCharacters +
                  ' / ' +
                  file.originalCharacters +
                  ' characters · ' +
                  file.reason}
                <p>{file.sha256}</p>
              </li>
            ))}
          </ol>
          {context.sourceFiles.length === 0 && <p>No prior source files supplied.</p>}
        </section>
      )}
      {selectedContext && (
        <section aria-label="Role context selection">
          <h3>Actual host-selected message categories</h3>
          <p className="notice">
            Fixed host envelope categories in constructed message order. Content and model reasoning
            are not captured.
          </p>
          <ol>
            {selectedContext.map((category, i) => (
              <li key={i}>{category}</li>
            ))}
          </ol>
        </section>
      )}
      {trace && !context && !selectedContext && (
        <p className="notice">
          Semantic context selection manifest unavailable for this observation. Recorded message
          counts and provider metadata do not establish selected content.
        </p>
      )}
      {provider && (
        <section aria-label="Local provider metadata">
          <h3>Actual prepared Ollama request</h3>
          <p className="notice">
            Metadata from the serialized conversation. Delivery is unknown for a failed or cancelled
            request. Character counts are not token counts.
          </p>
          <ol>
            {provider.messages.map((message, index) => (
              <li key={index}>
                {message.role} · {message.characters} characters
              </li>
            ))}
          </ol>
          <dl>
            {[
              ['Request bytes (UTF-8)', String(provider.requestBytes)],
              ['Transport outcome', provider.outcome],
              ['HTTP status', provider.httpStatus],
              ['done', provider.completion?.done],
              [
                'Wire mode',
                provider.wire ? (provider.wire.streaming ? 'Streaming' : 'Nonstreaming') : null,
              ],
              ['Wire bytes', provider.wire?.bytes],
              ['Complete frames', provider.wire?.frames],
              ['Assembled answer characters', provider.wire?.answerCharacters],
              ['done_reason', provider.completion?.doneReason],
              ['prompt_eval_count', provider.completion?.promptEvalCount],
              ['eval_count', provider.completion?.evalCount],
              ['total_duration (ns)', provider.completion?.totalDuration],
              ['load_duration (ns)', provider.completion?.loadDuration],
              ['prompt_eval_duration (ns)', provider.completion?.promptEvalDuration],
              ['eval_duration (ns)', provider.completion?.evalDuration],
            ].map(([name, value]) => (
              <div key={String(name)}>
                <dt>{name}</dt>
                <dd>{value == null ? 'Unavailable' : String(value)}</dd>
              </div>
            ))}
          </dl>
          <p className="notice">
            Provider-reported metadata; unknown stop reasons are classified as other. Transport
            outcome is not contract validation.
          </p>
        </section>
      )}
      {savedArtifact && (
        <section aria-label="Persisted role artifact evidence">
          <h3>Historical role artifact evidence</h3>
          <p className="notice">
            Exact persisted activity linked by accepted lease and response hash. A recorded proposal
            is not authority; static review is not execution or verification.
          </p>
          <dl>
            {[
              ['Evidence sequence', String(savedArtifact.sequence)],
              ['Recorded event', savedArtifact.kind],
              ['Artifact type', savedArtifact.referenceType],
              ['Artifact ID', savedArtifact.artifactId],
              ['Recorded recipient', savedArtifact.toActor],
              ['Model digest', savedArtifact.modelDigest],
              ['Response SHA-256', savedArtifact.responseSha256],
            ].map(([name, value]) => (
              <div key={name}>
                <dt>{name}</dt>
                <dd>{value ?? 'Not applicable'}</dd>
              </div>
            ))}
          </dl>
        </section>
      )}
      {savedKnowledge && (
        <section aria-label="Committed knowledge provenance">
          <h3>Historical knowledge-backed artifact save</h3>
          <p className="notice">
            Exact committed receipt joined to the observed lease. This does not prove semantic
            reliance, current approval, or verification.
          </p>
          <dl>
            {[
              ['Evidence sequence', String(savedKnowledge.sequence)],
              ['Artifact type', savedKnowledge.artifactType],
              ['Artifact SHA-256', savedKnowledge.artifactSha256],
              ['Context SHA-256', savedKnowledge.contextSha256],
              ['Accepted lease', savedKnowledge.leaseId],
              ['Model digest', savedKnowledge.modelDigest],
              ['Response SHA-256', savedKnowledge.responseSha256],
              ['Supplied citation count', String(savedKnowledge.citationCount)],
            ].map(([name, value]) => (
              <div key={name}>
                <dt>{name}</dt>
                <dd>{value}</dd>
              </div>
            ))}
          </dl>
        </section>
      )}
      {roundLink &&
        linkedLeaseId &&
        operation &&
        ordinaryArtifactOperation(operation.id) &&
        event.model &&
        operationalTrace(roundLink) &&
        roundLink.referenceId && (
          <OrdinaryArtifactPanel
            key={projectId + ':' + roundLink.referenceId + ':' + linkedLeaseId}
            scope={{
              projectId,
              invocationId: roundLink.referenceId,
              leaseId: linkedLeaseId,
              round: operationalTrace(roundLink)!.round,
              attempt: operationalTrace(roundLink)!.attempt,
              operation: operation.id,
              role: event.actor,
              model: event.model,
              referenceSha256: operation.referenceSha256,
              sourceSha256: event.sourceSha256,
            }}
          />
        )}
      {roundLink &&
        linkedLeaseId &&
        operation?.id === 'LineageRecheck' &&
        operation.jobId &&
        event.model &&
        event.sourceSha256 && (
          <LineageReceiptPanel
            key={
              projectId +
              ':' +
              operation.jobId +
              ':' +
              linkedLeaseId +
              ':' +
              operation.referenceSha256
            }
            projectId={projectId}
            jobId={operation.jobId}
            leaseId={linkedLeaseId}
            role={event.actor}
            model={event.model}
            referenceSha256={operation.referenceSha256}
            sourceSha256={event.sourceSha256}
          />
        )}
      {roundLink &&
        linkedLeaseId &&
        operation?.id === 'RepairRecheck' &&
        operation.jobId &&
        event.model &&
        event.sourceSha256 && (
          <OrdinaryRecheckPanel
            key={
              projectId +
              ':' +
              operation.jobId +
              ':' +
              linkedLeaseId +
              ':' +
              operation.referenceSha256
            }
            projectId={projectId}
            jobId={operation.jobId}
            leaseId={linkedLeaseId}
            role={event.actor}
            model={event.model}
            referenceSha256={operation.referenceSha256}
            sourceSha256={event.sourceSha256}
          />
        )}
      {receiptLease && (
        <SourceReceipt
          key={projectId + ':' + receiptLease}
          projectId={projectId}
          leaseId={receiptLease}
        />
      )}
      <p className="notice">
        Transport acceptance is not contract validation, source persistence or independent
        verification. Raw payload and protected content are not displayed.
      </p>
    </div>
  );
}

function SourceReceipt({ projectId, leaseId }: { projectId: string; leaseId: string }) {
  const [request, setRequest] = useState(0);
  const [receipt, setReceipt] = useState<SourceWriteReceipt | null>(null);
  const [status, setStatus] = useState('Not requested');
  useEffect(() => {
    if (!request) return;
    const abort = new AbortController();
    setReceipt(null);
    setStatus('Reading current persisted evidence');
    getJson<unknown>(projectPath(projectId) + '/observatory/source-writes/' + leaseId, abort.signal)
      .then((value) => {
        if (abort.signal.aborted) return;
        const parsed = sourceWriteReceipt(value, leaseId);
        setReceipt(parsed);
        setStatus(parsed ? 'Persisted source · not verified' : 'Invalid or unavailable receipt');
      })
      .catch((error) => {
        if (!abort.signal.aborted)
          setStatus(
            error instanceof ApiError && error.status === 404
              ? 'No matching persisted provenance available at readback'
              : 'Source receipt readback unavailable',
          );
      });
    return () => abort.abort();
  }, [projectId, leaseId, request]);
  return (
    <section aria-label="Source persistence receipt">
      <h3>Authoritative source persistence</h3>
      <p className="notice">
        Explicit current database readback; independent of the frozen activity snapshot. Missing
        evidence is not proof of rejection or a successful save.
      </p>
      <button onClick={() => setRequest((n) => n + 1)}>Read persisted source receipt</button>
      <p>{status}</p>
      {receipt && (
        <dl>
          {[
            ['Source write sequence', String(receipt.sequence)],
            ['Receipt run ID', receipt.runId],
            ['Work item ID', receipt.workItemId],
            ['Receipt lease ID', receipt.leaseId],
            ['Approved plan SHA-256', receipt.planSha256],
            ['Before source SHA-256', receipt.beforeSourceSha256],
            ['After source SHA-256', receipt.afterSourceSha256],
            ['Changes SHA-256', receipt.changesSha256],
            ['Model digest', receipt.modelDigest],
            ['Response SHA-256', receipt.responseSha256],
            ...(receipt.repair
              ? [
                  ['Repair job', receipt.repair.jobId],
                  ['Repair mode', receipt.repair.mode],
                  ['Repair binding SHA-256', receipt.repair.bindingSha256],
                  ['Parent run', receipt.repair.parentRunId],
                  ['Parent source SHA-256', receipt.repair.parentSourceSha256],
                  ['Parent lineage SHA-256', receipt.repair.parentLineageSha256],
                  ['Child lineage SHA-256', receipt.repair.childLineageSha256],
                  [
                    'Atomic stage',
                    receipt.repair.stage === null
                      ? 'Not applicable'
                      : receipt.repair.stage + ' / ' + receipt.repair.stageCount,
                  ],
                  ['Recorded decision', receipt.repair.decisionId ?? 'Not applicable'],
                  ['Recorded session', receipt.repair.sessionId ?? 'Not applicable'],
                  ['Admission SHA-256', receipt.repair.admissionSha256 ?? 'Not applicable'],
                ]
              : []),
          ].map(([name, value]) => (
            <div key={name}>
              <dt>{name}</dt>
              <dd>{value}</dd>
            </div>
          ))}
        </dl>
      )}
    </section>
  );
}

function LineageReceiptPanel({
  projectId,
  jobId,
  leaseId,
  role,
  model,
  referenceSha256,
  sourceSha256,
}: {
  projectId: string;
  jobId: string;
  leaseId: string;
  role: string;
  model: string;
  referenceSha256: string;
  sourceSha256: string;
}) {
  const [request, setRequest] = useState(0);
  const [receipt, setReceipt] = useState<LineageReceipt | null>(null);
  const [status, setStatus] = useState('Not requested');
  useEffect(() => {
    if (!request) return;
    const abort = new AbortController();
    setReceipt(null);
    setStatus('Reading persisted independent recheck');
    getJson<unknown>(
      projectPath(projectId) + '/observatory/lineage-rechecks/' + jobId + '/' + leaseId,
      abort.signal,
    )
      .then((value) => {
        if (abort.signal.aborted) return;
        const parsed = lineageReceipt(value, {
          jobId,
          leaseId,
          role,
          model,
          referenceSha256,
          sourceSha256,
        });
        setReceipt(parsed);
        setStatus(
          parsed ? 'Persisted static recheck · not verified' : 'Conflicting or unavailable receipt',
        );
      })
      .catch(() => {
        if (!abort.signal.aborted) setStatus('No matching receipt available at readback');
      });
    return () => abort.abort();
  }, [projectId, jobId, leaseId, role, model, referenceSha256, sourceSha256, request]);
  return (
    <section aria-label="Independent lineage recheck receipt">
      <h3>Historical independent recheck and handoff</h3>
      <p className="notice">
        Exact persisted evidence. No inference, current authority, issue closure or execution
        verification is established.
      </p>
      <button onClick={() => setRequest((n) => n + 1)}>Read persisted recheck receipt</button>
      <p>{status}</p>
      {receipt && (
        <dl>
          {[
            ['Recheck job ID', receipt.jobId],
            ['Recheck job state at readback', receipt.jobState],
            ['Repair job ID', receipt.repairJobId],
            ['Accepted lease', receipt.leaseId],
            ['Static verdict', receipt.verdict],
            ['Recheck binding SHA-256', receipt.bindingSha256],
            ['Verdicts SHA-256', receipt.verdictsSha256],
            ['Proposal SHA-256', receipt.proposalSha256],
            ['Model digest', receipt.modelDigest],
            ['Response SHA-256', receipt.responseSha256],
            ['Parent run', receipt.parentRunId],
            ['Parent source SHA-256', receipt.parentSourceSha256],
            ['Parent lineage SHA-256', receipt.parentLineageSha256],
            ['Child run', receipt.childRunId],
            ['Child source SHA-256', receipt.childSourceSha256],
            ['Child lineage SHA-256', receipt.childLineageSha256],
            ['Historical handoff receipt SHA-256', receipt.handoff?.receiptSha256],
            ['Previous session', receipt.handoff?.previousSessionId],
            ['Child session', receipt.handoff?.childSessionId],
            ['Admission ordinal', receipt.handoff?.admission],
          ].map(([name, value]) => (
            <div key={String(name)}>
              <dt>{name}</dt>
              <dd>{value ?? 'Unavailable / not applicable'}</dd>
            </div>
          ))}
        </dl>
      )}
    </section>
  );
}

function OrdinaryRecheckPanel({
  projectId,
  jobId,
  leaseId,
  role,
  model,
  referenceSha256,
  sourceSha256,
}: {
  projectId: string;
  jobId: string;
  leaseId: string;
  role: string;
  model: string;
  referenceSha256: string;
  sourceSha256: string;
}) {
  const [request, setRequest] = useState(0);
  const [receipt, setReceipt] = useState<OrdinaryRecheckReceipt | null>(null);
  const [status, setStatus] = useState('Not requested');
  useEffect(() => {
    if (!request) return;
    const abort = new AbortController();
    setReceipt(null);
    setStatus('Reading persisted recheck batch');
    getJson<unknown>(
      projectPath(projectId) + '/observatory/ordinary-rechecks/' + jobId + '/' + leaseId,
      abort.signal,
    )
      .then((value) => {
        if (abort.signal.aborted) return;
        const parsed = ordinaryRecheckReceipt(value, {
          jobId,
          leaseId,
          role,
          model,
          referenceSha256,
          sourceSha256,
        });
        setReceipt(parsed);
        setStatus(
          parsed ? 'Persisted static recheck · not verified' : 'Conflicting or unavailable receipt',
        );
      })
      .catch(() => {
        if (!abort.signal.aborted) setStatus('No matching receipt available at readback');
      });
    return () => abort.abort();
  }, [projectId, jobId, leaseId, role, model, referenceSha256, sourceSha256, request]);
  return (
    <section aria-label="Ordinary independent recheck receipt">
      <h3>Historical independent recheck batch</h3>
      <p className="notice">
        Exact persisted batch and original finding identities. No issue closure or execution
        verification.
      </p>
      <button onClick={() => setRequest((n) => n + 1)}>Read persisted recheck batch</button>
      <p>{status}</p>
      {receipt && (
        <>
          <dl>
            {[
              ['Recheck job', receipt.jobId],
              ['Repair job', receipt.repairJobId],
              ['Accepted lease', receipt.leaseId],
              ['Job state at readback', receipt.jobState],
              ['Model digest', receipt.modelDigest],
              ['Response SHA-256', receipt.responseSha256],
              ['Source SHA-256', receipt.sourceSha256],
              ['Lineage SHA-256', receipt.lineageSha256],
              ['Verdicts SHA-256', receipt.verdictsSha256],
            ].map(([name, value]) => (
              <div key={name}>
                <dt>{name}</dt>
                <dd>{value}</dd>
              </div>
            ))}
          </dl>
          <ol>
            {receipt.findings.map((finding, i) => (
              <li key={i}>
                {finding.reviewId} · finding {finding.findingIndex} · {finding.verdict}
                <p>{finding.pathSha256}</p>
              </li>
            ))}
          </ol>
        </>
      )}
    </section>
  );
}

function OrdinaryArtifactPanel({ scope }: { scope: OrdinaryArtifactScope }) {
  const [request, setRequest] = useState(0);
  const [receipt, setReceipt] = useState<OrdinaryArtifactReceipt | null>(null);
  const [status, setStatus] = useState('Not requested');
  const {
    projectId,
    invocationId,
    leaseId,
    round,
    attempt,
    operation,
    role,
    model,
    referenceSha256,
    sourceSha256,
  } = scope;
  useEffect(() => {
    if (!request) return;
    const abort = new AbortController();
    setReceipt(null);
    setStatus('Reading persisted artifact evidence');
    getJson<unknown>(
      projectPath(projectId) + '/observatory/artifacts/' + invocationId + '/' + leaseId,
      abort.signal,
    )
      .then((value) => {
        if (abort.signal.aborted) return;
        const parsed = ordinaryArtifactReceipt(value, {
          projectId,
          invocationId,
          leaseId,
          round,
          attempt,
          operation,
          role,
          model,
          referenceSha256,
          sourceSha256,
        });
        setReceipt(parsed);
        setStatus(
          parsed
            ? 'Persisted historical evidence · not verified'
            : 'Conflicting or unavailable receipt',
        );
      })
      .catch(() => {
        if (!abort.signal.aborted) setStatus('No matching artifact receipt available at readback');
      });
    return () => abort.abort();
  }, [
    projectId,
    invocationId,
    leaseId,
    round,
    attempt,
    operation,
    role,
    model,
    referenceSha256,
    sourceSha256,
    request,
  ]);
  return (
    <section aria-label="Ordinary artifact persistence receipt">
      <h3>Historical ordinary artifact and handoff</h3>
      <p className="notice">
        Explicit durable readback of the exact accepted round and saved artifact, independent of
        live lease cache. A missing receipt is unknown, not rejection. No verification or execution
        authority is established.
      </p>
      <button onClick={() => setRequest((n) => n + 1)}>Read persisted artifact receipt</button>
      <p>{status}</p>
      {receipt && (
        <>
          <dl>
            {[
              ['Artifact type', receipt.artifactType],
              ['Artifact identity', receipt.artifactId],
              ['Artifact ordinal', receipt.artifactSequence],
              ['Artifact SHA-256', receipt.artifactSha256],
              ['Receipt sequence', receipt.evidenceSequence],
              ['Accepted lease', receipt.leaseId],
              ['Model digest', receipt.modelDigest],
              ['Accepted response SHA-256', receipt.responseSha256],
            ].map(([name, value]) => (
              <div key={String(name)}>
                <dt>{name}</dt>
                <dd>{value ?? 'Unavailable / not applicable'}</dd>
              </div>
            ))}
          </dl>
          {receipt.status === 'PersistedManifestDecision' && (
            <p className="notice">
              The manifest decision note is persisted. The hash identifies the validated selection
              at save; the legacy full manifest was not stored.
            </p>
          )}
          <h4>Recorded handoffs</h4>
          {receipt.handoffs.length === 0 ? (
            <p>No matching handoff recorded or retained.</p>
          ) : (
            <ol>
              {receipt.handoffs.map((h) => (
                <li key={h.sequence}>
                  #{h.sequence} · {h.kind} · {h.actor} to {h.recipient}
                </li>
              ))}
            </ol>
          )}
        </>
      )}
    </section>
  );
}
