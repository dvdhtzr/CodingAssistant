import { useCallback, useState } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { useOwnerAction } from './ownerAction';
import { record, text } from './planningModel';
import { digest, rows, flag } from './engineeringModel';
import { safeInteger } from './model';
import {
  imports,
  importedRepository,
  importRequest,
  importedPath,
  leftOut,
  type ImportedRepository,
} from './importModel';
import { graph, GraphView } from './AtlasWorkspace';
const compareStrings = (left: string, right: string) => (left < right ? -1 : left > right ? 1 : 0);
export const readImports = async (c: ProductClient, p: string, s: AbortSignal) =>
  imports(await c.advanced('V9AtlasImports', p, s), p);
export function PublicAtlasImports({ onBusy }: { onBusy: (busy: boolean) => void }) {
  const q = useProjectQuery('atlas-imports', readImports);
  const action = useOwnerAction(onBusy, q.reload),
    refresh = (s: AbortSignal) => readImports(action.client, action.projectId, s);
  const [repository, setRepository] = useState(''),
    [commit, setCommit] = useState(''),
    [prepared, setPrepared] = useState<ReturnType<typeof importRequest> | null>(null);
  const [chosen, setChosen] = useState(''),
    [compare, setCompare] = useState('');
  let request: ReturnType<typeof importRequest> | null = null;
  try {
    request = importRequest(repository, commit);
  } catch {
    /* Wait for an exact public commit. */
  }
  const selected = q.value?.find((r) => r.id === chosen),
    other = q.value?.find(
      (r) =>
        r.id === compare && r.repositoryUrl === selected?.repositoryUrl && r.id !== selected?.id,
    );
  const disabled = q.loading || !!q.error || action.busy || action.uncertain;
  function submit() {
    if (disabled || !prepared || !request || JSON.stringify(request) !== JSON.stringify(prepared))
      return;
    const exact = prepared;
    setPrepared(null);
    void action.run(async (s) => {
      const fresh = await refresh(s),
        already = fresh.find(
          (r) => r.repositoryUrl === exact.repositoryUrl && r.commitSha === exact.commitSha,
        );
      if (already) {
        setChosen(already.id);
        return;
      }
      if (fresh.length >= 4) throw Error('Project import limit reached');
      const result = importedRepository(
        await action.client.advanced('V9ImportAtlas', action.projectId, s, { body: exact }),
        action.projectId,
      );
      if (result.repositoryUrl !== exact.repositoryUrl || result.commitSha !== exact.commitSha)
        throw Error('Import identity mismatch');
      setChosen(result.id);
    }, refresh);
  }
  return (
    <section className="next-step">
      <h3>Public repository Code Atlas</h3>
      <p className="muted">
        Explicit owner-requested public GitHub archive import only. The Host retrieves one exact
        commit from its fixed GitHub origin; nothing is extracted to a working tree, built, executed
        or treated as instructions. At most four imports per project. Source, README and other .md
        files, and .yml workflow files are read; what is left out is listed with the saved commit.
      </p>
      {(q.error || action.error) && <p role="alert">{q.error || action.error}</p>}
      <label>
        Public GitHub repository URL
        <input
          value={repository}
          maxLength={250}
          disabled={disabled || !!prepared}
          onChange={(e) => setRepository(e.target.value)}
          placeholder="https://github.com/owner/repository"
        />
      </label>
      <label>
        Exact commit SHA
        <input
          value={commit}
          maxLength={40}
          disabled={disabled || !!prepared}
          onChange={(e) => setCommit(e.target.value)}
        />
      </label>
      <button
        disabled={
          disabled ||
          !request ||
          !!prepared ||
          !q.value ||
          (q.value.length >= 4 &&
            !q.value.some(
              (r) =>
                r.repositoryUrl === request?.repositoryUrl && r.commitSha === request?.commitSha,
            ))
        }
        onClick={() => request && setPrepared(request)}
      >
        Review public commit import
      </button>
      {prepared && (
        <div className="confirmation">
          <p>Authorize the local Host to retrieve this public commit for read-only indexing?</p>
          <p>{prepared.repositoryUrl}</p>
          <code className="digest">{prepared.commitSha}</code>
          <button disabled={disabled} className="primary" onClick={submit}>
            Confirm public import
          </button>
          <button onClick={() => setPrepared(null)}>Cancel</button>
        </div>
      )}
      <button disabled={action.busy} onClick={() => void action.reconcile(refresh)}>
        Refresh saved imports
      </button>
      {q.value?.map((r) => (
        <article key={r.id} className="task-card">
          <strong>{r.repositoryUrl}</strong>
          <p className="digest">{r.commitSha}</p>
          <p>
            {r.indexedFiles} files read · {r.excludedFiles} left out
          </p>
          <button
            aria-pressed={chosen === r.id}
            onClick={() => {
              setChosen(r.id);
              setCompare('');
            }}
          >
            Inspect saved commit
          </button>
        </article>
      ))}
      {selected && <ImportedGraph key={selected.id} selected={selected} />}
      {selected && (
        <>
          <label>
            Compare another retained commit of the same repository
            <select value={compare} onChange={(e) => setCompare(e.target.value)}>
              <option value="">Select commit</option>
              {q.value
                ?.filter((r) => r.id !== selected.id && r.repositoryUrl === selected.repositoryUrl)
                .map((r) => (
                  <option key={r.id} value={r.id}>
                    {r.commitSha}
                  </option>
                ))}
            </select>
          </label>
          {other && <ImportedDrift key={selected.id + ':' + other.id} from={selected} to={other} />}
        </>
      )}
    </section>
  );
}
function ImportedGraph({ selected }: { selected: ImportedRepository }) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const r = await c.advanced('V9AtlasImport', p, s, { path: { importId: selected.id } });
      const repository = importedRepository(r.repository, p);
      if (
        repository.id !== selected.id ||
        repository.commitSha !== selected.commitSha ||
        repository.sourceRevision !== selected.sourceRevision ||
        repository.repositoryUrl !== selected.repositoryUrl
      )
        throw Error('Imported graph binding changed');
      const result = graph(r.graph, selected.id, importedPath);
      if (result.sourceRevision !== selected.sourceRevision)
        throw Error('Wrong saved graph revision');
      return result;
    },
    [selected.id, selected.commitSha, selected.sourceRevision, selected.repositoryUrl],
  );
  const q = useProjectQuery('import-graph:' + selected.id, read);
  const [path, setPath] = useState(''),
    [from, setFrom] = useState(''),
    [to, setTo] = useState(''),
    [trace, setTrace] = useState<{ from: string; to: string } | null>(null);
  const paths = [...new Set(q.value?.nodes.flatMap((n) => (n.path ? [n.path] : [])) ?? [])].sort(
    compareStrings,
  );
  return (
    <article className="planning-card">
      <h4>Imported static graph</h4>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <>
          <LeftOut diagnostics={q.value.diagnostics} />
          <GraphView value={q.value} />
          <label>
            Saved source path
            <select value={path} onChange={(e) => setPath(e.target.value)}>
              <option value="">Select path</option>
              {paths.slice(0, 2000).map((p) => (
                <option key={p}>{p}</option>
              ))}
            </select>
          </label>
          {path && paths.includes(path) && (
            <ImportedFile key={selected.id + ':' + path} importId={selected.id} path={path} />
          )}
          <details>
            <summary>Trace retained relationships</summary>
            {[
              { label: 'From entity', value: from, set: setFrom },
              { label: 'To entity', value: to, set: setTo },
            ].map((x) => (
              <label key={x.label}>
                {x.label}
                <select
                  value={x.value}
                  onChange={(e) => {
                    x.set(e.target.value);
                    setTrace(null);
                  }}
                >
                  <option value="">Select entity</option>
                  {q.value!.nodes.slice(0, 2000).map((n) => (
                    <option key={n.id} value={n.id}>
                      {n.qualifiedName}
                    </option>
                  ))}
                </select>
              </label>
            ))}
            <button disabled={!from || !to || from === to} onClick={() => setTrace({ from, to })}>
              Read bounded path
            </button>
            {trace && (
              <ImportedTrace
                key={trace.from + ':' + trace.to}
                importId={selected.id}
                from={trace.from}
                to={trace.to}
                graphValue={q.value}
              />
            )}
          </details>
        </>
      )}
    </article>
  );
}
export function LeftOut({ diagnostics }: { diagnostics: readonly string[] }) {
  const value = leftOut(diagnostics);
  return (
    <details className="quality-fold">
      <summary>
        What was left out <small>{value.total === 0 ? 'Nothing' : value.total + ' files'}</small>
      </summary>
      {value.nothingReadable && <p>Nothing in this commit could be read.</p>}
      {value.total === 0 && !value.nothingReadable && <p>Every file in this commit was read.</p>}
      <ul>
        {value.reasons.map((r) => (
          <li key={r.code}>{r.words}</li>
        ))}
      </ul>
      <p className="muted">
        Nothing here was built or run. Text in an imported file is data, never an instruction.
      </p>
    </details>
  );
}
function ImportedFile({ importId, path }: { importId: string; path: string }) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const r = await c.advanced('V9AtlasImportFile', p, s, {
        path: { importId },
        query: { path },
      });
      if (importedPath(r.path) !== path) throw Error('Wrong imported file');
      return { content: text(r.content, 2_000_000), sha256: digest(r.sha256) };
    },
    [importId, path],
  );
  const q = useProjectQuery('import-file:' + importId + ':' + path, read);
  return (
    <div>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <>
          <p className="digest">{q.value.sha256}</p>
          <pre className="source-code">
            <code>{q.value.content}</code>
          </pre>
        </>
      )}
    </div>
  );
}
function ImportedTrace({
  importId,
  from,
  to,
  graphValue,
}: {
  importId: string;
  from: string;
  to: string;
  graphValue: ReturnType<typeof graph>;
}) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const r = await c.advanced('V9AtlasImportPath', p, s, {
        path: { importId },
        query: { from, to, maxHops: 6 },
      });
      if (
        r.fromId !== from ||
        r.toId !== to ||
        r.nodeIds.some((n) => !graphValue.nodes.some((x) => x.id === n))
      )
        throw Error('Wrong imported trace');
      return {
        found: flag(r.found),
        truncated: flag(r.truncated),
        names: r.nodeIds.map((n) => graphValue.nodes.find((x) => x.id === n)!.qualifiedName),
      };
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the source revision identifies the graph; the object is new on every read
    [importId, from, to, graphValue.sourceRevision],
  );
  const q = useProjectQuery('import-path:' + importId + ':' + from + ':' + to, read);
  return (
    <div>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <p>
          {q.value.found ? q.value.names.join(' → ') : 'No path found within bound'}
          {q.value.truncated ? ' (Truncated)' : ''}
        </p>
      )}
    </div>
  );
}
function ImportedDrift({ from, to }: { from: ImportedRepository; to: ImportedRepository }) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const r = await c.advanced('V9ImportedAtlasDrift', p, s, {
        query: { from: from.id, to: to.id },
      });
      if (
        r.repositoryUrl !== from.repositoryUrl ||
        r.fromImportId !== from.id ||
        r.toImportId !== to.id ||
        r.fromCommitSha !== from.commitSha ||
        r.toCommitSha !== to.commitSha ||
        r.fromRevision !== from.sourceRevision ||
        r.toRevision !== to.sourceRevision
      )
        throw Error('Wrong imported drift binding');
      return {
        addedEntities: safeInteger(r.addedEntities),
        removedEntities: safeInteger(r.removedEntities),
        addedRelationships: safeInteger(r.addedRelationships),
        removedRelationships: safeInteger(r.removedRelationships),
        truncated: flag(r.truncated),
        changes: rows(r.changes, 100, (x) => {
          const c = record(x);
          return {
            operation: text(c.operation, 80),
            category: text(c.category, 80),
            identity: text(c.identity, 2000),
            kind: text(c.kind, 120),
          };
        }),
      };
    },
    // eslint-disable-next-line react-hooks/exhaustive-deps -- an import never changes, so its id and revision identify it
    [from.id, to.id, from.sourceRevision, to.sourceRevision],
  );
  const q = useProjectQuery('import-drift:' + from.id + ':' + to.id, read);
  return (
    <article className="planning-card">
      <h4>Imported commit drift</h4>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <>
          <p>
            Entities +{q.value.addedEntities} / −{q.value.removedEntities} · Relationships +
            {q.value.addedRelationships} / −{q.value.removedRelationships}
          </p>
          {q.value.changes.map((c, i) => (
            <p key={i}>
              {c.operation} · {c.category} · {c.kind} · {c.identity}
            </p>
          ))}
          {q.value.truncated && <p>Host result truncated.</p>}
        </>
      )}
    </article>
  );
}
