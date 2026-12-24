import { useEffect, useRef, useState } from 'react';
import { getJson as standaloneRead, projectPath } from '../shared/api';
import type { WorkspaceBoundary } from '../shared/workspaceBoundary';
import { DocumentationCuration } from './DocumentationCuration';
import { CurationFields, emptyProvenance, type Provenance } from './CurationFields';
import {
  knowledgePath,
  newId,
  post as standaloneWrite,
  requireConfirmation,
  selectionOf,
  confirmedBody,
  isJobOperation,
  rolePreviews,
  type RoleOperation,
  type Decision,
  type Operation,
  type Preview,
  type SearchResult,
  type Source,
  type SourcePreview,
  type Usage,
} from './knowledgeApi';

type Project = { id: string; title: string };
type Spec = { version: number; sha256: string; status: string };
const roles: { label: string; purpose: number; operation: RoleOperation }[] = [
  { label: 'Product Owner', purpose: 0, operation: 'requirements/draft' },
  { label: 'Technical Lead', purpose: 2, operation: 'plan/generate' },
  { label: 'Software Engineer', purpose: 3, operation: 'engineering/start' },
  { label: 'Lead Software Engineer', purpose: 4, operation: 'lead-review/start' },
  { label: 'QA Engineer', purpose: 5, operation: 'qa-review/start' },
];
const sha = (value: unknown): value is string =>
  typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
type RolePreview = {
  confirmation?: string;
  scope?: { workSha256: string; model: string; modelDigest: string };
  search?: { confirmation: string; model: string; modelDigest: string };
  grant?: {
    workSha256: string;
    model: string;
    modelDigest: string;
    embeddingModel: string;
    embeddingDigest: string;
  };
};
type Activity = Usage & { sequence: number; actor: string; referenceType: string };
type ActivityPage = { events: Activity[]; nextAfter: number };
const knowledgeKinds = new Set([
  'RoleKnowledgeJobAdmitted',
  'RoleKnowledgeContextUsed',
  'RoleKnowledgeCitation',
  'KnowledgeArchitectureContextUsed',
  'KnowledgeArchitectureCitation',
]);
function permits(source: Source, purpose: number) {
  if (!source.provenanceJson) return purpose === 1;
  try {
    const p = JSON.parse(source.provenanceJson);
    const today = new Date().toISOString().slice(0, 10);
    return (
      Array.isArray(p.purposes) &&
      p.purposes.includes(purpose) &&
      typeof p.reviewedOn === 'string' &&
      typeof p.reviewBy === 'string' &&
      p.reviewedOn <= today &&
      today <= p.reviewBy
    );
  } catch {
    return false;
  }
}
type Prepared = {
  operation: Operation;
  body: Record<string, unknown>;
  confirmation: string;
  detail: string;
};

export function Knowledge() {
  const [projects, setProjects] = useState<Project[]>([]);
  const [project, setProject] = useState('');
  const [error, setError] = useState(false);
  useEffect(() => {
    const abort = new AbortController();
    standaloneRead<Project[]>('/api/projects?limit=100', abort.signal)
      .then((items) => {
        if (!abort.signal.aborted) {
          const requested = new URLSearchParams(location.search).get('project');
          setProjects(items);
          setProject(
            requested === null
              ? (items[0]?.id ?? '')
              : (items.find((p) => p.id === requested)?.id ?? ''),
          );
        }
      })
      .catch(() => {
        if (!abort.signal.aborted) setError(true);
      });
    return () => abort.abort();
  }, []);
  return (
    <main className="workspace">
      <header className="topbar">
        <a className="brand" href="/observatory">
          Agent Observatory
        </a>
        <h1>Agent Knowledge</h1>
        <label>
          Project{' '}
          <select value={project} onChange={(e) => setProject(e.target.value)}>
            <option value="">Select project</option>
            {projects.map((p) => (
              <option key={p.id} value={p.id}>
                {p.title}
              </option>
            ))}
          </select>
        </label>
      </header>
      {error && <p role="alert">Project readback unavailable.</p>}
      {project && <ProjectKnowledge key={project} project={project} />}
    </main>
  );
}

export function ProjectKnowledge({
  project,
  transport,
  claim,
  claimOperation,
  mutationBlocked,
  onBusy,
  onChanged,
  onMcp,
  initialRole,
  onRetrieval,
}: {
  project: string;
  onMcp?: () => void;
  initialRole?: RoleOperation;
  /** Told what the last search selected, so a surrounding shell can draw it. The page
   * keeps the passages themselves; only what the host recorded about the search goes
   * out. The standalone page passes no handler. */
  onRetrieval?: (result: SearchResult | null, readable: boolean) => void;
} & WorkspaceBoundary) {
  const getJson = transport?.read ?? standaloneRead;
  const post = transport?.write ?? standaloneWrite;
  const release = useRef<((uncertain: boolean) => void) | null>(null);
  const outcome = useRef<((signal: AbortSignal) => Promise<unknown>) | null>(null);
  const [sources, setSources] = useState<Source[]>([]);
  const [models, setModels] = useState<string[]>([]);
  const [spec, setSpec] = useState<Spec | null>(null);
  const [decisions, setDecisions] = useState<Decision[]>([]);
  const [model, setModel] = useState('');
  const [title, setTitle] = useState('');
  const [content, setContent] = useState('');
  const [replaceId, setReplaceId] = useState('');
  const [provenance, setProvenance] = useState<Provenance | null>(null);
  const [selected, setSelected] = useState<string[]>([]);
  const [query, setQuery] = useState('');
  const [topic, setTopic] = useState('technology-stack');
  const [role, setRole] = useState<RoleOperation>(initialRole ?? 'requirements/draft');
  const [groundFromDocumentation, setGroundFromDocumentation] = useState(false);
  const [targetVersion, setTargetVersion] = useState('');
  // The languages the pinned profiles serve. Read from the Host rather than written here, so a
  // profile added or removed in the registry changes this page without an edit to it.
  const [languages, setLanguages] = useState<string[]>([]);
  const [language, setLanguage] = useState('');
  const [roleUsage, setRoleUsage] = useState<Activity[]>([]);
  const [after, setAfter] = useState(0);
  const [hasMore, setHasMore] = useState(false);
  const [prepared, setPrepared] = useState<Prepared | null>(null);
  const [confirmation, setConfirmation] = useState('');
  const [busy, setBusy] = useState(false);
  const [loaded, setLoaded] = useState(false);
  const [message, setMessage] = useState('');
  const [search, setSearch] = useState<SearchResult | null>(null);
  const [recommendation, setRecommendation] = useState<Decision | null>(null);
  const [usage, setUsage] = useState<Usage[]>([]);
  const [refresh, setRefresh] = useState(0);
  const active = useRef<AbortController | null>(null);
  const root = knowledgePath(project);
  const projectRoot = projectPath(project);

  useEffect(
    () => () => {
      active.current?.abort();
      release.current?.(true);
      release.current = null;
      outcome.current = null;
      if (active.current) onBusy?.(false);
    },
    [onBusy],
  );
  useEffect(() => {
    const abort = new AbortController();
    setLoaded(false);
    setPrepared(null);
    setConfirmation('');
    setSelected([]);
    Promise.all([
      getJson<Source[]>(root + '/sources', abort.signal),
      getJson<{ models: string[] }>('/api/models', abort.signal),
      getJson<{ specification: Spec | null }>(projectRoot + '/interview', abort.signal),
      getJson<{ decisions: Decision[] }>(projectRoot + '/architecture-decisions', abort.signal),
      getJson<{ language: string }[]>(root + '/documentation/profiles', abort.signal).catch(
        () => [],
      ),
    ])
      .then(([items, inventory, interview, planning, profiles]) => {
        if (abort.signal.aborted) return;
        const served = [...new Set(profiles.map((p) => p.language))];
        setLanguages(served);
        setLanguage((previous) => (served.includes(previous) ? previous : (served[0] ?? '')));
        setSources(items);
        setModels(inventory.models);
        setSpec(interview.specification);
        setDecisions(planning.decisions);
        setModel((previous) =>
          inventory.models.includes(previous)
            ? previous
            : (inventory.models.find((m) => m === 'nomic-embed-text:v1.5') ?? ''),
        );
        setLoaded(true);
      })
      .catch(() => {
        if (!abort.signal.aborted)
          setMessage(
            'Knowledge readback unavailable. Check local feature availability and refresh.',
          );
      });
    return () => abort.abort();
  }, [root, projectRoot, refresh, getJson]);

  const invalidate = () => {
    setPrepared(null);
    setConfirmation('');
  };
  const begin = (operation?: string, body?: object) => {
    if (active.current || mutationBlocked) return null;
    if (operation && body && claimOperation) {
      const admitted = claimOperation(operation, body);
      if (!admitted) return null;
      release.current = admitted.settle;
      outcome.current = admitted.readback;
    } else {
      const unlock = claim?.();
      if (claim && !unlock) return null;
      release.current = unlock ? () => unlock() : null;
      outcome.current = null;
    }
    onBusy?.(true);
    const controller = new AbortController();
    active.current = controller;
    setBusy(true);
    setMessage('');
    invalidate();
    return controller;
  };
  const finish = (controller: AbortController, uncertain = false) => {
    if (active.current === controller) {
      active.current = null;
      release.current?.(uncertain || controller.signal.aborted);
      release.current = null;
      outcome.current = null;
      setBusy(false);
      onBusy?.(false);
    }
  };
  const remember = (
    operation: Operation,
    body: Record<string, unknown>,
    phrase: string,
    detail: string,
  ) =>
    setPrepared({ operation, body, confirmation: requireConfirmation(operation, phrase), detail });
  const chosen = sources.filter(
    (s) => selected.includes(s.sourceId) && s.authorized && s.indexState === 'Published',
  );
  // For the three job roles the Host can choose the documentation itself, against the version the
  // project targets. The owner still approves the exact pins it chose, in the same phrase as ever.
  const grounding = isJobOperation(role) && groundFromDocumentation;
  const validSelection =
    chosen.length > 0 &&
    chosen.length === selected.length &&
    chosen.every((s) => s.model === chosen[0].model && s.modelDigest === chosen[0].modelDigest);
  const canPreview = loaded && !busy && !mutationBlocked;
  const selectedRole = roles.find((r) => r.operation === role)!;
  const roleEligible = grounding
    ? language !== '' && /^(ES\d{4}|\d{1,4}(\.\d{1,4}){0,2})$/.test(targetVersion.trim())
    : validSelection && chosen.every((s) => permits(s, selectedRole.purpose));
  const previous = sources.find((s) => s.sourceId === replaceId);
  const sourceBytes = new TextEncoder().encode(content).length;

  async function previewSource() {
    if (
      !canPreview ||
      !title.trim() ||
      !content.trim() ||
      !model ||
      sourceBytes > 8192 ||
      (replaceId && !previous)
    )
      return;
    const c = begin();
    if (!c) return;
    const draft = {
      sourceId: previous?.sourceId ?? newId(),
      expectedVersion: previous?.version ?? 0,
      previousApprovalSha256: previous?.approvalSha256 ?? null,
      title,
      text: content,
      model,
      ...(provenance ? { provenance } : {}),
    };
    try {
      const value = await post<SourcePreview>(project, 'sources/preview', draft, c.signal);
      if (c.signal.aborted) return;
      remember(
        'sources/approve',
        { ...draft, modelDigest: value.modelDigest },
        value.preview.confirmation,
        'Source ' +
          title +
          ', version ' +
          value.preview.version +
          ', ' +
          value.preview.chunkCount +
          ' chunks; source SHA-256 ' +
          value.preview.sourceSha256 +
          '; embedding model ' +
          model +
          ' @ ' +
          value.modelDigest +
          (provenance
            ? '; owner-attested provenance: ' + JSON.stringify(provenance)
            : '; legacy architecture-only scope'),
      );
    } catch {
      if (!c.signal.aborted) setMessage('Source preview refused. No approval was submitted.');
    } finally {
      finish(c);
    }
  }

  async function previewRow(source: Source, operation: 'index' | 'sources/revoke') {
    if (
      !canPreview ||
      !source.authorized ||
      (operation === 'index' && source.indexState !== 'None')
    )
      return;
    const c = begin();
    if (!c) return;
    const body = {
      ...selectionOf(source),
      ...(operation === 'index' ? { requestId: newId() } : {}),
    };
    try {
      const value = await post<Preview>(
        project,
        operation === 'index' ? 'index/preview' : 'sources/revoke-preview',
        body,
        c.signal,
      );
      if (!c.signal.aborted)
        remember(
          operation,
          body,
          value.confirmation,
          source.title +
            ' v' +
            source.version +
            ' · ' +
            source.sourceSha256 +
            ' · ' +
            source.model +
            ' @ ' +
            source.modelDigest,
        );
    } catch {
      if (!c.signal.aborted) setMessage('Operation preview refused. No change was submitted.');
    } finally {
      finish(c);
    }
  }

  async function previewRetrieval(architecture: boolean) {
    if (
      !canPreview ||
      !validSelection ||
      !query.trim() ||
      (architecture && (spec?.status !== 'Approved' || !chosen.every((s) => permits(s, 1))))
    )
      return;
    const c = begin();
    if (!c) return;
    const body = {
      query,
      sources: chosen.map(selectionOf),
      ...(architecture && spec
        ? {
            specificationVersion: spec.version,
            specificationSha256: spec.sha256,
            topic,
            expectedRevision: decisions.find((d) => d.topic === topic)?.revision ?? 0,
          }
        : {}),
    };
    try {
      const value = await post<Preview>(
        project,
        architecture ? 'architecture/preview' : 'search/preview',
        body,
        c.signal,
      );
      if (!c.signal.aborted)
        remember(
          architecture ? 'architecture/recommend' : 'search',
          body,
          value.confirmation,
          chosen.map((s) => s.title + ' v' + s.version).join(', ') +
            ' · embedding ' +
            (value.search?.model ?? value.model) +
            ' @ ' +
            (value.search?.modelDigest ?? value.modelDigest) +
            (architecture
              ? ' · architect ' +
                value.architectModel +
                ' @ ' +
                value.architectModelDigest +
                ' · topic ' +
                topic +
                ' · approved specification ' +
                spec?.sha256
              : ''),
        );
    } catch {
      if (!c.signal.aborted) setMessage('Retrieval preview refused. No inference was requested.');
    } finally {
      finish(c);
    }
  }

  async function previewRole() {
    if (!canPreview || !roleEligible || !query.trim()) return;
    const c = begin();
    if (!c) return;
    const selection = grounding
      ? {
          query,
          sources: [],
          confirmation: null,
          documentation: { language, version: targetVersion.trim(), limit: 4 },
        }
      : { query, sources: chosen.map(selectionOf), confirmation: null };
    try {
      let body: Record<string, unknown>;
      if (role === 'requirements/draft') {
        const interview = await getJson<{
          lastSequence: number;
          model: string | null;
          readyForSpecification: boolean;
        }>(projectRoot + '/interview', c.signal);
        if (
          !Number.isInteger(interview.lastSequence) ||
          interview.lastSequence < 3 ||
          !interview.model
        )
          throw new Error('Interview not ready');
        body = { ...selection, expectedSequence: interview.lastSequence, model: interview.model };
      } else if (role === 'plan/generate' || role === 'engineering/start') {
        const { plan } = await getJson<{
          plan: { revision: number; planSha256: string; status: string; current: boolean } | null;
        }>(projectRoot + '/implementation-plan', c.signal);
        if (role === 'plan/generate') {
          const readiness = await getJson<{
            readyForSourceGeneration: boolean;
            architectureSha256: string | null;
          }>(projectRoot + '/architecture-readiness', c.signal);
          if (
            spec?.status !== 'Approved' ||
            !readiness.readyForSourceGeneration ||
            !sha(readiness.architectureSha256)
          )
            throw new Error('Architecture not ready');
          body = {
            ...selection,
            specificationVersion: spec.version,
            specificationSha256: spec.sha256,
            architectureSha256: readiness.architectureSha256,
            expectedRevision: plan?.revision ?? 0,
          };
        } else {
          if (plan?.status !== 'Approved' || !plan.current || !sha(plan.planSha256))
            throw new Error('Plan not approved');
          body = {
            planRevision: plan.revision,
            planSha256: plan.planSha256,
            knowledge: { ...selection, requestId: newId() },
          };
        }
      } else {
        const { snapshot } = await getJson<{ snapshot: { run: { id: string } } | null }>(
          projectRoot + '/engineering-runs/latest',
          c.signal,
        );
        const runId = snapshot?.run.id;
        if (!runId || !/^[a-f0-9]{32}$/.test(runId)) throw new Error('No run');
        const evidence = await getJson<{ sourceSha256: string; currentSource: boolean }>(
          projectRoot + '/engineering-runs/' + runId + '/atlas/evidence',
          c.signal,
        );
        if (!evidence.currentSource || !sha(evidence.sourceSha256))
          throw new Error('Source not current');
        body = {
          runId,
          sourceSha256: evidence.sourceSha256,
          knowledge: { ...selection, requestId: newId() },
        };
      }
      const value = await post<RolePreview>(project, rolePreviews[role], body, c.signal);
      if (c.signal.aborted) return;
      const scope = value.grant ?? value.scope;
      if (!scope || !sha(scope.workSha256) || !sha(scope.modelDigest))
        throw new Error('Invalid work binding');
      remember(
        role,
        body,
        value.confirmation ?? value.search?.confirmation ?? '',
        selectedRole.label +
          ' · work ' +
          scope.workSha256 +
          ' · model ' +
          scope.model +
          ' @ ' +
          scope.modelDigest +
          ' · embedding ' +
          (value.grant?.embeddingModel ?? value.search?.model) +
          ' @ ' +
          (value.grant?.embeddingDigest ?? value.search?.modelDigest) +
          ' · ' +
          chosen
            .map(
              (s) =>
                s.title +
                ' v' +
                s.version +
                ' approval ' +
                s.approvalSha256 +
                ' index ' +
                s.indexSha256,
            )
            .join('; '),
      );
    } catch {
      if (!c.signal.aborted)
        setMessage(
          'Role preview refused. Check the canonical interview, approvals, current source and selected role permissions. No work was started.',
        );
    } finally {
      finish(c);
    }
  }

  async function readRoleUsage(next: boolean) {
    if (!canPreview) return;
    const c = begin();
    if (!c) return;
    const cursor = next ? after : 0;
    try {
      const page = await getJson<ActivityPage>(
        projectRoot + '/activity?category=Team&limit=200&after=' + cursor,
        c.signal,
      );
      if (c.signal.aborted) return;
      const rows = page.events.filter((e) => knowledgeKinds.has(e.kind));
      setRoleUsage((previous) => (next ? [...previous, ...rows] : rows));
      setAfter(page.nextAfter);
      setHasMore(page.nextAfter > cursor && page.events.length === 200);
    } catch {
      if (!c.signal.aborted) setMessage('Role provenance readback unavailable.');
    } finally {
      finish(c);
    }
  }

  async function submit() {
    if (!prepared || confirmation !== prepared.confirmation || busy || !loaded || mutationBlocked)
      return;
    const exact = prepared;
    const c = begin(exact.operation, exact.body);
    if (!c) return;
    let unconfirmed = false;
    setSearch(null);
    setRecommendation(null);
    setUsage([]);
    try {
      const body = confirmedBody(exact.operation, exact.body, exact.confirmation);
      if (exact.operation === 'search') {
        const result = await post<SearchResult>(project, exact.operation, body, c.signal);
        if (!c.signal.aborted) {
          setSearch(result);
          onRetrieval?.(result, true);
          setMessage('Search completed using selected current indexes.');
        }
      } else if (exact.operation === 'architecture/recommend') {
        const result = await post<Decision>(project, exact.operation, body, c.signal);
        if (!c.signal.aborted) {
          setRecommendation(result);
          setMessage(
            'Architecture proposal saved for owner review. No approval or execution granted.',
          );
          setDecisions((items) => [...items.filter((d) => d.topic !== result.topic), result]);
        }
        if (!/^[a-f0-9]{64}$/.test(result.proposalSha256))
          throw new Error('Invalid proposal identity');
        const provenance = await getJson<Usage[]>(
          root + '/architecture/usage/' + result.proposalSha256,
          c.signal,
        );
        if (!c.signal.aborted) setUsage(provenance);
      } else {
        await post<unknown>(project, exact.operation, body, c.signal);
        if (!c.signal.aborted) {
          setMessage(
            isJobOperation(exact.operation)
              ? 'Job admitted. Read durable status in the existing engineering or review workflow; cancelling a browser request does not cancel an admitted job.'
              : 'Operation recorded. Canonical approvals remain separate. Refreshing durable state.',
          );
          setRefresh((v) => v + 1);
        }
      }
      if (!c.signal.aborted && outcome.current) await outcome.current(c.signal);
    } catch {
      unconfirmed = true;
      // A search that failed is not a search that found nothing.
      if (exact.operation === 'search') onRetrieval?.(null, false);
      if (!c.signal.aborted) {
        setMessage(
          'Operation refused, interrupted or response unavailable. Refresh durable state before another request.',
        );
        setLoaded(false);
      }
    } finally {
      if (!c.signal.aborted) onChanged?.();
      finish(c, unconfirmed);
    }
  }

  async function readUsage(decision: Decision) {
    if (!canPreview || !/^[a-f0-9]{64}$/.test(decision.proposalSha256)) return;
    const c = begin();
    if (!c) return;
    setRecommendation(decision);
    setUsage([]);
    try {
      const rows = await getJson<Usage[]>(
        root + '/architecture/usage/' + decision.proposalSha256,
        c.signal,
      );
      if (!c.signal.aborted) setUsage(rows);
    } catch {
      if (!c.signal.aborted) setMessage('Provenance readback unavailable.');
    } finally {
      finish(c);
    }
  }

  return (
    <div className="knowledge-panel">
      <p>
        Project-local documentation and requirements. Only explicitly approved sources and selected
        published indexes are used. Local Ollama only; no execution permission.
      </p>
      <div className="knowledge-actions">
        <button
          disabled={busy}
          onClick={() => {
            invalidate();
            setSearch(null);
            setRecommendation(null);
            setUsage([]);
            setRefresh((v) => v + 1);
          }}
        >
          Refresh durable state
        </button>
        {busy && (
          <button
            onClick={() => {
              active.current?.abort();
              invalidate();
              setLoaded(false);
              setMessage(
                'Request cancelled locally. An admitted job may still run; use the canonical job cancellation workflow. Refresh durable state; no automatic retry.',
              );
            }}
          >
            Cancel request
          </button>
        )}
      </div>
      {message && <p role="status">{message}</p>}
      <fieldset disabled={!canPreview}>
        <legend>Register or replace knowledge</legend>
        <label>
          Source version{' '}
          <select
            value={replaceId}
            onChange={(e) => {
              setReplaceId(e.target.value);
              invalidate();
            }}
          >
            <option value="">New source</option>
            {sources.map((s) => (
              <option key={s.sourceId} value={s.sourceId}>
                {s.title} v{s.version}
              </option>
            ))}
          </select>
        </label>
        <label>
          Title{' '}
          <input
            maxLength={120}
            value={title}
            onChange={(e) => {
              setTitle(e.target.value);
              invalidate();
            }}
          />
        </label>
        <label>
          Embedding model{' '}
          <select
            value={model}
            onChange={(e) => {
              setModel(e.target.value);
              invalidate();
            }}
          >
            <option value="">Select installed embedding model</option>
            {models.map((m) => (
              <option key={m}>{m}</option>
            ))}
          </select>
        </label>
        <label>
          Source text (plain text or Markdown){' '}
          <textarea
            rows={7}
            maxLength={8192}
            value={content}
            onChange={(e) => {
              setContent(e.target.value);
              invalidate();
            }}
          />
        </label>
        <small>{sourceBytes} / 8192 UTF-8 bytes</small>
        <label>
          <input
            type="checkbox"
            checked={provenance !== null}
            onChange={(e) => {
              setProvenance(e.target.checked ? emptyProvenance() : null);
              invalidate();
            }}
          />
          Curate with explicit provenance and role purposes
        </label>
        {provenance && (
          <CurationFields
            project={project}
            value={provenance}
            read={getJson}
            change={(next) => {
              setProvenance(next);
              invalidate();
            }}
          />
        )}
        <button
          disabled={!title.trim() || !content.trim() || !model || sourceBytes > 8192}
          onClick={() => void previewSource()}
        >
          Preview source approval
        </button>
      </fieldset>
      <section>
        <h2>Current source versions</h2>
        {loaded && sources.length === 0 && <p>No approved sources.</p>}
        {sources.map((s) => (
          <article key={s.sourceId} className="knowledge-source">
            <label>
              <input
                type="checkbox"
                disabled={!canPreview || !s.authorized || s.indexState !== 'Published'}
                checked={selected.includes(s.sourceId)}
                onChange={(e) => {
                  setSelected((v) =>
                    e.target.checked ? [...v, s.sourceId] : v.filter((id) => id !== s.sourceId),
                  );
                  invalidate();
                }}
              />
              <strong>
                {s.title} · v{s.version}
              </strong>
            </label>
            <p>
              {s.authorized ? s.indexState : 'Revoked'} · {s.model}
            </p>
            <code>{s.sourceSha256}</code>
            {s.provenanceJson ? (
              <details>
                <summary>Approved provenance and purposes</summary>
                <pre>{s.provenanceJson}</pre>
              </details>
            ) : (
              <small>Legacy architecture-only scope</small>
            )}
            <div className="knowledge-actions">
              <button
                disabled={!canPreview || !s.authorized || s.indexState !== 'None'}
                onClick={() => void previewRow(s, 'index')}
              >
                Preview indexing
              </button>
              <button
                disabled={!canPreview || !s.authorized}
                onClick={() => void previewRow(s, 'sources/revoke')}
              >
                Preview revocation
              </button>
            </div>
          </article>
        ))}
      </section>
      <fieldset disabled={!canPreview}>
        <legend>Retrieve selected knowledge</legend>
        <p>Select published sources above sharing one embedding model and digest.</p>
        <label>
          Knowledge query{' '}
          <textarea
            rows={3}
            maxLength={2000}
            value={query}
            onChange={(e) => {
              setQuery(e.target.value);
              invalidate();
            }}
          />
        </label>
        <button
          disabled={!validSelection || !query.trim()}
          onClick={() => void previewRetrieval(false)}
        >
          Preview search
        </button>
        <label>
          Architecture topic{' '}
          <select
            value={topic}
            onChange={(e) => {
              setTopic(e.target.value);
              invalidate();
            }}
          >
            <option value="technology-stack">Technology stack</option>
            <option value="architecture-style">Architecture style</option>
          </select>
        </label>
        {spec?.status !== 'Approved' && (
          <p>An approved product specification is required for architect recommendations.</p>
        )}
        <button
          disabled={
            !validSelection ||
            !query.trim() ||
            spec?.status !== 'Approved' ||
            !chosen.every((s) => permits(s, 1))
          }
          onClick={() => void previewRetrieval(true)}
        >
          Preview architect recommendation
        </button>
      </fieldset>
      <fieldset disabled={!canPreview}>
        <legend>Role-specific knowledge workflow</legend>
        <p>
          Solution Architect uses the recommendation preview above. Other roles use their existing
          canonical work and separate approvals. No context permission authorizes execution or MCP
          tools.
        </p>
        <label>
          Engineering role{' '}
          <select
            value={role}
            onChange={(e) => {
              setRole(e.target.value as RoleOperation);
              invalidate();
            }}
          >
            {roles.map((r) => (
              <option key={r.operation} value={r.operation}>
                {r.label}
              </option>
            ))}
          </select>
        </label>
        {isJobOperation(role) && (
          <>
            <label>
              <input
                type="checkbox"
                checked={groundFromDocumentation}
                onChange={(e) => {
                  setGroundFromDocumentation(e.target.checked);
                  invalidate();
                }}
              />
              Ground this from approved documentation, chosen by the Host
            </label>
            {grounding && languages.length > 1 && (
              <label>
                Language
                <select
                  value={language}
                  onChange={(e) => {
                    setLanguage(e.target.value);
                    invalidate();
                  }}
                >
                  {languages.map((name) => (
                    <option key={name} value={name}>
                      {name}
                    </option>
                  ))}
                </select>
              </label>
            )}
            {grounding && (
              <label>
                Language version this project targets
                <input
                  value={targetVersion}
                  spellCheck={false}
                  onChange={(e) => {
                    setTargetVersion(e.target.value);
                    invalidate();
                  }}
                />
              </label>
            )}
            {grounding && (
              <p>
                Python documentation approved for this role, at that version or the nearest below
                it, strongest authority first. You still approve the exact sources it pins.
              </p>
            )}
          </>
        )}
        {!grounding && validSelection && !roleEligible && (
          <p>One or more selected sources are not current for this role purpose.</p>
        )}
        <button disabled={!roleEligible || !query.trim()} onClick={() => void previewRole()}>
          Preview role work
        </button>
        <p>
          Requirements drafts and generated plans still need their ordinary owner approvals.
          Engineering and independent reviews bind to approved work and exact source.
        </p>
      </fieldset>
      <section>
        <h2>Role knowledge provenance</h2>
        <p>
          Historical metadata, not verification or authorization. Readback remains project scoped.
        </p>
        <button disabled={!canPreview} onClick={() => void readRoleUsage(false)}>
          Read role provenance
        </button>
        {hasMore && (
          <button disabled={!canPreview} onClick={() => void readRoleUsage(true)}>
            Next provenance page
          </button>
        )}
        {roleUsage.map((row) => (
          <article className="knowledge-source" key={row.sequence}>
            <strong>
              {row.actor} · {row.kind}
            </strong>
            <p>
              {row.referenceType} · {row.referenceId}
            </p>
            <pre>{JSON.stringify(row.payload, null, 2)}</pre>
          </article>
        ))}
        <p>
          {transport ? (
            onMcp ? (
              <button onClick={onMcp} disabled={busy}>
                Open MCP fixture approvals
              </button>
            ) : null
          ) : (
            <a href={'/observatory?workspace=mcp&project=' + project + '#mcp'}>
              Open separate MCP fixture approvals for this project
            </a>
          )}{' '}
          Knowledge confirmation does not authorize tools.
        </p>
      </section>
      {prepared && (
        <fieldset className="knowledge-confirmation">
          <legend>Review exact operation</legend>
          <p>{prepared.detail}</p>
          <code>{prepared.confirmation}</code>
          <label>
            Owner confirmation{' '}
            <input value={confirmation} onChange={(e) => setConfirmation(e.target.value)} />
          </label>
          <div className="knowledge-actions">
            <button
              disabled={busy || confirmation !== prepared.confirmation}
              onClick={() => void submit()}
            >
              Confirm {prepared.operation}
            </button>
            <button disabled={busy} onClick={invalidate}>
              Discard preview
            </button>
          </div>
        </fieldset>
      )}
      {search && (
        <section>
          <h2>Retrieved citations</h2>
          <p>
            Query lease: <code>{search.queryLeaseId}</code>
          </p>
          {search.citations.length === 0 && <p>No matching knowledge.</p>}
          {search.citations.map((c) => (
            <article className="knowledge-source" key={c.sourceId + ':' + c.offset}>
              <strong>
                {c.title} · v{c.version} · offset {c.offset} · similarity {c.similarity.toFixed(3)}
              </strong>
              <p>
                Citation{' '}
                <code>
                  {c.sourceId}:{c.version}:{c.offset}
                </code>
              </p>
              <pre>{c.text}</pre>
              <code>{c.textSha256}</code>
            </article>
          ))}
        </section>
      )}
      <section>
        <h2>Architecture recommendations</h2>
        {decisions.map((d) => (
          <button key={d.proposalSha256} disabled={!canPreview} onClick={() => void readUsage(d)}>
            {d.topic} v{d.revision} — read provenance
          </button>
        ))}
        {recommendation && (
          <article className="knowledge-source">
            <h3>
              {recommendation.topic} v{recommendation.revision} · {recommendation.status}
            </h3>
            <p>{recommendation.rationale}</p>
            {recommendation.options.map((o) => (
              <p key={o.id}>
                <strong>{o.label}</strong> — {o.benefit} / {o.tradeoff}
              </p>
            ))}
            <code>{recommendation.proposalSha256}</code>
            <h3>Durable context provenance (metadata only)</h3>
            {usage.length === 0 ? (
              <p>No knowledge-use evidence loaded.</p>
            ) : (
              usage.map((u, i) => (
                <div key={i}>
                  <strong>{u.kind}</strong>
                  <pre>{JSON.stringify(u.payload, null, 2)}</pre>
                </div>
              ))
            )}
            <p>
              Context supplied is not proof of correct interpretation. Review the proposal through
              the existing planning workflow.
            </p>
          </article>
        )}
      </section>
      <DocumentationCuration
        project={project}
        model={model}
        disabled={mutationBlocked}
        onApproved={() => setRefresh((n) => n + 1)}
      />
    </div>
  );
}
