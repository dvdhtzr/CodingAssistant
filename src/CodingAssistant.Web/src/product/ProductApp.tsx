import { OwnerFlowPanel } from './OwnerFlowPanel.tsx';
import { TeamFlowPanel } from './TeamFlowPanel.tsx';
import { HistoryFlowPanel } from './HistoryFlowPanel.tsx';
import { useCallback, useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { ApiError } from '../shared/api';
import { ProductClient } from './client';
import { useProductActivity, type ActivityState } from './activity';
import {
  navigationHash,
  observeDestinations,
  primaryDestinations,
  readNavigation,
  resourceDestinations,
  type Destination,
  type Navigation,
  type Project,
} from './model';
import { ProjectScope, useProjectRecord, useProjectScope } from './scope';
import { createMutationLedger, type MutationLedger } from './mutationLedger';
import { useOwnerAction } from './ownerAction';
import { useJourney } from './journeyReadback';
import { JourneyGuide } from './JourneyGuide';
import {
  CoordinationPanel,
  useCoordination,
  coordinationJourney,
  coordinationPending,
} from './CoordinationPanel';
import { activeGrant } from './coordinationGrantModel';
import { journeyAnchor, landingDestination } from './journeyPresentation';
import type { JourneyState } from './journeyModel';
import { CreateProject, DeleteProject, ResetWorkflow } from './ProjectForms';
import { Conversation } from './Conversation';
import { Planning } from './Planning';
import {
  FloorScope,
  EngineeringFloor,
  FloorDetail,
  FloorSide,
  TeamConversation,
  useFloor,
} from './FloorWorkspace';
import { WorkstationShell } from './WorkstationShell';
import { ConsoleScope, DiagnosticConsole, usePublishConsoleJourney } from './DiagnosticConsole';
import { StreamScope } from './consoleStream';
import { SessionLog } from './SessionLog';
import { TopologyCanvas } from './TopologyCanvas';
import { collaborationLanding } from './collaborationPresentation';
import { Engineering } from './Engineering';
import { Quality } from './Quality';
import { EmbeddedCapability } from './EmbeddedCapability';
import { ObservatoryPane } from './ObservatoryPane';
import { OpenGitHubProject } from './OpenGitHubProject';
import { CodeGuide, useImports } from './CodeGuide';
import { ObservationHistory } from './ObservationHistory';
import { TeamPanel } from './TeamPanel';
import { historyFilterMatches, type HistoryFilter } from './historyModel';
import type { RoleOperation } from '../knowledge/knowledgeApi';
import type { ProductSchemas } from './generated/product.generated';

type Features = ProductSchemas['FeatureAvailabilityView'];
const enabledDestinations = new Set<Destination>([
  'journey',
  'collaborate',
  'floor',
  'team',
  'home',
  'guide',
  'conversation',
  'planning',
  'engineering',
  'quality',
  'activity',
  'observatory',
  'coordination',
  'knowledge',
  'mcp',
]);
function available(dest: Destination, features: Features) {
  return (
    enabledDestinations.has(dest) &&
    (dest !== 'knowledge' || features.knowledgeEnabled) &&
    (dest !== 'mcp' || features.mcpFixtureEnabled) &&
    // The Observatory panes read the same gated Host readback as the standalone route.
    (!['observatory', 'coordination'].includes(dest) || features.observatoryEnabled)
  );
}

function useNavigation() {
  const [nav, setNav] = useState<Navigation>(() => readNavigation(location.hash));
  useEffect(() => {
    const read = () => setNav(readNavigation(location.hash));
    window.addEventListener('hashchange', read);
    return () => window.removeEventListener('hashchange', read);
  }, []);
  const navigate = useCallback((next: Navigation) => {
    location.hash = navigationHash(next);
    setNav(next);
  }, []);
  return { nav, navigate };
}

function initialTheme(): 'dark' | 'light' {
  try {
    if (localStorage.getItem('ca-v9-theme') === 'light') return 'light';
    if (localStorage.getItem('ca-v9-theme') === 'dark') return 'dark';
  } catch {
    /* preference only */
  }
  return matchMedia('(prefers-color-scheme: light)').matches ? 'light' : 'dark';
}

function SignIn({ onSignIn, error }: { onSignIn: (token: string | null) => void; error: string }) {
  const [token, setToken] = useState('');
  function submit(event: FormEvent) {
    event.preventDefault();
    if (/^[a-f0-9]{64}$/.test(token)) {
      onSignIn(token);
      setToken('');
    }
  }
  return (
    <main className="sign-in panel">
      <p className="eyebrow">Local engineering studio</p>
      <h1>Connect to CodingAssistant</h1>
      <p role="alert" className="error">
        {error}
      </p>
      <button onClick={() => onSignIn(null)}>Retry local browser session</button>
      <form onSubmit={submit}>
        <label htmlFor="owner-token">Configured owner token</label>
        <input
          id="owner-token"
          type="password"
          autoComplete="off"
          spellCheck={false}
          value={token}
          onChange={(e) => setToken(e.target.value)}
          pattern="[a-f0-9]{64}"
          required
        />
        <p className="muted">For Hosts without Windows session bootstrap. Kept in memory only.</p>
        <button type="submit" className="primary" disabled={!/^[a-f0-9]{64}$/.test(token)}>
          Connect
        </button>
      </form>
    </main>
  );
}

export function ProductApp() {
  const [auth, setAuth] = useState<{ token: string | null; generation: number }>({
    token: null,
    generation: 0,
  });
  const client = useMemo(() => new ProductClient(auth.token), [auth]);
  const [theme, setTheme] = useState(initialTheme);
  const [ledger] = useState(createMutationLedger);
  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    try {
      localStorage.setItem('ca-v9-theme', theme);
    } catch {
      /* preference only */
    }
  }, [theme]);
  const reconnect = (token: string | null) =>
    setAuth((old) => ({ token, generation: old.generation + 1 }));
  return (
    <Studio
      key={auth.generation}
      client={client}
      ledger={ledger}
      reconnect={reconnect}
      theme={theme}
      toggleTheme={() => setTheme((old) => (old === 'dark' ? 'light' : 'dark'))}
    />
  );
}

function Studio({
  client,
  ledger,
  reconnect,
  theme,
  toggleTheme,
}: {
  client: ProductClient;
  ledger: MutationLedger;
  reconnect: (token: string | null) => void;
  theme: string;
  toggleTheme: () => void;
}) {
  const { nav, navigate } = useNavigation();
  const [features, setFeatures] = useState<Features | null>(null);
  const [hostStatus, setHostStatus] = useState<ProductSchemas['StatusView'] | null>(null);
  const [projects, setProjects] = useState<Project[]>([]);
  const [state, setState] = useState<'connecting' | 'ready' | 'error'>('connecting');
  const [error, setError] = useState('');
  const [listError, setListError] = useState('');
  const [creating, setCreating] = useState<false | 'new' | 'github'>(false);
  const [busy, setBusy] = useState(false);
  const [projectMenu, setProjectMenu] = useState(false),
    [resources, setResources] = useState(false);
  const projectTrigger = useRef<HTMLButtonElement>(null),
    resourceTrigger = useRef<HTMLButtonElement>(null);
  const projectPopup = useRef<HTMLDivElement>(null),
    resourcePopup = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!projectMenu && !resources) return;
    const dismiss = (e: PointerEvent) => {
      const target = e.target;
      if (!(target instanceof Node)) return;
      if (
        projectMenu &&
        !projectTrigger.current?.contains(target) &&
        !projectPopup.current?.contains(target)
      )
        setProjectMenu(false);
      if (
        resources &&
        !resourceTrigger.current?.contains(target) &&
        !resourcePopup.current?.contains(target)
      )
        setResources(false);
    };
    const escape = (e: KeyboardEvent) => {
      if (e.key !== 'Escape') return;
      if (projectMenu) {
        setProjectMenu(false);
        projectTrigger.current?.focus();
      }
      if (resources) {
        setResources(false);
        resourceTrigger.current?.focus();
      }
    };
    document.addEventListener('pointerdown', dismiss);
    document.addEventListener('keydown', escape);
    return () => {
      document.removeEventListener('pointerdown', dismiss);
      document.removeEventListener('keydown', escape);
    };
  }, [projectMenu, resources]);
  const mounted = useRef(true);
  const listGeneration = useRef(0);
  const listAbort = useRef<AbortController | null>(null);
  const activity = useProductActivity(client, state === 'ready' ? nav.projectId : '');
  useEffect(() => {
    mounted.current = true;
    const abort = new AbortController();
    void Promise.all([
      client.status(abort.signal),
      client.features(abort.signal),
      client.projects(abort.signal),
    ])
      .then(([host, available, list]) => {
        if (abort.signal.aborted) return;
        setHostStatus(host);
        setFeatures(available);
        setProjects(list);
        setState('ready');
      })
      .catch((failure) => {
        if (abort.signal.aborted) return;
        setError(
          failure instanceof ApiError
            ? 'Local connection failed (' + failure.status + ').'
            : 'Unable to validate the local Host.',
        );
        setState('error');
      });
    return () => {
      mounted.current = false;
      abort.abort();
      listAbort.current?.abort();
    };
  }, [client]);

  const refreshProjects = useCallback(async () => {
    listAbort.current?.abort();
    const abort = new AbortController();
    listAbort.current = abort;
    const generation = ++listGeneration.current;
    try {
      const list = await client.projects(abort.signal);
      if (!mounted.current || abort.signal.aborted || generation !== listGeneration.current)
        throw new Error('Superseded list');
      setProjects(list);
      setListError('');
    } catch (failure) {
      if (mounted.current && !abort.signal.aborted && generation === listGeneration.current)
        setListError('Unable to refresh saved projects.');
      throw failure;
    }
  }, [client]);

  const open = (id: string, destination: Destination = 'journey') => {
    setCreating(false);
    setProjectMenu(false);
    setResources(false);
    navigate({ projectId: id, destination });
  };
  const deleted = (id: string) => {
    setProjects((old) => old.filter((p) => p.id !== id));
    if (nav.projectId === id) open('');
    void refreshProjects().catch(() => undefined);
  };
  const created = (project: Project) => {
    setProjects((old) => [project, ...old.filter((p) => p.id !== project.id)].slice(0, 100));
    open(project.id, 'conversation');
    void refreshProjects().catch(() => undefined);
  };
  if (state === 'connecting')
    return (
      <main className="sign-in panel">
        <h1>CodingAssistant</h1>
        <p role="status">Connecting to the local Host…</p>
      </main>
    );
  if (state === 'error' || !features) return <SignIn onSignIn={reconnect} error={error} />;
  return (
    <div className="studio ef-studio">
      <a className="skip-link" href="#mission-content">
        Skip to project workroom
      </a>
      <header className="topbar" aria-label="CodingAssistant project shell">
        <a
          className="brand"
          href="#"
          onClick={(e) => {
            e.preventDefault();
            if (!busy) open('');
          }}
        >
          <span className="brand-mark" aria-hidden="true">
            CA
          </span>
          <span>
            CodingAssistant <small>Engineering Studio</small>
          </span>
        </a>
        <div className="ef-project-switch">
          <button
            ref={projectTrigger}
            aria-expanded={projectMenu}
            aria-controls="ef-project-menu"
            disabled={busy}
            onClick={() => {
              setProjectMenu((v) => !v);
              setResources(false);
            }}
          >
            Projects · {projects.find((p) => p.id === nav.projectId)?.title ?? 'Select project'}
          </button>
          <div ref={projectPopup} id="ef-project-menu" className="ef-menu" hidden={!projectMenu}>
            <div className="section-heading">
              <h2>Saved projects</h2>
              <button disabled={busy} onClick={() => void refreshProjects().catch(() => undefined)}>
                Refresh
              </button>
            </div>
            {listError && (
              <p role="alert" className="error">
                {listError}
              </p>
            )}
            {!projects.length && <p className="muted">No saved projects.</p>}
            <nav aria-label="Saved projects" className="project-list">
              {projects.map((project) => (
                <button
                  key={project.id}
                  disabled={busy}
                  aria-current={!creating && nav.projectId === project.id ? 'page' : undefined}
                  onClick={() => open(project.id)}
                >
                  {project.title}
                </button>
              ))}
            </nav>
            {projects.length === 100 && (
              <p className="muted">Showing up to 100 most recent projects.</p>
            )}
          </div>
        </div>
        <button
          className="ef-new"
          disabled={busy}
          onClick={() => {
            setCreating('new');
            setProjectMenu(false);
            setResources(false);
          }}
        >
          ＋ New project
        </button>
        <button
          className="ef-new"
          disabled={busy}
          onClick={() => {
            setCreating('github');
            setProjectMenu(false);
            setResources(false);
          }}
        >
          Open a GitHub project
        </button>
        <span className="host-status">
          <span className="status-dot" /> Local-only Host · Execution disabled
        </span>
        <button
          aria-label={'Switch to ' + (theme === 'dark' ? 'light' : 'dark') + ' theme'}
          onClick={toggleTheme}
        >
          {theme === 'dark' ? 'Light' : 'Dark'} theme
        </button>
        <button disabled={busy} onClick={() => reconnect(null)}>
          Reconnect
        </button>
      </header>
      <ProjectScope
        client={client}
        projectId={nav.projectId}
        epoch={activity.epoch}
        ledger={ledger}
      >
        <FloorScope key={nav.projectId}>
          <ConsoleScope>
            <StreamScope activity={activity}>
              <WorkstationShell
                log={nav.projectId && !creating ? <SessionLog /> : null}
                console={
                  nav.projectId && !creating ? (
                    <>
                      {nav.destination === 'floor' && (
                        <FloorSide
                          activity={activity}
                          observatoryEnabled={features.observatoryEnabled}
                          panels
                        />
                      )}
                      <DiagnosticConsole
                        activity={activity}
                        route={nav.destination}
                        status={hostStatus}
                        detail={
                          ['floor', 'activity'].includes(nav.destination) ? (
                            <FloorDetail
                              activity={activity}
                              observatoryEnabled={features.observatoryEnabled}
                            />
                          ) : null
                        }
                      />
                    </>
                  ) : null
                }
                nav={
                  <nav aria-label="Project workspace" className="destinations">
                    <GuideRail
                      current={!creating && nav.destination === 'guide'}
                      disabled={busy}
                      onOpen={() => open(nav.projectId, 'guide')}
                    />
                    {primaryDestinations.map((dest) => (
                      <button
                        className="ef-rail-action"
                        key={dest.id}
                        aria-label={dest.name}
                        disabled={busy || !nav.projectId}
                        aria-current={
                          !creating &&
                          nav.projectId &&
                          (nav.destination === dest.id ||
                            (dest.id === 'conversation' &&
                              ['collaborate', 'planning'].includes(nav.destination)))
                            ? 'page'
                            : undefined
                        }
                        onClick={() => open(nav.projectId, dest.id)}
                      >
                        <span aria-hidden="true">{dest.glyph}</span>
                        {dest.label}
                      </button>
                    ))}
                    <button
                      ref={resourceTrigger}
                      className="ef-rail-action"
                      aria-expanded={resources}
                      aria-controls="ef-resources-menu"
                      onClick={() => {
                        setResources((v) => !v);
                        setProjectMenu(false);
                      }}
                    >
                      <span aria-hidden="true">⚙</span>Resources
                    </button>
                    <div
                      ref={resourcePopup}
                      className="ef-menu ef-resources"
                      id="ef-resources-menu"
                      hidden={!resources}
                    >
                      <h2>Project workrooms</h2>
                      {resourceDestinations.map((dest) => (
                        <button
                          key={dest.id}
                          disabled={busy || !nav.projectId || !available(dest.id, features)}
                          aria-current={
                            !creating && nav.destination === dest.id && nav.projectId
                              ? 'page'
                              : undefined
                          }
                          onClick={() => open(nav.projectId, dest.id)}
                        >
                          {dest.name}
                          {!available(dest.id, features) && <small>Disabled</small>}
                        </button>
                      ))}
                      <h2>Observe</h2>
                      {features.observatoryEnabled ? (
                        observeDestinations.map((dest) => (
                          <button
                            key={dest.id}
                            disabled={busy || !nav.projectId}
                            aria-current={
                              !creating && nav.destination === dest.id && nav.projectId
                                ? 'page'
                                : undefined
                            }
                            onClick={() => open(nav.projectId, dest.id)}
                          >
                            {dest.name}
                          </button>
                        ))
                      ) : (
                        <p className="muted">Observatory not enabled</p>
                      )}
                      <p className="muted">
                        Knowledge: {features.knowledgeEnabled ? 'Available on Host' : 'Not enabled'}
                      </p>
                      <p className="muted">
                        MCP: {features.mcpFixtureEnabled ? 'Fixture available' : 'Not enabled'}
                      </p>
                    </div>
                  </nav>
                }
              >
                {creating === 'github' ? (
                  <OpenGitHubProject
                    client={client}
                    onOpened={(id) => {
                      open(id, 'guide');
                      void refreshProjects().catch(() => undefined);
                    }}
                    onCancel={() => setCreating(false)}
                    onBusy={setBusy}
                  />
                ) : creating ? (
                  <CreateProject
                    client={client}
                    onCreated={created}
                    onCancel={() => setCreating(false)}
                    onBusy={setBusy}
                    refreshProjects={refreshProjects}
                  />
                ) : !nav.projectId ? (
                  <section className="panel welcome">
                    <p className="eyebrow">Your engineering workspace</p>
                    <h1>Build software with your team.</h1>
                    <p>Start with an objective or return to a saved project.</p>
                    <div className="button-row">
                      <button className="primary" onClick={() => setCreating('new')}>
                        Create a project
                      </button>
                      <button onClick={() => setCreating('github')}>Open a GitHub project</button>
                    </div>
                  </section>
                ) : (
                  <ProjectWorkroom
                    key={nav.projectId}
                    destination={nav.destination}
                    activity={activity}
                    client={client}
                    onBusy={setBusy}
                    onDeleted={deleted}
                    refreshProjects={refreshProjects}
                    features={features}
                    navigate={(dest) => open(nav.projectId, dest)}
                  />
                )}
              </WorkstationShell>
            </StreamScope>
          </ConsoleScope>
        </FloorScope>
      </ProjectScope>
    </div>
  );
}

/** Only a project with an imported commit has code to read. */
function GuideRail({
  current,
  disabled,
  onOpen,
}: {
  current: boolean;
  disabled: boolean;
  onOpen: () => void;
}) {
  const imports = useImports();
  if (!imports.value?.length) return null;
  return (
    <button
      className="ef-rail-action"
      disabled={disabled}
      aria-current={current ? 'page' : undefined}
      onClick={onOpen}
    >
      <span aria-hidden="true">❏</span>Code guide
    </button>
  );
}

/** A refresh in flight is not a new journey state: keep displaying the last one that was read. */
function useHeldJourney(state: JourneyState, refreshing: boolean): JourneyState {
  const [held, setHeld] = useState<JourneyState | null>(null);
  if (!refreshing && JSON.stringify(held) !== JSON.stringify(state)) setHeld(state);
  return refreshing && held ? held : state;
}

function ProjectWorkroom({
  destination: route,
  activity,
  client,
  onBusy,
  onDeleted,
  refreshProjects,
  features,
  navigate,
}: {
  destination: Destination;
  activity: ActivityState;
  client: ProductClient;
  onBusy: (busy: boolean) => void;
  onDeleted: (id: string) => void;
  refreshProjects: () => Promise<void>;
  features: Features;
  navigate: (dest: Destination) => void;
}) {
  const query = useProjectRecord();
  const { select } = useFloor();
  const { ledger, mutationState, projectId } = useProjectScope();
  const recovery = useOwnerAction(onBusy, query.reload);
  const journey = useJourney(activity);
  const imported = useImports();
  const coordination = useCoordination();
  const coordinationFresh = !coordination.loading && !coordination.error && !!coordination.value;
  const grant = activeGrant(coordination.value);
  const planningOwned = grant?.state === 'Approved' && grant.phase === 'Planning';
  const sourceOwned = grant?.state === 'Approved' && grant.phase === 'SourceAndReview';
  const coordinatedState = coordinationJourney(
    journey.state,
    coordination.value,
    coordinationFresh,
  );
  // What the guide, overview and floor display. Controls that dispatch work keep coordinatedState.
  const shownJourney = useHeldJourney(
    coordinatedState,
    journey.evidence.kind === 'loading' || coordination.loading || ledger.rereading(projectId),
  );
  const pendingCoordination = coordinationPending(grant);
  const sourceEligible =
    journey.evidence.kind === 'ready' &&
    journey.evidence.planning.plan?.current === true &&
    journey.evidence.planning.plan.status === 'Approved';
  const planningEligible =
    journey.evidence.kind === 'ready' &&
    !sourceEligible &&
    ['discovery', 'requirements', 'architecture', 'plan'].includes(journey.state.stage);
  const [landing, setLanding] = useState<{ route: Destination; destination: Destination } | null>(
    null,
  );
  const [focusRequest, setFocusRequest] = useState<{
    destination: Destination;
    id: string;
    from: Destination;
  } | null>(null);
  const [planningEntry, setPlanningEntry] = useState(0);
  const autoRoute = route === 'journey' || route === 'collaborate';
  const destination = autoRoute
    ? landing?.route === route
      ? landing.destination
      : route === 'collaborate'
        ? 'conversation'
        : 'home'
    : route;
  useEffect(() => {
    if (!autoRoute) {
      setLanding(null);
      return;
    }
    if (
      landing?.route !== route &&
      journey.evidence.kind === 'ready' &&
      coordinationFresh &&
      !imported.loading
    ) {
      const target =
        route === 'journey' && imported.value?.length && coordinatedState.stage === 'discovery'
          ? 'guide' // A project opened from GitHub starts with its code, not with an interview.
          : route === 'collaborate'
            ? collaborationLanding(coordinatedState)
            : ['running', 'queued'].includes(coordinatedState.status)
              ? 'floor'
              : landingDestination(coordinatedState);
      if (target && available(target, features)) setLanding({ route, destination: target });
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- coordinatedState is new on every render; these are its parts that matter here
  }, [
    route,
    autoRoute,
    landing,
    journey.evidence.kind,
    coordinationFresh,
    imported.loading,
    imported.value,
    coordinatedState.stage,
    coordinatedState.status,
    coordinatedState.destination,
    features,
  ]);
  // This callback can complete after an awaited owner mutation. Never navigate
  // another project or override an explicit inspection route chosen meanwhile.
  function navigateFrom(next: Destination) {
    const current = readNavigation(location.hash);
    if (current.projectId === projectId && current.destination === route) navigate(next);
  }
  function continueTo(state: JourneyState) {
    const id = journeyAnchor(state);
    if (!id || !available(state.destination, features)) return;
    setFocusRequest({ destination: state.destination, id, from: route });
    if (state.destination !== destination) navigateFrom(state.destination);
  }
  useEffect(() => {
    if (!focusRequest) return;
    if (focusRequest.destination !== destination) {
      if (route !== focusRequest.from) setFocusRequest(null);
      return;
    }
    const target = document.getElementById(focusRequest.id);
    if (!target || target.closest('[hidden]')) return;
    // A deliberate owner continuation can reveal an inspection section.
    // Saved-state changes alone never open a section or move focus.
    for (let parent = target.parentElement; parent; parent = parent.parentElement)
      if (parent instanceof HTMLDetailsElement) parent.open = true;
    target.focus({ preventScroll: true });
    target.scrollIntoView({ block: 'start' });
    setFocusRequest(null);
  }, [destination, route, focusRequest, journey.evidence.kind]);
  const knowledgeEnabled = features.knowledgeEnabled;
  const [role, setRole] = useState<RoleOperation>('requirements/draft');
  const openKnowledge = (next: RoleOperation) => {
    if (knowledgeEnabled) {
      setRole(next);
      navigate('knowledge');
    }
  };
  usePublishConsoleJourney(shownJourney);
  const [visited, setVisited] = useState<ReadonlySet<Destination>>(() => new Set([destination]));
  useEffect(
    () => setVisited((old) => (old.has(destination) ? old : new Set([...old, destination]))),
    [destination],
  );
  if (!query.value)
    return (
      <section className="panel">
        <h1>Saved project</h1>
        <p role={query.error ? 'alert' : 'status'}>{query.error ?? 'Loading project…'}</p>
        {query.error && <button onClick={query.reload}>Retry</button>}
      </section>
    );
  const project = query.value;
  const showJourneyGuide = destination === 'home';
  const details = (
    <details className="project-details">
      <summary>Project details</summary>
      <div>
        <p className="eyebrow">Saved project · Revision {project.revision}</p>
        <p className="objective">{project.objective}</p>
        <ResetWorkflow
          client={client}
          project={project}
          onBusy={onBusy}
          onReset={query.reload}
          blocked={mutationState !== 'idle'}
        />
      </div>
    </details>
  );
  return (
    <section className="panel project-workroom">
      {destination === 'floor' ? (
        <EngineeringFloor
          activity={activity}
          journey={shownJourney}
          projectTitle={project.title}
          details={details}
          onEngineering={() => navigate('engineering')}
        />
      ) : (
        <div className="project-head">
          <h1>{project.title}</h1>
          {details}
        </div>
      )}
      {query.error && (
        <p role="alert" className="error">
          {query.error} Showing last successful readback.
        </p>
      )}
      {showJourneyGuide && (
        /* Every other page opens with a visible h2 naming it; Overview opens with the
           next step, whose own heading is an h3. Naming the route here keeps the heading
           list on this page from skipping a level, and tells a reader which page they
           are on, which the others say in plain sight. */
        <h2 className="dx-sr-only">Overview</h2>
      )}
      {showJourneyGuide && (
        <JourneyGuide
          state={shownJourney}
          activity={activity}
          reload={journey.reload}
          continueTo={continueTo}
          onFloor={() => navigateFrom('floor')}
          onTeam={() => navigateFrom('team')}
          onHistory={() => navigateFrom('activity')}
          uncertain={mutationState === 'uncertain'}
          reconciling={recovery.localBusy}
          reconcile={() => void recovery.reconcile((s) => client.project(project.id, s))}
          error={recovery.error}
        />
      )}
      {destination === 'home' && (
        <section className="overview" aria-label="Project overview">
          {/* The topology leads the Overview workspace: it is what this route is for.
              The objective stays underneath it, where it is still one glance away. */}
          <TopologyCanvas activity={activity} journey={shownJourney} />
          <div className="overview-lead">
            <h2>What you asked for</h2>
            <p className="objective">{project.objective}</p>
          </div>
        </section>
      )}
      {!available(destination, features) && (
        <p role="status">
          This capability is disabled on the local Host. No capability request was made.
        </p>
      )}
      {destination === 'guide' && <CodeGuide onBusy={onBusy} />}
      {destination === 'team' && (
        <>
          <h2>Team</h2>
          <TeamFlowPanel />
          <CoordinationPanel
            query={coordination}
            sourceEligible={sourceEligible}
            planningEligible={planningEligible}
            onBusy={onBusy}
            onFloor={() => navigateFrom('floor')}
          />
          <TeamPanel />
          <TeamConversation activity={activity} />
        </>
      )}
      {destination === 'activity' && (
        <>
          <h2>History</h2>
          <p className="muted">
            Everything that was saved for this project, newest first. Select a line to see its
            details.
          </p>
          <HistoryFlowPanel activity={activity} />
          <ActivityList activity={activity} />
          {features.observatoryEnabled && <ObservationHistory />}
        </>
      )}
      {(destination === 'home' || !enabledDestinations.has(destination)) && (
        <>
          {!enabledDestinations.has(destination) && <p>This page is not available yet.</p>}
          <details className="quality-fold">
            <summary>
              Manage this project{' '}
              <small>Created {new Date(project.createdUtc).toLocaleDateString()}</small>
            </summary>
            <DeleteProject
              client={client}
              project={project}
              onBusy={onBusy}
              onDeleted={onDeleted}
              refreshProjects={refreshProjects}
              blocked={mutationState !== 'idle'}
            />
          </details>
        </>
      )}
      {['conversation', 'planning'].includes(destination) && (
        <div className="ef-collaborate-heading">
          <h2>Product Owner</h2>
          <nav aria-label="Product Owner views">
            <button
              aria-current={destination === 'conversation' ? 'page' : undefined}
              disabled={mutationState !== 'idle'}
              onClick={() => navigateFrom('conversation')}
            >
              1. Questions and requirements
            </button>
            <button
              aria-current={destination === 'planning' ? 'page' : undefined}
              disabled={mutationState !== 'idle'}
              onClick={() => navigateFrom('planning')}
            >
              2. Choices and plan
            </button>
          </nav>
        </div>
      )}
      {['conversation', 'planning'].includes(destination) && <OwnerFlowPanel />}
      {(visited.has('conversation') || destination === 'conversation') && (
        <div hidden={destination !== 'conversation'}>
          <Conversation
            journey={shownJourney}
            manualDispatchBlocked={!coordinationFresh || planningOwned || sourceOwned}
            coordinationPending={pendingCoordination || sourceOwned}
            onBusy={onBusy}
            onPlanning={() => {
              const current = readNavigation(location.hash);
              if (current.projectId === projectId && current.destination === route) {
                setPlanningEntry((n) => n + 1);
                navigateFrom('planning');
              }
            }}
            knowledgeEnabled={knowledgeEnabled}
            onKnowledge={() => openKnowledge('requirements/draft')}
          />
        </div>
      )}
      {(visited.has('planning') || destination === 'planning') && (
        <div hidden={destination !== 'planning'}>
          <Planning
            manualDispatchBlocked={!coordinationFresh || planningOwned || sourceOwned}
            coordinationPending={pendingCoordination || sourceOwned}
            entryRevision={planningEntry}
            requestedFocus={
              focusRequest?.destination === 'planning'
                ? focusRequest.id.replace(/^review-/, '')
                : undefined
            }
            onBusy={onBusy}
            onConversation={() => navigate('conversation')}
            onEngineering={() => navigateFrom('engineering')}
            knowledgeEnabled={knowledgeEnabled}
            onKnowledge={() => openKnowledge('plan/generate')}
          />
        </div>
      )}
      {(visited.has('engineering') || destination === 'engineering') && (
        <div hidden={destination !== 'engineering'}>
          <Engineering
            journey={coordinatedState}
            shownJourney={shownJourney}
            onInspectTask={(snapshot) => select({ kind: 'task', snapshot })}
            manualDispatchBlocked={!coordinationFresh || sourceOwned || planningOwned}
            coordinationOwned={sourceOwned || planningOwned}
            onTeam={() => navigate('team')}
            onFloor={() => navigate('floor')}
            onBusy={onBusy}
            onQuality={() => navigate('quality')}
            onPlanning={() => navigate('planning')}
            onKnowledge={knowledgeEnabled ? () => openKnowledge('engineering/start') : undefined}
          />
        </div>
      )}
      {destination === 'knowledge' && features.knowledgeEnabled && (
        <EmbeddedCapability
          key={'knowledge:' + role}
          kind="knowledge"
          role={role}
          onBusy={onBusy}
          onMcp={features.mcpFixtureEnabled ? () => navigate('mcp') : undefined}
        />
      )}
      {destination === 'mcp' && features.mcpFixtureEnabled && (
        <EmbeddedCapability kind="mcp" onBusy={onBusy} />
      )}
      {['observatory', 'coordination'].includes(destination) && features.observatoryEnabled && (
        <ObservatoryPane kind={destination === 'coordination' ? 'coordination' : 'observatory'} />
      )}
      {(visited.has('quality') || destination === 'quality') && (
        <div data-page="quality" hidden={destination !== 'quality'}>
          <Quality
            journey={coordinatedState}
            shownJourney={shownJourney}
            manualDispatchBlocked={!coordinationFresh || sourceOwned || planningOwned}
            coordinationOwned={sourceOwned || planningOwned}
            onBusy={onBusy}
            onEngineering={() => navigate('engineering')}
            onKnowledge={
              knowledgeEnabled
                ? (kind) => openKnowledge(kind === 'lead' ? 'lead-review/start' : 'qa-review/start')
                : undefined
            }
          />
        </div>
      )}
    </section>
  );
}

function ActivityList({
  activity,
  compact = false,
}: {
  activity: ActivityState;
  compact?: boolean;
}) {
  const { select } = useFloor();
  const { projectId } = useProjectScope();
  const [filter, setFilter] = useState<HistoryFilter>('All');
  if (!activity.projectId || activity.projectId !== projectId)
    return <p className="muted">Select a project to see recorded activity.</p>;
  const sourceRows = activity.feed.events.slice(compact ? -6 : -100).reverse();
  const rows = sourceRows.filter((event) => compact || historyFilterMatches(event, filter));
  const filterLabels: HistoryFilter[] = ['All', 'Workflow', 'Runs', 'Resets', 'Diagnostics'];
  return (
    <div className="activity-list">
      <p className="muted" role="status">
        {activity.status === 'Degraded' ? 'The live connection is down' : activity.status}
        {activity.checkedUtc
          ? ' · last read ' + new Date(activity.checkedUtc).toLocaleTimeString()
          : ''}
      </p>
      {!compact && (
        <>
          <div className="history-filters" aria-label="History filters">
            {filterLabels.map((label) => (
              <button key={label} aria-pressed={filter === label} onClick={() => setFilter(label)}>
                {label}
              </button>
            ))}
          </div>
        </>
      )}
      {!rows.length && (
        <p className="muted">
          {activity.checkedUtc
            ? compact
              ? 'No recorded activity.'
              : filter === 'Resets'
                ? 'Nothing was reset.'
                : filter === 'All'
                  ? 'Nothing has happened yet.'
                  : `Nothing under ${filter} yet.`
            : 'Reading the history…'}
        </p>
      )}
      {rows.map((event) => (
        <article key={event.sequence}>
          <button onClick={() => select({ kind: 'event', event })}>{event.label}</button>
          <small>
            {event.actor} · {event.origin === 'AgentProposal' ? 'Proposal' : event.origin} · #
            {event.sequence}
          </small>
        </article>
      ))}
      {!compact && activity.feed.omitted > 0 && (
        <p className="muted">This list shows the latest events. The earlier ones stay saved.</p>
      )}
    </div>
  );
}
