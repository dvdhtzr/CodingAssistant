import { useRef, useState, type FormEvent } from 'react';
import { ProductClient, ProductError, requestId } from './client';
import { defaultTitle, type Project } from './model';
import type { ProductSchemas } from './generated/product.generated';

type Create = ProductSchemas['CreateProjectRequest'];
const errorText = (error: unknown) => error instanceof ProductError ?
  (error.code ?? 'Request failed (' + error.status + ')') : 'The request outcome could not be confirmed.';

export function CreateProject({ client, onCreated, onCancel, onBusy, refreshProjects }:
  { client: ProductClient; onCreated: (project: Project) => void; onCancel: () => void;
    onBusy: (busy: boolean) => void; refreshProjects: () => Promise<void> }) {
  const [objective, setObjective] = useState('');
  const [title, setTitle] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [retry, setRetry] = useState(false);
  const attempt = useRef<Create | null>(null);
  async function submit(event: FormEvent) {
    event.preventDefault();
    if (busy || (!retry && attempt.current !== null)) return;
    if (!attempt.current) {
      const body = { requestId: requestId(), title: title.trim() || defaultTitle(objective), objective: objective.trim() };
      if (!body.title || !body.objective || body.title.length > 140 || body.objective.length > 4000) return;
      attempt.current = body;
    }
    const body = attempt.current;
    setBusy(true); onBusy(true); setError(''); setRetry(false);
    try {
      const result = await client.create(body, new AbortController().signal);
      onCreated(result);
    } catch (failure) {
      setError(errorText(failure) + ' Checking the saved project list before any retry.');
      try {
        await refreshProjects();
        setRetry(true);
        setError(errorText(failure) + ' The list has been refreshed. You may retry the identical request or cancel.');
      } catch { setError(errorText(failure) + ' Project list readback failed. Cancel and reopen the saved project list.'); }
    } finally { setBusy(false); onBusy(false); }
  }
  return <section className="panel create-panel" aria-labelledby="create-heading">
    <p className="eyebrow">Start a project</p>
    <h1 id="create-heading">What would you like to build?</h1>
    <p>Describe the software you want to create. The Product Owner will help shape the requirements once discovery is integrated.</p>
    <form onSubmit={submit}>
      <label htmlFor="objective">Project objective</label>
      <textarea id="objective" rows={6} maxLength={4000} value={objective} disabled={busy || !!attempt.current}
        onChange={e => setObjective(e.target.value)} required placeholder="Describe what the application should do…" />
      <label htmlFor="title">Project name <span className="muted">(optional)</span></label>
      <input id="title" maxLength={140} value={title} disabled={busy || !!attempt.current}
        onChange={e => setTitle(e.target.value)} placeholder={defaultTitle(objective) || 'Name derived from your objective'} />
      {error && <p role="alert" className="error">{error}</p>}
      <div className="button-row">
        <button className="primary" disabled={busy || !objective.trim() || (!!attempt.current && !retry)}>
          {busy ? 'Saving…' : retry ? 'Retry same request' : 'Create project'}
        </button>
        <button type="button" disabled={busy} onClick={onCancel}>Cancel</button>
      </div>
    </form>
  </section>;
}

export function DeleteProject({ client, project, onDeleted, onBusy, refreshProjects, blocked=false }:
  { client: ProductClient; project: Project; onDeleted: (id: string) => void; onBusy: (busy: boolean) => void;
    refreshProjects: () => Promise<void>; blocked?:boolean }) {
  const [confirm, setConfirm] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [uncertain, setUncertain] = useState(false);
  async function remove() {
    if (blocked || busy || !confirm || uncertain) return;
    setBusy(true); onBusy(true); setError('');
    try {
      await client.delete(project.id, new AbortController().signal);
      onDeleted(project.id);
    } catch (failure) {
      setUncertain(true);
      try {
        await refreshProjects();
        await client.project(project.id, new AbortController().signal);
        setError(errorText(failure) + ' Project still exists. Cancel and confirm again if appropriate.');
        setUncertain(false);
        setConfirm(false);
      } catch (readback) {
        if (readback instanceof ProductError && readback.status === 404) onDeleted(project.id);
        else setError(errorText(failure) + ' Outcome not confirmed. Refresh the project before trying again.');
      }
    } finally { setBusy(false); onBusy(false); }
  }
  return <section className="danger-section" aria-label="Project deletion">
    <button className="danger" onClick={() => setConfirm(true)} disabled={blocked || busy || confirm || uncertain}>Delete project</button>
    {confirm && <div className="confirmation">
      <p>Delete <strong>{project.title}</strong> and its saved project records? The Host rejects deletion while unfinished jobs exist.</p>
      <div className="button-row">
        <button className="danger" onClick={() => void remove()} disabled={blocked || busy || uncertain}>{busy ? 'Deleting…' : 'Confirm deletion'}</button>
        <button onClick={() => setConfirm(false)} disabled={busy}>Cancel</button>
      </div>
    </div>}
    {error && <p role="alert" className="error">{error}</p>}
  </section>;
}
