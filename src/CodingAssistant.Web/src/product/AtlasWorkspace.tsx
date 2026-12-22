import { useState, useCallback } from 'react';
import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { record, text } from './planningModel';
import {
  digest,
  rows,
  nullable,
  date,
  flag,
  distinct,
  sourcePath,
  type Run,
} from './engineeringModel';
import { safeInteger } from './model';

export function graph(raw: unknown, runId: string, readPath: (v: unknown) => string = sourcePath) {
  const g = record(raw);
  if (g.runId !== runId) throw Error('Wrong graph run');
  const nodes = rows(g.nodes, 20000, (x) => {
    const n = record(x);
    return {
      id: text(n.id, 500),
      kind: text(n.kind, 120),
      name: text(n.name, 500),
      qualifiedName: text(n.qualifiedName, 1000),
      path: nullable(n.path, readPath),
      line: nullable(n.line, (v) => safeInteger(v, 1)),
    };
  });
  distinct(nodes.map((n) => n.id));
  const known = new Set(nodes.map((n) => n.id));
  const edges = rows(g.edges, 100000, (x) => {
    const e = record(x);
    const from = text(e.sourceId, 500),
      to = text(e.targetId, 500);
    if (!known.has(from) || !known.has(to)) throw Error('Unbound graph edge');
    return {
      from,
      to,
      kind: text(e.kind, 120),
      resolution: e.resolution == null ? 'Not recorded' : text(e.resolution, 120),
      path: e.evidencePath == null ? null : readPath(e.evidencePath),
      line: e.evidenceLine == null ? null : safeInteger(e.evidenceLine, 1),
    };
  });
  return {
    sourceRevision: digest(g.sourceRevision),
    coverage: text(g.coverage, 100),
    nodes,
    edges,
    diagnostics: rows(g.diagnostics, 1000, (x) => text(x, 4000)),
  };
}
type Graph = ReturnType<typeof graph>;
type Frame = { sequence: number; workItemId: string; sourceRevision: string; createdUtc: string };
function manifest(raw: unknown, runId: string): Frame[] {
  const r = record(raw);
  if (r.runId !== runId) throw Error('Wrong replay run');
  const frames = rows(r.frames, 64, (x) => {
    const f = record(x);
    return {
      sequence: safeInteger(f.sequence, 1),
      workItemId: text(f.workItemId, 80),
      sourceRevision: digest(f.sourceRevision),
      createdUtc: date(f.createdUtc),
    };
  });
  distinct(frames.map((f) => String(f.sequence)));
  return frames;
}
export function GraphView({ value }: { value: Graph }) {
  const [search, setSearch] = useState(''),
    [chosen, setChosen] = useState('');
  const nodes = value.nodes.filter((n) =>
    (n.qualifiedName + ' ' + n.kind + ' ' + (n.path ?? ''))
      .toLowerCase()
      .includes(search.toLowerCase()),
  );
  const selected = value.nodes.find((n) => n.id === chosen);
  return (
    <div>
      <p>
        {value.coverage} · {value.nodes.length} entities · {value.edges.length} relationships
      </p>
      <p className="digest">Atlas source revision: {value.sourceRevision}</p>
      <label>
        Find entity
        <input value={search} onChange={(e) => setSearch(e.target.value)} maxLength={200} />
      </label>
      <div className="atlas-entities">
        {nodes.slice(0, 100).map((n) => (
          <button key={n.id} aria-pressed={chosen === n.id} onClick={() => setChosen(n.id)}>
            {n.kind} · {n.qualifiedName}
          </button>
        ))}
      </div>
      {nodes.length > 100 && (
        <p className="muted">Showing first 100 matching entities; refine the search.</p>
      )}
      {selected && (
        <article className="planning-card">
          <h4>{selected.qualifiedName}</h4>
          <p>
            {selected.path ?? 'No source path recorded'}
            {selected.line !== null ? ' : ' + selected.line : ''}
          </p>
          {value.edges
            .filter((e) => e.from === selected.id || e.to === selected.id)
            .slice(0, 100)
            .map((e, i) => (
              <p key={i}>
                {e.kind} · {e.resolution} ·{' '}
                {value.nodes.find((n) => n.id === (e.from === selected.id ? e.to : e.from))
                  ?.qualifiedName ?? 'Unknown entity'}
              </p>
            ))}
          <p className="muted">
            Relationships are retained static-analysis evidence, not runtime behavior.
          </p>
        </article>
      )}
      {value.diagnostics.map((d, i) => (
        <p key={i} className="muted">
          {d}
        </p>
      ))}
    </div>
  );
}
function Replay({ runId, frame }: { runId: string; frame: Frame }) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const raw = record(
        await c.engineering('V9AtlasFrame', p, s, { path: { runId, sequence: frame.sequence } }),
      );
      if (
        safeInteger(raw.sequence, 1) !== frame.sequence ||
        raw.sourceRevision !== frame.sourceRevision ||
        raw.workItemId !== frame.workItemId
      )
        throw Error('Wrong retained frame');
      const g = graph(raw.graph, runId);
      if (g.sourceRevision !== frame.sourceRevision) throw Error('Wrong retained graph revision');
      return g;
    },
    [runId, frame.sequence, frame.sourceRevision, frame.workItemId],
  );
  const q = useProjectQuery(
    'atlas-frame:' +
      runId +
      ':' +
      frame.sequence +
      ':' +
      frame.sourceRevision +
      ':' +
      frame.workItemId,
    read,
  );
  return (
    <section className="planning-card">
      <h4>Historical graph #{frame.sequence}</h4>
      <p>
        Only the graph checkpoint is retained here. Historical file text is not reconstructed from
        it.
      </p>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && <GraphView key={frame.sourceRevision} value={q.value} />}
    </section>
  );
}
function Drift({ runId, from, to }: { runId: string; from: Frame; to: Frame }) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const r = record(
        await c.engineering('V9AtlasDrift', p, s, {
          path: { runId },
          query: { from: from.sequence, to: to.sequence },
        }),
      );
      if (
        r.runId !== runId ||
        safeInteger(r.fromSequence, 1) !== from.sequence ||
        safeInteger(r.toSequence, 1) !== to.sequence ||
        r.fromRevision !== from.sourceRevision ||
        r.toRevision !== to.sourceRevision
      )
        throw Error('Wrong drift binding');
      return {
        addedEntities: safeInteger(r.addedEntities),
        removedEntities: safeInteger(r.removedEntities),
        addedRelationships: safeInteger(r.addedRelationships),
        removedRelationships: safeInteger(r.removedRelationships),
        truncated: flag(r.truncated),
        changes: rows(r.changes, 10000, (x) => {
          const c = record(x);
          return {
            operation: text(c.operation, 80),
            category: text(c.category, 80),
            kind: text(c.kind, 120),
            identity: text(c.identity, 2000),
            path: nullable(c.path, sourcePath),
            resolution: text(c.resolution, 80),
          };
        }),
      };
    },
    [runId, from.sequence, from.sourceRevision, to.sequence, to.sourceRevision],
  );
  const q = useProjectQuery(
    'atlas-drift:' +
      runId +
      ':' +
      from.sequence +
      ':' +
      from.sourceRevision +
      ':' +
      to.sequence +
      ':' +
      to.sourceRevision,
    read,
  );
  return (
    <section className="planning-card">
      <h4>
        Retained graph comparison #{from.sequence} → #{to.sequence}
      </h4>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <>
          <p>
            Entities +{q.value.addedEntities} / −{q.value.removedEntities} · Relationships +
            {q.value.addedRelationships} / −{q.value.removedRelationships}
          </p>
          {q.value.changes.slice(0, 100).map((c, i) => (
            <p key={i}>
              {c.operation} · {c.category} · {c.kind} · {c.identity} · {c.path ?? 'No path'} ·{' '}
              {c.resolution}
            </p>
          ))}
          {(q.value.truncated || q.value.changes.length > 100) && (
            <p>Comparison display or server result is truncated.</p>
          )}
        </>
      )}
    </section>
  );
}
function PathTrace({
  runId,
  value,
  from,
  to,
}: {
  runId: string;
  value: Graph;
  from: string;
  to: string;
}) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const raw = record(
        await c.engineering('V9AtlasPath', p, s, {
          path: { runId },
          query: { from, to, maxHops: 6 },
        }),
      );
      if (raw.fromId !== from || raw.toId !== to) throw Error('Wrong path query binding');
      const latest = graph(await c.engineering('V9Atlas', p, s, { path: { runId } }), runId);
      if (latest.sourceRevision !== value.sourceRevision)
        throw Error('Graph changed while tracing');
      const ids = rows(raw.nodeIds, 10000, (x) => text(x, 500));
      if (ids.some((i) => !value.nodes.some((n) => n.id === i))) throw Error('Unknown path node');
      return { found: flag(raw.found), truncated: flag(raw.truncated), ids };
    },
    [runId, value.sourceRevision, from, to, value.nodes],
  );
  const q = useProjectQuery(
    'atlas-path:' + runId + ':' + value.sourceRevision + ':' + from + ':' + to,
    read,
  );
  return (
    <div>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <p>
          {q.value.found
            ? q.value.ids.map((i) => value.nodes.find((n) => n.id === i)!.qualifiedName).join(' → ')
            : 'No path found within the requested bound.'}
          {q.value.truncated ? ' (Truncated)' : ''}
        </p>
      )}
    </div>
  );
}
function SourceEvents({ runId }: { runId: string }) {
  const [after, setAfter] = useState(0);
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const r = record(
        await c.engineering('V9AtlasEvents', p, s, { path: { runId }, query: { after } }),
      );
      if (r.runId !== runId) throw Error('Wrong source event run');
      let cursor = after;
      const events = rows(r.events, 50, (x) => {
        const e = record(x),
          seq = safeInteger(e.sequence, 1);
        if (e.runId !== runId || seq <= cursor) throw Error('Wrong source event cursor');
        cursor = seq;
        return {
          seq,
          revision: digest(e.sourceRevision),
          work: text(e.workItemId, 80),
          createdUtc: date(e.createdUtc),
          changes: rows(e.changes, 12, (x) => {
            const ch = record(x);
            return {
              path: sourcePath(ch.path),
              kind: text(ch.kind, 80),
              sha256: digest(ch.sha256),
            };
          }),
        };
      });
      return { events, last: safeInteger(r.lastSequence) };
    },
    [runId, after],
  );
  const q = useProjectQuery('atlas-events:' + runId + ':' + after, read);
  return (
    <section>
      <h4>Committed source changes</h4>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value?.events.map((e) => (
        <details key={e.seq}>
          <summary>
            #{e.seq} · {e.work} · {e.createdUtc}
          </summary>
          <p className="digest">{e.revision}</p>
          {e.changes.map((ch) => (
            <p key={ch.path} className="digest">
              {ch.kind} · {ch.path} · {ch.sha256}
            </p>
          ))}
        </details>
      ))}
      <button disabled={after === 0 || q.loading} onClick={() => setAfter(0)}>
        First page
      </button>
      <button
        disabled={
          q.loading || !q.value?.events.length || q.value.events.at(-1)!.seq >= q.value.last
        }
        onClick={() => setAfter(q.value!.events.at(-1)!.seq)}
      >
        Next page
      </button>
    </section>
  );
}
export function AtlasWorkspace({ run }: { run: Run }) {
  const runId = run.run.id;
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const [g, m] = await Promise.all([
        c.engineering('V9Atlas', p, s, { path: { runId } }),
        c.engineering('V9AtlasReplay', p, s, { path: { runId } }),
      ]);
      return { graph: graph(g, runId), frames: manifest(m, runId) };
    },
    [runId],
  );
  const q = useProjectQuery('atlas:' + runId, read);
  const [frame, setFrame] = useState(0),
    [from, setFrom] = useState(0),
    [to, setTo] = useState(0),
    [trace, setTrace] = useState<{ from: string; to: string } | null>(null);
  const [start, setStart] = useState(''),
    [end, setEnd] = useState('');
  const selected = q.value?.frames.find((f) => f.sequence === frame),
    a = q.value?.frames.find((f) => f.sequence === from),
    b = q.value?.frames.find((f) => f.sequence === to);
  return (
    <section className="next-step">
      <h3>Code Atlas</h3>
      <p className="muted">
        Graph revisions and engineering source fingerprints are distinct. Static analysis, not
        tested behavior.
      </p>
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && (
        <>
          <GraphView key={q.value.graph.sourceRevision} value={q.value.graph} />
          <details>
            <summary>Trace a relationship path</summary>
            <label>
              From
              <select
                value={start}
                onChange={(e) => {
                  setStart(e.target.value);
                  setTrace(null);
                }}
              >
                <option value="">Select entity</option>
                {q.value.graph.nodes.slice(0, 1000).map((n) => (
                  <option value={n.id} key={n.id}>
                    {n.qualifiedName}
                  </option>
                ))}
              </select>
            </label>
            <label>
              To
              <select
                value={end}
                onChange={(e) => {
                  setEnd(e.target.value);
                  setTrace(null);
                }}
              >
                <option value="">Select entity</option>
                {q.value.graph.nodes.slice(0, 1000).map((n) => (
                  <option value={n.id} key={n.id}>
                    {n.qualifiedName}
                  </option>
                ))}
              </select>
            </label>
            <button
              disabled={q.loading || !!q.error || !start || !end || start === end}
              onClick={() => setTrace({ from: start, to: end })}
            >
              Trace up to six hops
            </button>
            {trace && (
              <PathTrace
                key={trace.from + ':' + trace.to}
                runId={runId}
                value={q.value.graph}
                from={trace.from}
                to={trace.to}
              />
            )}
          </details>
          <label>
            Retained checkpoint
            <select value={frame} onChange={(e) => setFrame(Number(e.target.value))}>
              <option value={0}>None</option>
              {q.value.frames.map((f) => (
                <option key={f.sequence} value={f.sequence}>
                  #{f.sequence} · {f.workItemId}
                </option>
              ))}
            </select>
          </label>
          {selected && <Replay key={selected.sequence} runId={runId} frame={selected} />}
          <details>
            <summary>Compare retained checkpoints</summary>
            {[
              { label: 'From checkpoint', v: from, set: setFrom },
              { label: 'To checkpoint', v: to, set: setTo },
            ].map((item) => (
              <label key={item.label}>
                {item.label}
                <select value={item.v} onChange={(e) => item.set(Number(e.target.value))}>
                  <option value={0}>Select</option>
                  {q.value!.frames.map((f) => (
                    <option key={f.sequence} value={f.sequence}>
                      #{f.sequence} · {f.workItemId}
                    </option>
                  ))}
                </select>
              </label>
            ))}
            {a && b && a.sequence !== b.sequence && (
              <Drift key={a.sequence + ':' + b.sequence} runId={runId} from={a} to={b} />
            )}
          </details>
        </>
      )}
      <SourceEvents runId={runId} />
    </section>
  );
}

/** Only explicitly selected retained graph checkpoints for this exact run and
 * work item. Do not substitute the latest graph for an older task selection. */
export function TaskAtlas({ runId, workItemId }: { runId: string; workItemId: string }) {
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      manifest(await c.engineering('V9AtlasReplay', p, s, { path: { runId } }), runId),
    [runId],
  );
  const q = useProjectQuery('task-atlas-frames:' + runId, read);
  const [selected, setSelected] = useState<Frame | null>(null),
    [comparison, setComparison] = useState<Frame | null>(null);
  const frames = q.value?.filter((f) => f.workItemId === workItemId) ?? [];
  const frameKey = (f: Frame) => f.sequence + ':' + f.sourceRevision + ':' + f.workItemId;
  const present = selected && frames.some((f) => frameKey(f) === frameKey(selected));
  const comparisonPresent =
    comparison && q.value?.some((f) => frameKey(f) === frameKey(comparison));
  return (
    <section>
      <p className="muted">
        Retained graph checkpoints for this run and work item. Their graph revisions are distinct
        from the selected file hashes.
      </p>
      {q.loading && <p role="status">Reading retained checkpoints…</p>}
      {q.error && <p role="alert">{q.error}</p>}
      {!q.loading && !q.error && !frames.length && <p>No matching retained graph checkpoint.</p>}
      <label>
        Graph checkpoint
        <select
          value={selected ? frameKey(selected) : ''}
          onChange={(e) => {
            setSelected(frames.find((f) => frameKey(f) === e.target.value) ?? null);
            setComparison(null);
          }}
          disabled={q.loading || !!q.error}
        >
          <option value="">Select checkpoint</option>
          {selected && !present && (
            <option value={frameKey(selected)}>
              Retained selection #{selected.sequence} (not in latest list)
            </option>
          )}
          {frames.map((f) => (
            <option key={frameKey(f)} value={frameKey(f)}>
              #{f.sequence} · {f.createdUtc}
            </option>
          ))}
        </select>
      </label>
      {selected && (
        <>
          <p className="digest">Selected revision: {selected.sourceRevision}</p>
          <Replay key={frameKey(selected)} runId={runId} frame={selected} />
          <label>
            Compare from another retained checkpoint
            <select
              value={comparison ? frameKey(comparison) : ''}
              disabled={q.loading || !!q.error}
              onChange={(e) =>
                setComparison(q.value?.find((f) => frameKey(f) === e.target.value) ?? null)
              }
            >
              <option value="">No comparison</option>
              {comparison && !comparisonPresent && (
                <option value={frameKey(comparison)}>
                  Retained selection #{comparison.sequence} (not in latest list)
                </option>
              )}
              {q.value
                ?.filter((f) => f.sequence !== selected.sequence)
                .map((f) => (
                  <option key={frameKey(f)} value={frameKey(f)}>
                    #{f.sequence} · {f.workItemId}
                  </option>
                ))}
            </select>
          </label>
          {comparison && (
            <Drift
              key={frameKey(comparison) + '→' + frameKey(selected)}
              runId={runId}
              from={comparison}
              to={selected}
            />
          )}
        </>
      )}
    </section>
  );
}
