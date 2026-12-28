import { useEffect, useRef, useState } from 'react';
import { ApiError, getJson as standaloneRead, projectPath } from '../shared/api';
import type { WorkspaceBoundary } from '../shared/workspaceBoundary';
import { DocumentationCuration } from './DocumentationCuration';
import type { DocumentationProfileView } from './documentationApi';
import { CurationFields, emptyProvenance, type Provenance } from './CurationFields';
import {
  knowledgePath,
  setProjectLanguageTarget,
  setProjectFrameworkTarget,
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
  type EvaluationReport,
  type EvaluationCorpusManifest,
  type EvaluationPairPlanSnapshot,
  type DocumentationSelection,
} from './knowledgeApi';

type Project = { id: string; title: string };
type ProjectTarget = {
  revision: number;
  languageTarget: {
    language: number;
    languageVersion: string;
    runtimeFamily: string;
    stability: number;
  } | null;
  languageTargetDigest: string | null;
  frameworkTarget: { framework: number; frameworkVersion: string } | null;
  frameworkTargetDigest: string | null;
};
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
    sources: {
      sourceId: string;
      version: number;
      approvalSha256: string;
      indexSha256: string;
    }[];
  };
  documentationSelection?: DocumentationSelection;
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
  documentationSelection?: DocumentationSelection;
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
  const [projectTarget, setProjectTarget] = useState<ProjectTarget | null>(null);
  const [targetRuntime, setTargetRuntime] = useState('CPython');
  const [targetStability, setTargetStability] = useState(0);
  const [framework, setFramework] = useState('');
  const [frameworkVersion, setFrameworkVersion] = useState('');
  const [targetSaving, setTargetSaving] = useState(false);
  // The languages the pinned profiles serve. Read from the Host rather than written here, so a
  // profile added or removed in the registry changes this page without an edit to it.
  const [languages, setLanguages] = useState<string[]>([]);
  const [documentationProfiles, setDocumentationProfiles] = useState<DocumentationProfileView[]>(
    [],
  );
  const [language, setLanguage] = useState('');
  const [roleUsage, setRoleUsage] = useState<Activity[]>([]);
  const [after, setAfter] = useState(0);
  const [hasMore, setHasMore] = useState(false);
  const [prepared, setPrepared] = useState<Prepared | null>(null);
  const [confirmation, setConfirmation] = useState('');
  const [busy, setBusy] = useState(false);
  const [loaded, setLoaded] = useState(false);
  const [message, setMessage] = useState('');
  const [failureCode, setFailureCode] = useState<string | null>(null);
  const [search, setSearch] = useState<SearchResult | null>(null);
  const [recommendation, setRecommendation] = useState<Decision | null>(null);
  const [usage, setUsage] = useState<Usage[]>([]);
  const [refresh, setRefresh] = useState(0);
  const [evaluationId, setEvaluationId] = useState('');
  const [evaluationReport, setEvaluationReport] = useState<EvaluationReport | null>(null);
  const [evaluationError, setEvaluationError] = useState('');
  const [evaluationCorpus, setEvaluationCorpus] = useState<EvaluationCorpusManifest | null>(null);
  const [pairPlanId, setPairPlanId] = useState('');
  const [pairPlan, setPairPlan] = useState<EvaluationPairPlanSnapshot | null>(null);
  const [pairPlanError, setPairPlanError] = useState('');
  const active = useRef<AbortController | null>(null);
  const root = knowledgePath(project);
  const projectRoot = projectPath(project);

  async function readEvaluationReport() {
    const id = evaluationId.trim();
    if (!/^[a-f0-9]{32}$/.test(id)) {
      setEvaluationError('Enter the 32-character report ID from a persisted evaluation.');
      setEvaluationReport(null);
      return;
    }
    setEvaluationError('');
    try {
      const report = await getJson<EvaluationReport>(
        '/api/knowledge/evaluations/' + id,
        new AbortController().signal,
      );
      setEvaluationReport(report);
    } catch {
      setEvaluationReport(null);
      setEvaluationError('Evaluation report unavailable or not found.');
    }
  }

  async function readPairPlan() {
    const id = pairPlanId.trim();
    if (!/^[a-f0-9]{32}$/.test(id)) {
      setPairPlanError('Enter the 32-character paired-plan ID.');
      setPairPlan(null);
      return;
    }
    setPairPlanError('');
    try {
      const snapshot = await getJson<EvaluationPairPlanSnapshot>(
        '/api/knowledge/evaluation-plans/' + id,
        new AbortController().signal,
      );
      setPairPlan(snapshot);
    } catch {
      setPairPlan(null);
      setPairPlanError('Paired evaluation plan unavailable or not found.');
    }
  }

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
      getJson<ProjectTarget>(projectRoot, abort.signal),
      getJson<DocumentationProfileView[]>(root + '/documentation/profiles', abort.signal).catch(
        () => [],
      ),
      standaloneRead<EvaluationCorpusManifest>(
        '/api/knowledge/evaluation-corpus',
        abort.signal,
      ).catch(() => null),
    ])
      .then(([items, inventory, interview, planning, projectRead, profiles, corpus]) => {
        if (abort.signal.aborted) return;
        const served = [...new Set(profiles.map((p) => p.language))];
        setDocumentationProfiles(profiles);
        setLanguages(served);
        setLanguage((previous) => (served.includes(previous) ? previous : (served[0] ?? '')));
        setSources(items);
        setEvaluationCorpus(corpus);
        setProjectTarget(projectRead);
        if (projectRead.languageTarget) {
          setLanguage(
            ['Python', 'CSharp', 'JavaScript', 'Rust', 'TypeScript'][
              projectRead.languageTarget.language
            ] ?? '',
          );
          setTargetVersion(projectRead.languageTarget.languageVersion);
          setTargetRuntime(projectRead.languageTarget.runtimeFamily);
          setTargetStability(projectRead.languageTarget.stability);
        }
        setFramework(
          projectRead.frameworkTarget
            ? (['React', 'Unity'][projectRead.frameworkTarget.framework] ?? '')
            : '',
        );
        setFrameworkVersion(projectRead.frameworkTarget?.frameworkVersion ?? '');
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
    documentationSelection?: DocumentationSelection,
  ) =>
    setPrepared({
      operation,
      body,
      confirmation: requireConfirmation(operation, phrase),
      detail,
      documentationSelection,
    });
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
      const pinned = (value.grant?.sources ?? []).map((pin) => {
        const source = sources.find((item) => item.sourceId === pin.sourceId);
        return (
          (source?.title ?? pin.sourceId) +
          ' v' +
          pin.version +
          ' approval ' +
          pin.approvalSha256 +
          ' index ' +
          pin.indexSha256
        );
      });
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
          ' · sources ' +
          (pinned.length
            ? pinned.join('; ')
            : chosen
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
                .join('; ')),
        value.documentationSelection,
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
    setFailureCode(null);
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
    } catch (error) {
      unconfirmed = true;
      // A search that failed is not a search that found nothing.
      if (exact.operation === 'search') onRetrieval?.(null, false);
      if (!c.signal.aborted) {
        const code = error instanceof ApiError ? error.errorCode : null;
        setFailureCode(code);
        setMessage(
          code
            ? 'Host refused the operation. The saved state was not changed.'
            : 'Operation refused, interrupted or response unavailable. Refresh durable state before another request.',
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

  async function saveProjectTarget() {
    if (!projectTarget || !language || !targetVersion.trim() || targetSaving) return;
    setTargetSaving(true);
    try {
      const c = new AbortController();
      await setProjectLanguageTarget(
        project,
        {
          expectedRevision: projectTarget.revision,
          target: {
            language: ['Python', 'CSharp', 'JavaScript', 'Rust', 'TypeScript'].indexOf(language),
            languageVersion: targetVersion.trim(),
            runtimeFamily: targetRuntime.trim(),
            stability: targetStability,
          },
        },
        c.signal,
      );
      setMessage('Project language target saved. Existing previews are now stale.');
      setRefresh((v) => v + 1);
    } catch {
      setMessage('Project language target was refused. Refresh the project and retry.');
    } finally {
      setTargetSaving(false);
    }
  }

  const frameworkChoices =
    language === 'JavaScript'
      ? [{ name: 'React', value: 0, version: '19.3.1' }]
      : language === 'CSharp'
        ? [{ name: 'Unity', value: 1, version: '6000.7.1f1' }]
        : [];
  const selectedFramework = frameworkChoices.find((choice) => choice.name === framework);
  const frameworkProfiles = documentationProfiles.filter(
    (profile) => profile.framework === framework && profile.frameworkVersion === frameworkVersion,
  );

  async function saveFrameworkTarget() {
    if (!projectTarget || !selectedFramework || !frameworkVersion.trim() || targetSaving) return;
    setTargetSaving(true);
    try {
      const c = new AbortController();
      await setProjectFrameworkTarget(
        project,
        {
          expectedRevision: projectTarget.revision,
          target: { framework: selectedFramework.value, frameworkVersion: frameworkVersion.trim() },
        },
        c.signal,
      );
      setMessage('Project framework target saved. Existing previews are now stale.');
      setRefresh((v) => v + 1);
    } catch {
      setMessage('Project framework target was refused. Refresh the project and retry.');
    } finally {
      setTargetSaving(false);
    }
  }

  return (
    <div className="knowledge-panel">
      <p>
        Project-local documentation and requirements. Only explicitly approved sources and selected
        published indexes are used. Local Ollama only; no execution permission.
      </p>
      <section className="knowledge-source">
        <h2>Frozen evaluation corpus</h2>
        <p>
          Read-only identity of the approved offline evaluation corpus and its documentation
          registry binding. This view starts no evaluation, fetches no documentation and grants no
          authority.
        </p>
        {evaluationCorpus ? (
          <div className="evaluation-readback">
            <p>
              Corpus <code>{evaluationCorpus.corpusId}</code> · revision {evaluationCorpus.revision}{' '}
              · cases {evaluationCorpus.caseCount}
            </p>
            <p>Languages {evaluationCorpus.languages.join(', ')}</p>
            <p>
              Frameworks{' '}
              {evaluationCorpus.frameworks.length ? evaluationCorpus.frameworks.join(', ') : 'none'}
            </p>
            <p>Case classes {evaluationCorpus.caseKinds.join(', ')}</p>
            <p>
              Corpus digest <code>{evaluationCorpus.corpusSha256}</code>
            </p>
            <p>
              Registry digest <code>{evaluationCorpus.registrySha256}</code>
            </p>
          </div>
        ) : (
          <p role="status">Frozen corpus manifest unavailable.</p>
        )}
      </section>
      <section className="knowledge-source">
        <h2>Persisted retrieval evaluation</h2>
        <p>
          Read-only audit view of an existing host-generated report. This panel never starts an
          evaluation, invokes a model, fetches documentation, or authorizes execution.
        </p>
        <label>
          Report ID{' '}
          <input
            value={evaluationId}
            maxLength={32}
            onChange={(event) => setEvaluationId(event.target.value)}
            placeholder="32-character report ID"
          />
        </label>
        <button onClick={() => void readEvaluationReport()}>Read persisted report</button>
        {evaluationError && <p role="alert">{evaluationError}</p>}
        {evaluationReport && (
          <div className="evaluation-readback">
            <p>
              Corpus <code>{evaluationReport.corpusId}</code> · revision{' '}
              {evaluationReport.corpusRevision} · cases {evaluationReport.scores.length}
            </p>
            <p>
              Report digest <code>{evaluationReport.reportSha256}</code>
            </p>
            <p>
              Corpus digest <code>{evaluationReport.corpusSha256}</code>
            </p>
            <p>
              Mean recall{' '}
              {(
                evaluationReport.scores.reduce((sum, score) => sum + score.recallAtK, 0) /
                evaluationReport.scores.length
              ).toFixed(3)}{' '}
              · mean precision{' '}
              {(
                evaluationReport.scores.reduce((sum, score) => sum + score.precisionAtK, 0) /
                evaluationReport.scores.length
              ).toFixed(3)}{' '}
              · framework match{' '}
              {evaluationReport.scores.every(
                (score) => typeof score.frameworkCorrectness === 'number',
              )
                ? (
                    evaluationReport.scores.reduce(
                      (sum, score) => sum + (score.frameworkCorrectness ?? 0),
                      0,
                    ) / evaluationReport.scores.length
                  ).toFixed(3)
                : 'unavailable'}
            </p>
          </div>
        )}
      </section>
      <section className="knowledge-source">
        <h2>Paired evaluation plan</h2>
        <p>
          Read-only owner audit of the exact grounded-versus-suppressed plan. Approval records
          intent; this page never starts a trial.
        </p>
        <label>
          Plan ID{' '}
          <input
            value={pairPlanId}
            maxLength={32}
            onChange={(event) => setPairPlanId(event.target.value)}
            placeholder="32-character plan ID"
          />
        </label>
        <button onClick={() => void readPairPlan()}>Read paired plan</button>
        {pairPlanError && <p role="alert">{pairPlanError}</p>}
        {pairPlan && (
          <div className="evaluation-readback">
            <p>
              State <strong>{pairPlan.state}</strong> · cases {pairPlan.plan.caseIds.length} ·
              budget {pairPlan.plan.characterBudget} characters
            </p>
            <p>
              Plan digest <code>{pairPlan.planSha256}</code>
            </p>
            <p>
              Corpus digest <code>{pairPlan.plan.corpusSha256}</code>
            </p>
            <p>
              Exact owner phrase <code>{pairPlan.confirmation}</code>
            </p>
          </div>
        )}
      </section>
      <section className="knowledge-source">
        <h2>Project language target</h2>
        <p>
          Host-owned identity for version-aware retrieval. Changing it invalidates existing previews
          and approvals.
        </p>
        <label>
          Language{' '}
          <select value={language} onChange={(e) => setLanguage(e.target.value)}>
            {languages.map((name) => (
              <option key={name} value={name}>
                {name}
              </option>
            ))}
          </select>
        </label>
        <label>
          Language version{' '}
          <input value={targetVersion} onChange={(e) => setTargetVersion(e.target.value)} />
        </label>
        <label>
          Runtime family{' '}
          <input value={targetRuntime} onChange={(e) => setTargetRuntime(e.target.value)} />
        </label>
        <label>
          Stability{' '}
          <select
            value={targetStability}
            onChange={(e) => setTargetStability(Number(e.target.value))}
          >
            <option value={0}>Stable</option>
            <option value={1}>Unstable</option>
          </select>
        </label>
        <p>
          Revision {projectTarget?.revision ?? '—'} · digest{' '}
          <code>{projectTarget?.languageTargetDigest ?? 'not configured'}</code>
        </p>
        <button
          disabled={!projectTarget || targetSaving || !language || !targetVersion.trim()}
          onClick={() => void saveProjectTarget()}
        >
          {targetSaving ? 'Saving…' : 'Save project target'}
        </button>
        <div className="target-binding-readback">
          <h3>Framework expertise target</h3>
          <p>
            Framework targets are host-owned and layered on the selected language target. The Host
            validates the exact framework version before it can affect retrieval approvals.
          </p>
          <label>
            Framework{' '}
            <select
              value={framework}
              disabled={!projectTarget || targetSaving || frameworkChoices.length === 0}
              onChange={(e) => {
                const next = frameworkChoices.find((choice) => choice.name === e.target.value);
                setFramework(e.target.value);
                setFrameworkVersion(next?.version ?? '');
              }}
            >
              <option value="">No framework layer</option>
              {frameworkChoices.map((choice) => (
                <option key={choice.name} value={choice.name}>
                  {choice.name}
                </option>
              ))}
            </select>
          </label>
          {selectedFramework && (
            <label>
              Framework version{' '}
              <input
                value={frameworkVersion}
                spellCheck={false}
                onChange={(e) => setFrameworkVersion(e.target.value)}
              />
            </label>
          )}
          <button
            disabled={
              !projectTarget || !selectedFramework || !frameworkVersion.trim() || targetSaving
            }
            onClick={() => void saveFrameworkTarget()}
          >
            {targetSaving ? 'Saving…' : 'Save framework target'}
          </button>
          <p>
            {projectTarget?.frameworkTarget
              ? `${['React', 'Unity'][projectTarget.frameworkTarget.framework] ?? 'Unknown framework'} ${projectTarget.frameworkTarget.frameworkVersion}`
              : 'Not configured'}{' '}
            · digest <code>{projectTarget?.frameworkTargetDigest ?? 'not configured'}</code>
          </p>
          {frameworkProfiles.length > 0 ? (
            <ul>
              {frameworkProfiles.map((profile) => (
                <li key={profile.profileId}>
                  {profile.profileId} · {profile.authority} · profile digest{' '}
                  <code>{profile.profileSha256}</code> · registry digest{' '}
                  <code>{profile.registrySha256}</code>
                </li>
              ))}
            </ul>
          ) : selectedFramework ? (
            <p role="status">No approved profile is available for this framework version.</p>
          ) : null}
        </div>
      </section>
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
          {prepared.documentationSelection && (
            <section
              className="documentation-selection-readback"
              aria-label="Documentation selection"
            >
              <h3>Host-selected documentation</h3>
              <p>
                {prepared.documentationSelection.language} {prepared.documentationSelection.version}{' '}
                · {prepared.documentationSelection.purpose} · event #{' '}
                {prepared.documentationSelection.recordedEventSequence}
              </p>
              <p>
                Framework:{' '}
                {prepared.documentationSelection.framework
                  ? `${prepared.documentationSelection.framework} ${prepared.documentationSelection.frameworkVersion}`
                  : 'none'}
                {prepared.documentationSelection.nearestOnly ? ' · nearest approved version' : ''}
              </p>
              {prepared.documentationSelection.chosen.length > 0 ? (
                <ul>
                  {prepared.documentationSelection.chosen.map((entry) => (
                    <li key={entry.sourceId + ':' + entry.version}>
                      {entry.title} · {entry.documentVersion} · {entry.authority} ·{' '}
                      {entry.exactVersion ? 'exact version' : 'older approved version'} · profile{' '}
                      {entry.profileId} · snapshot <code>{entry.snapshotSha256}</code>
                    </li>
                  ))}
                </ul>
              ) : (
                <p>No approved documentation was selected.</p>
              )}
              {prepared.documentationSelection.skipped.length > 0 && (
                <p>
                  Skipped sources:{' '}
                  {prepared.documentationSelection.skipped
                    .map((entry) => `${entry.sourceId} (${entry.reason})`)
                    .join(', ')}
                </p>
              )}
            </section>
          )}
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
          {search.diagnostics && (
            <p className="documentation-bounds">
              Retrieval diagnostics: {search.diagnostics.rankingProtocol} · sources{' '}
              {search.diagnostics.sourceCount} · candidates {search.diagnostics.candidateCount} ·
              results {search.diagnostics.resultCount} · context{' '}
              {search.diagnostics.contextCharacters} characters · target{' '}
              {search.diagnostics.language ?? 'not filtered'}{' '}
              {search.diagnostics.languageVersion ?? ''} · framework{' '}
              {search.diagnostics.framework ?? 'not configured'}{' '}
              {search.diagnostics.frameworkVersion ?? ''}
            </p>
          )}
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
              {c.documentation && (
                <p className="documentation-bounds">
                  {c.documentation.authority} · {c.documentation.language}{' '}
                  {c.documentation.documentVersion} · snapshot{' '}
                  <code>{c.documentation.snapshotSha256}</code>
                  {c.documentation.profileId ? ` · profile ${c.documentation.profileId}` : ''}
                  {c.documentation.framework
                    ? ` · ${c.documentation.framework} ${c.documentation.frameworkVersion ?? ''}`
                    : ''}
                </p>
              )}
              <pre>{c.text}</pre>
              <code>{c.textSha256}</code>
            </article>
          ))}
        </section>
      )}
      {failureCode && (
        <p className="documentation-bounds" role="status">
          Retrieval/knowledge refusal code: <code>{failureCode}</code>. No raw provider detail is
          displayed.
        </p>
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
