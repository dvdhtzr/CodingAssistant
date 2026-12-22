import { useCallback, useState } from 'react';
import { useProjectScope, useProjectQuery } from './scope';
import type { ProductClient } from './client';
import { historyPage, historyDetail } from '../observatory/history';
import { operationalTrace, observedOperation } from '../observatory/observation';
type PageRequest = { prefix: string; watermark: number | null; before: number | null };
export function ObservationHistory() {
  const [open, setOpen] = useState(false);
  return (
    <section className="next-step">
      <h3>Saved invocation history</h3>
      <p>Read-only operational evidence. No protected capture or raw provider output.</p>
      <button onClick={() => setOpen((v) => !v)}>
        {open ? 'Close' : 'Inspect'} invocation history
      </button>
      {open && <History />}
    </section>
  );
}
function History() {
  const { projectId } = useProjectScope();
  const [prefix, setPrefix] = useState(''),
    [request, setRequest] = useState<PageRequest>({ prefix: '', watermark: null, before: null });
  const [selected, setSelected] = useState<{ id: string; watermark: number } | null>(null);
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) => {
      const raw = await c.capability('V9ObservationHistory', p, s, {
        query: {
          prefix: request.prefix || undefined,
          watermark: request.watermark ?? undefined,
          before: request.before ?? undefined,
          limit: 25,
        },
      });
      return historyPage(raw, request.watermark, request.before, request.prefix);
    },
    [request],
  );
  const q = useProjectQuery('observation-history:' + JSON.stringify(request), read);
  return (
    <div>
      <label>
        Invocation ID prefix
        <input value={prefix} maxLength={32} onChange={(e) => setPrefix(e.target.value)} />
      </label>
      <button
        disabled={!/^[a-f0-9]{0,32}$/.test(prefix) || q.loading}
        onClick={() => {
          setSelected(null);
          setRequest({ prefix, watermark: null, before: null });
          q.reload();
        }}
      >
        Read invocation history
      </button>
      {q.loading && <p role="status">Reading saved invocations…</p>}
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && !q.error && (
        <>
          <p>Watermark {q.value.watermark}</p>
          {q.value.invocations.length === 0 && <p>No saved invocations.</p>}
          {q.value.invocations.map((v) => (
            <article className="task-card" key={v.invocationId}>
              <p className="digest">{v.invocationId}</p>
              <p>
                {v.observationCount} observations · #{v.firstSequence}–{v.lastSequence}
              </p>
              <button
                onClick={() => setSelected({ id: v.invocationId, watermark: q.value!.watermark })}
              >
                Inspect saved observations
              </button>
              <a
                href={
                  '/observatory?project=' + projectId + '&view=history&invocation=' + v.invocationId
                }
                target="_blank"
                rel="noopener noreferrer"
              >
                Open in Observatory ↗
              </a>
            </article>
          ))}
          {q.value.nextBefore !== null && (
            <button
              disabled={q.loading}
              onClick={() => {
                setSelected(null);
                setRequest({
                  prefix: request.prefix,
                  watermark: q.value!.watermark,
                  before: q.value!.nextBefore,
                });
              }}
            >
              Older invocations
            </button>
          )}
        </>
      )}
      {selected && (
        <InvocationHistoryDetail
          key={selected.id + ':' + selected.watermark}
          invocationId={selected.id}
          watermark={selected.watermark}
        />
      )}
    </div>
  );
}
export function InvocationHistoryDetail({
  invocationId,
  watermark,
}: {
  invocationId: string;
  watermark: number;
}) {
  const [after, setAfter] = useState(0);
  const read = useCallback(
    async (c: ProductClient, p: string, s: AbortSignal) =>
      historyDetail(
        await c.capability('V9ObservationDetail', p, s, {
          path: { invocationId },
          query: { watermark, after, limit: 100 },
        }),
        invocationId,
        watermark,
        after,
      ),
    [invocationId, watermark, after],
  );
  const q = useProjectQuery(
    'observation-detail:' + invocationId + ':' + watermark + ':' + after,
    read,
  );
  return (
    <section className="next-step">
      <h4>Saved observations at watermark {watermark}</h4>
      {q.loading && <p role="status">Reading observations…</p>}
      {q.error && <p role="alert">{q.error}</p>}
      {q.value && !q.error && (
        <>
          {!q.value.events.length && <p>No matching saved observations at this watermark.</p>}
          {q.value.events.map((e) => {
            const trace = operationalTrace(e),
              operation = observedOperation(e);
            return (
              <details key={e.sequence}>
                <summary>
                  #{e.sequence} · {e.actor} · {e.kind} · {e.label}
                </summary>
                <p>{trace?.stage ?? e.kind}</p>
                <p>
                  {operation?.id ?? 'Historical operation'} · Round {trace?.round} · Attempt{' '}
                  {trace?.attempt} · {e.model ?? 'Model unavailable'}
                </p>
                {trace?.leaseId && <p className="digest">Lease {trace.leaseId}</p>}
                {operation && <p className="digest">Reference {operation.referenceSha256}</p>}
                {e.sourceSha256 && <p className="digest">Source {e.sourceSha256}</p>}
                <p className="muted">
                  Operational observation; a transport response or accepted candidate is not a
                  committed artifact or verified outcome.
                </p>
              </details>
            );
          })}
          {q.value.nextAfter !== null && (
            <button disabled={q.loading} onClick={() => setAfter(q.value!.nextAfter!)}>
              Next observations
            </button>
          )}
        </>
      )}
    </section>
  );
}
