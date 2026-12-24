import { useCallback, useEffect, useState } from 'react';
import type { ProductClient } from './client';
import { heldReadback, useProjectQuery, useProjectScope } from './scope';
import { useOwnerAction } from './ownerAction';
import {
  changeReason,
  patchFiles,
  projectChanges,
  type ProjectChange,
} from './projectChangesModel';

/** A change to the opened code: the owner's words, the proposed edits and the patch to download. */
export function ProjectChanges({
  importId,
  sourceRevision,
  fileName,
  onBusy,
}: {
  importId: string;
  sourceRevision: string;
  fileName: string;
  onBusy: (busy: boolean) => void;
}) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      projectChanges(await c.advanced('V9ProjectChanges', p, s, { path: { importId } }), importId),
    [importId],
  );
  const query = useProjectQuery('project-changes:' + importId, read);
  const { client, projectId } = useProjectScope();
  const { reload } = query;
  const action = useOwnerAction(onBusy, reload);
  const readback = (s: AbortSignal) => read(action.client, action.projectId, s);
  const [words, setWords] = useState('');
  const saved = heldReadback(query).value;
  const running = saved?.find((c) => c.status === 'Running') ?? null;
  const workingId = running?.id ?? null;

  useEffect(() => {
    if (!workingId) return;
    const abort = new AbortController();
    let timer = 0;
    const next = () => {
      timer = window.setTimeout(() => {
        void read(client, projectId, abort.signal)
          .then((list) => {
            if (abort.signal.aborted) return;
            if (list.some((c) => c.id === workingId && c.status === 'Running')) next();
            else reload();
          })
          .catch(() => {
            if (!abort.signal.aborted) next();
          });
      }, 3000);
    };
    next();
    return () => {
      abort.abort();
      window.clearTimeout(timer);
    };
  }, [workingId, client, projectId, read, reload]);

  if (!saved)
    return (
      <p role={query.error ? 'alert' : 'status'}>{query.error ?? 'Reading the saved changes…'}</p>
    );
  const last = saved[0];
  const disabled = query.loading || !!query.error || action.busy || action.uncertain;
  const start = () =>
    void action.run(
      (s) =>
        action.client.advanced('V9StartProjectChange', action.projectId, s, {
          path: { importId },
          body: { sourceRevision, request: words.trim() },
        }),
      readback,
    );
  const stop = (changeId: string) =>
    void action.run(
      (s) =>
        action.client.advanced('V9CancelProjectChange', action.projectId, s, {
          path: { importId, changeId },
        }),
      readback,
    );
  return (
    <section className="next-step" aria-label="Change the code">
      {(query.error || action.error) && (
        <p role="alert" className="error">
          {query.error ||
            (/^[A-Z0-9_]+$/.test(action.error) ? changeReason(action.error) : action.error)}
        </p>
      )}
      {action.uncertain && (
        <button disabled={action.localBusy} onClick={() => void action.reconcile(readback)}>
          Check what was saved
        </button>
      )}
      {running ? (
        <>
          <h2>The change is being prepared</h2>
          <blockquote>{running.request}</blockquote>
          <p role="status">
            The model reads the code and writes the edits. You can leave this page.
          </p>
          <button disabled={disabled} onClick={() => stop(running.id)}>
            Stop
          </button>
        </>
      ) : (
        <>
          {last && <Proposal change={last} fileName={fileName} />}
          <h2>{last ? 'Ask for another change' : 'Fix a bug or add something'}</h2>
          <label>
            What should be different?
            <textarea
              rows={3}
              maxLength={2000}
              value={words}
              placeholder="Example: The export button should also work when the title is empty."
              onChange={(e) => setWords(e.target.value)}
            />
          </label>
          <p className="muted">
            A model on this computer proposes the edits. The opened code stays as it is, and nothing
            goes to GitHub.
          </p>
          <button
            className={last?.status === 'Proposed' ? undefined : 'primary'}
            disabled={disabled || words.trim().length < 10}
            onClick={start}
          >
            Propose the change
          </button>
        </>
      )}
    </section>
  );
}

function Proposal({ change, fileName }: { change: ProjectChange; fileName: string }) {
  if (change.status !== 'Proposed' || change.patch === null)
    return (
      <>
        <h2>There is no proposal</h2>
        <blockquote>{change.request}</blockquote>
        <p role="status">{changeReason(change.errorCode)}</p>
      </>
    );
  const files = patchFiles(change.patch);
  const download = () => {
    const url = URL.createObjectURL(new Blob([change.patch!], { type: 'text/x-diff' }));
    const a = document.createElement('a');
    a.href = url;
    a.download = fileName + '-' + change.id.slice(0, 6) + '.patch';
    a.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 1000);
  };
  return (
    <>
      <h2>Proposed change</h2>
      <blockquote>{change.request}</blockquote>
      <p>{change.summary}</p>
      <p role="status">
        <strong>Not built or tested yet.</strong> The model {change.model} wrote this. The app only
        checked that the edits fit this commit.
      </p>
      {files.map((f) => (
        <details key={f.path} className="patch-file" open={files.length <= 3}>
          <summary>
            {f.path}
            {f.isNew && ' (new)'}
          </summary>
          <pre className="source-code">
            {f.lines.map((l, i) => (
              <span key={i} data-kind={l.kind}>
                {{ added: '+ ', removed: '− ', same: '  ', place: '' }[l.kind] + l.text + '\n'}
              </span>
            ))}
          </pre>
        </details>
      ))}
      <button className="primary" onClick={download}>
        Download the patch
      </button>
    </>
  );
}
