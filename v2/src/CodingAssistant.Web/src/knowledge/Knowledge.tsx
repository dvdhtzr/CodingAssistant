import { useEffect, useRef, useState } from 'react';
import { getJson, projectPath } from '../shared/api';
import { CurationFields, emptyProvenance, type Provenance } from './CurationFields';
import { knowledgePath, newId, post, requireConfirmation, selectionOf, type Decision, type Operation,
  type Preview, type SearchResult, type Source, type SourcePreview, type Usage } from './knowledgeApi';

type Project = { id: string; title: string };
type Spec = { version: number; sha256: string; status: string };
type Prepared = { operation: Operation; body: Record<string, unknown>; confirmation: string; detail: string };

export function Knowledge() {
  const [projects, setProjects] = useState<Project[]>([]);
  const [project, setProject] = useState('');
  const [error, setError] = useState(false);
  useEffect(() => {
    const abort = new AbortController();
    getJson<Project[]>('/api/projects?limit=100', abort.signal).then(items => {
      if (!abort.signal.aborted) { setProjects(items); setProject(items[0]?.id ?? ''); }
    }).catch(() => { if (!abort.signal.aborted) setError(true); });
    return () => abort.abort();
  }, []);
  return <main className="workspace">
    <header className="topbar"><a className="brand" href="/observatory">Agent Observatory</a><h1>Agent Knowledge</h1>
      <label>Project <select value={project} onChange={e => setProject(e.target.value)}>
        <option value="">Select project</option>{projects.map(p => <option key={p.id} value={p.id}>{p.title}</option>)}
      </select></label></header>
    {error && <p role="alert">Project readback unavailable.</p>}
    {project && <ProjectKnowledge key={project} project={project} />}
  </main>;
}

function ProjectKnowledge({ project }: { project: string }) {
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

  useEffect(() => () => active.current?.abort(), []);
  useEffect(() => {
    const abort = new AbortController();
    setLoaded(false); setPrepared(null); setConfirmation(''); setSelected([]);
    Promise.all([
      getJson<Source[]>(root + '/sources', abort.signal),
      getJson<{ models: string[] }>('/api/models', abort.signal),
      getJson<{ specification: Spec | null }>(projectRoot + '/interview', abort.signal),
      getJson<{ decisions: Decision[] }>(projectRoot + '/architecture-decisions', abort.signal),
    ]).then(([items, inventory, interview, planning]) => {
      if (abort.signal.aborted) return;
      setSources(items); setModels(inventory.models); setSpec(interview.specification); setDecisions(planning.decisions);
      setModel(previous => inventory.models.includes(previous) ? previous :
        inventory.models.find(m => m === 'nomic-embed-text:v1.5') ?? '');
      setLoaded(true);
    }).catch(() => { if (!abort.signal.aborted) setMessage('Knowledge readback unavailable. Check local feature availability and refresh.'); });
    return () => abort.abort();
  }, [root, projectRoot, refresh]);

  const invalidate = () => { setPrepared(null); setConfirmation(''); };
  const begin = () => {
    const controller = new AbortController();
    active.current = controller;
    setBusy(true); setMessage(''); invalidate();
    return controller;
  };
  const finish = (controller: AbortController) => {
    if (active.current === controller) { active.current = null; setBusy(false); }
  };
  const remember = (operation: Operation, body: Record<string, unknown>, phrase: string, detail: string) =>
    setPrepared({ operation, body, confirmation: requireConfirmation(operation, phrase), detail });
  const chosen = sources.filter(s => selected.includes(s.sourceId) && s.authorized && s.indexState === 'Published');
  const validSelection = chosen.length > 0 && chosen.length === selected.length &&
    chosen.every(s => s.model === chosen[0].model && s.modelDigest === chosen[0].modelDigest);
  const canPreview = loaded && !busy;
  const previous = sources.find(s => s.sourceId === replaceId);
  const sourceBytes = new TextEncoder().encode(content).length;

  async function previewSource() {
    if (!canPreview || !title.trim() || !content.trim() || !model || sourceBytes > 8192 || (replaceId && !previous)) return;
    const c = begin();
    const draft = { sourceId: previous?.sourceId ?? newId(), expectedVersion: previous?.version ?? 0,
      previousApprovalSha256: previous?.approvalSha256 ?? null, title, text: content, model,
      ...(provenance ? { provenance } : {}) };
    try {
      const value = await post<SourcePreview>(project, 'sources/preview', draft, c.signal);
      if (c.signal.aborted) return;
      remember('sources/approve', { ...draft, modelDigest: value.modelDigest }, value.preview.confirmation,
        'Source ' + title + ', version ' + value.preview.version + ', ' + value.preview.chunkCount + ' chunks; source SHA-256 ' +
        value.preview.sourceSha256 + '; embedding model ' + model + ' @ ' + value.modelDigest +
        (provenance ? '; owner-attested provenance: ' + JSON.stringify(provenance) : '; legacy architecture-only scope'));
    } catch { if (!c.signal.aborted) setMessage('Source preview refused. No approval was submitted.'); }
    finally { finish(c); }
  }

  async function previewRow(source: Source, operation: 'index' | 'sources/revoke') {
    if (!canPreview || !source.authorized || (operation === 'index' && source.indexState !== 'None')) return;
    const c = begin();
    const body = { ...selectionOf(source), ...(operation === 'index' ? { requestId: newId() } : {}) };
    try {
      const value = await post<Preview>(project, operation === 'index' ? 'index/preview' : 'sources/revoke-preview', body, c.signal);
      if (!c.signal.aborted) remember(operation, body, value.confirmation, source.title + ' v' + source.version +
        ' · ' + source.sourceSha256 + ' · ' + source.model + ' @ ' + source.modelDigest);
    } catch { if (!c.signal.aborted) setMessage('Operation preview refused. No change was submitted.'); }
    finally { finish(c); }
  }

  async function previewRetrieval(architecture: boolean) {
    if (!canPreview || !validSelection || !query.trim() || (architecture && spec?.status !== 'Approved')) return;
    const c = begin();
    const body = { query, sources: chosen.map(selectionOf), ...(architecture && spec ? {
      specificationVersion: spec.version, specificationSha256: spec.sha256, topic,
      expectedRevision: decisions.find(d => d.topic === topic)?.revision ?? 0,
    } : {}) };
    try {
      const value = await post<Preview>(project, architecture ? 'architecture/preview' : 'search/preview', body, c.signal);
      if (!c.signal.aborted) remember(architecture ? 'architecture/recommend' : 'search', body, value.confirmation,
        chosen.map(s => s.title + ' v' + s.version).join(', ') + ' · embedding ' + (value.search?.model ?? value.model) +
        ' @ ' + (value.search?.modelDigest ?? value.modelDigest) + (architecture ? ' · architect ' + value.architectModel +
          ' @ ' + value.architectModelDigest + ' · topic ' + topic + ' · approved specification ' + spec?.sha256 : ''));
    } catch { if (!c.signal.aborted) setMessage('Retrieval preview refused. No inference was requested.'); }
    finally { finish(c); }
  }

  async function submit() {
    if (!prepared || confirmation !== prepared.confirmation || busy) return;
    const exact = prepared;
    const c = begin();
    setSearch(null); setRecommendation(null); setUsage([]);
    try {
      const body = { ...exact.body, confirmation: exact.confirmation };
      if (exact.operation === 'search') {
        const result = await post<SearchResult>(project, exact.operation, body, c.signal);
        if (!c.signal.aborted) { setSearch(result); setMessage('Search completed using selected current indexes.'); }
      } else if (exact.operation === 'architecture/recommend') {
        const result = await post<Decision>(project, exact.operation, body, c.signal);
        if (!c.signal.aborted) {
          setRecommendation(result); setMessage('Architecture proposal saved for owner review. No approval or execution granted.');
          setDecisions(items => [...items.filter(d => d.topic !== result.topic), result]);
        }
        if (!/^[a-f0-9]{64}$/.test(result.proposalSha256)) throw new Error('Invalid proposal identity');
        const provenance = await getJson<Usage[]>(root + '/architecture/usage/' + result.proposalSha256, c.signal);
        if (!c.signal.aborted) setUsage(provenance);
      } else {
        await post<unknown>(project, exact.operation, body, c.signal);
        if (!c.signal.aborted) {
          setMessage('Operation recorded. Refreshing durable source state.');
          setRefresh(v => v + 1);
        }
      }
    } catch {
      if (!c.signal.aborted) { setMessage('Operation refused, interrupted or response unavailable. Refresh durable state before another request.'); setLoaded(false); }
    } finally { finish(c); }
  }

  async function readUsage(decision: Decision) {
    if (!canPreview || !/^[a-f0-9]{64}$/.test(decision.proposalSha256)) return;
    const c = begin();
    setRecommendation(decision); setUsage([]);
    try {
      const rows = await getJson<Usage[]>(root + '/architecture/usage/' + decision.proposalSha256, c.signal);
      if (!c.signal.aborted) setUsage(rows);
    } catch { if (!c.signal.aborted) setMessage('Provenance readback unavailable.'); }
    finally { finish(c); }
  }

  return <div className="knowledge-panel">
    <p>Project-local documentation and requirements. Only explicitly approved sources and selected published indexes are used. Local Ollama only; no execution permission.</p>
    <div className="knowledge-actions"><button disabled={busy} onClick={() => { invalidate(); setSearch(null); setRecommendation(null); setUsage([]); setRefresh(v => v + 1); }}>Refresh durable state</button>
      {busy && <button onClick={() => { active.current?.abort(); invalidate(); setLoaded(false); setMessage('Request cancelled locally. Refresh durable state; no automatic retry.'); }}>Cancel request</button>}</div>
    {message && <p role="status">{message}</p>}
    <fieldset disabled={!canPreview}><legend>Register or replace knowledge</legend>
      <label>Source version <select value={replaceId} onChange={e => { setReplaceId(e.target.value); invalidate(); }}>
        <option value="">New source</option>{sources.map(s => <option key={s.sourceId} value={s.sourceId}>{s.title} v{s.version}</option>)}
      </select></label>
      <label>Title <input maxLength={120} value={title} onChange={e => { setTitle(e.target.value); invalidate(); }} /></label>
      <label>Embedding model <select value={model} onChange={e => { setModel(e.target.value); invalidate(); }}>
        <option value="">Select installed embedding model</option>{models.map(m => <option key={m}>{m}</option>)}</select></label>
      <label>Source text (plain text or Markdown) <textarea rows={7} maxLength={8192} value={content}
        onChange={e => { setContent(e.target.value); invalidate(); }} /></label><small>{sourceBytes} / 8192 UTF-8 bytes</small>
      <label><input type="checkbox" checked={provenance !== null}
        onChange={e => { setProvenance(e.target.checked ? emptyProvenance() : null); invalidate(); }} />Curate with explicit provenance and role purposes</label>
      {provenance && <CurationFields project={project} value={provenance}
        change={next => { setProvenance(next); invalidate(); }} />}
      <button disabled={!title.trim() || !content.trim() || !model || sourceBytes > 8192} onClick={() => void previewSource()}>Preview source approval</button>
    </fieldset>
    <section><h2>Current source versions</h2>
      {loaded && sources.length === 0 && <p>No approved sources.</p>}
      {sources.map(s => <article key={s.sourceId} className="knowledge-source">
        <label><input type="checkbox" disabled={!canPreview || !s.authorized || s.indexState !== 'Published'} checked={selected.includes(s.sourceId)}
          onChange={e => { setSelected(v => e.target.checked ? [...v, s.sourceId] : v.filter(id => id !== s.sourceId)); invalidate(); }} />
          <strong>{s.title} · v{s.version}</strong></label>
        <p>{s.authorized ? s.indexState : 'Revoked'} · {s.model}</p><code>{s.sourceSha256}</code>
        {s.provenanceJson ? <details><summary>Approved provenance and purposes</summary><pre>{s.provenanceJson}</pre></details> :
          <small>Legacy architecture-only scope</small>}
        <div className="knowledge-actions"><button disabled={!canPreview || !s.authorized || s.indexState !== 'None'}
          onClick={() => void previewRow(s, 'index')}>Preview indexing</button>
          <button disabled={!canPreview || !s.authorized} onClick={() => void previewRow(s, 'sources/revoke')}>Preview revocation</button></div>
      </article>)}
    </section>
    <fieldset disabled={!canPreview}><legend>Retrieve selected knowledge</legend>
      <p>Select published sources above sharing one embedding model and digest.</p>
      <label>Knowledge query <textarea rows={3} maxLength={2000} value={query} onChange={e => { setQuery(e.target.value); invalidate(); }} /></label>
      <button disabled={!validSelection || !query.trim()} onClick={() => void previewRetrieval(false)}>Preview search</button>
      <label>Architecture topic <select value={topic} onChange={e => { setTopic(e.target.value); invalidate(); }}>
        <option value="technology-stack">Technology stack</option><option value="architecture-style">Architecture style</option></select></label>
      {spec?.status !== 'Approved' && <p>An approved product specification is required for architect recommendations.</p>}
      <button disabled={!validSelection || !query.trim() || spec?.status !== 'Approved'} onClick={() => void previewRetrieval(true)}>Preview architect recommendation</button>
    </fieldset>
    {prepared && <fieldset className="knowledge-confirmation"><legend>Review exact operation</legend>
      <p>{prepared.detail}</p><code>{prepared.confirmation}</code>
      <label>Owner confirmation <input value={confirmation} onChange={e => setConfirmation(e.target.value)} /></label>
      <div className="knowledge-actions"><button disabled={busy || confirmation !== prepared.confirmation} onClick={() => void submit()}>Confirm {prepared.operation}</button>
        <button disabled={busy} onClick={invalidate}>Discard preview</button></div></fieldset>}
    {search && <section><h2>Retrieved citations</h2><p>Query lease: <code>{search.queryLeaseId}</code></p>
      {search.citations.length === 0 && <p>No matching knowledge.</p>}
      {search.citations.map(c => <article className="knowledge-source" key={c.sourceId + ':' + c.offset}>
        <strong>{c.title} · v{c.version} · offset {c.offset} · similarity {c.similarity.toFixed(3)}</strong>
        <p>Citation <code>{c.sourceId}:{c.version}:{c.offset}</code></p><pre>{c.text}</pre><code>{c.textSha256}</code>
      </article>)}</section>}
    <section><h2>Architecture recommendations</h2>
      {decisions.map(d => <button key={d.proposalSha256} disabled={!canPreview} onClick={() => void readUsage(d)}>{d.topic} v{d.revision} — read provenance</button>)}
      {recommendation && <article className="knowledge-source"><h3>{recommendation.topic} v{recommendation.revision} · {recommendation.status}</h3>
        <p>{recommendation.rationale}</p>{recommendation.options.map(o => <p key={o.id}><strong>{o.label}</strong> — {o.benefit} / {o.tradeoff}</p>)}
        <code>{recommendation.proposalSha256}</code><h3>Durable context provenance (metadata only)</h3>
        {usage.length === 0 ? <p>No knowledge-use evidence loaded.</p> : usage.map((u, i) => <div key={i}><strong>{u.kind}</strong><pre>{JSON.stringify(u.payload, null, 2)}</pre></div>)}
        <p>Context supplied is not proof of correct interpretation. Review the proposal through the existing planning workflow.</p></article>}
    </section>
  </div>;
}
