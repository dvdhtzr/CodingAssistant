import { useEffect, useRef, useState } from 'react';
import { getJson, projectPath } from '../shared/api';
import {
  hexId,
  protectedDetail,
  protectedList,
  type CaptureList,
  type CaptureMetadata,
  type ProtectedLevel,
} from './protectedCaptures';

const displayMilliseconds = 30_000;

export function ProtectedCaptureInspector({
  projectId,
  revision,
  level,
  initialInvocationId,
}: {
  projectId: string;
  revision: number;
  level: ProtectedLevel;
  initialInvocationId?: string;
}) {
  const [invocation, setInvocation] = useState(initialInvocationId ?? '');
  const [list, setList] = useState<CaptureList | null>(null);
  const [detail, setDetail] = useState<{ capture: CaptureMetadata; text: string } | null>(null);
  const [status, setStatus] = useState(
    'Choose an exact invocation to inspect its protected capture metadata.',
  );
  const pending = useRef<AbortController | null>(null);
  const expiryTimer = useRef<ReturnType<typeof setTimeout> | null>(null);

  function cancel() {
    pending.current?.abort();
    pending.current = null;
    if (expiryTimer.current !== null) clearTimeout(expiryTimer.current);
    expiryTimer.current = null;
  }

  useEffect(() => {
    const clear = () => {
      cancel();
      setList(null);
      setDetail(null);
      setStatus('Protected view cleared. Read metadata again to continue.');
    };
    const hidden = () => {
      if (document.visibilityState !== 'visible') clear();
    };
    document.addEventListener('visibilitychange', hidden);
    window.addEventListener('pagehide', clear);
    return () => {
      document.removeEventListener('visibilitychange', hidden);
      window.removeEventListener('pagehide', clear);
      cancel();
    };
  }, []);

  function clearDetail() {
    cancel();
    setDetail(null);
    setStatus('Protected content closed.');
  }

  function start() {
    cancel();
    setDetail(null);
    const abort = new AbortController();
    pending.current = abort;
    return abort;
  }

  function base(id: string) {
    return projectPath(projectId) + '/observatory/invocations/' + id + '/captures';
  }

  async function readList() {
    if (!hexId(invocation)) return;
    const id = invocation;
    const abort = start();
    setList(null);
    setStatus('Reading protected metadata');
    try {
      const raw = await getJson<unknown>(base(id) + '?revision=' + revision, abort.signal);
      if (abort.signal.aborted || pending.current !== abort) return;
      const parsed = protectedList(raw, projectId, id, revision, level);
      setList(parsed);
      setStatus(
        parsed.hasMore
          ? 'First 50 capture metadata records; additional records not shown.'
          : 'Protected metadata readback',
      );
    } catch {
      if (!abort.signal.aborted && pending.current === abort)
        setStatus('Protected metadata unavailable or consent changed.');
    }
  }

  async function inspect(capture: CaptureMetadata) {
    const abort = start();
    setStatus('Reading one protected capture');
    try {
      const raw = await getJson<unknown>(
        base(capture.invocationId) + '/' + capture.captureId + '?revision=' + revision,
        abort.signal,
      );
      if (abort.signal.aborted || pending.current !== abort) return;
      const text = protectedDetail(raw, projectId, capture);
      const remaining = Math.min(displayMilliseconds, Date.parse(capture.expiresUtc) - Date.now());
      if (remaining <= 0 || document.visibilityState !== 'visible')
        throw new Error('Capture unavailable');
      setDetail({ capture, text });
      setStatus('Sanitized protected content · temporary display');
      expiryTimer.current = setTimeout(() => {
        setDetail(null);
        setStatus('Protected display expired. Explicitly read again to continue.');
      }, remaining);
    } catch {
      if (!abort.signal.aborted && pending.current === abort) {
        setList(null);
        setStatus('Protected content unavailable or consent changed. Read metadata again.');
      }
    }
  }

  return (
    <section className="protected-inspector" aria-label="Protected content inspector">
      <h3>Protected content inspector</h3>
      <p className="notice">
        Sanitized stored projections, not raw provider traffic or source verification. Qualified
        rounds show selected prepared fields and completed adapter answers, native calls and actual
        frame counts. Partial streaming text and private reasoning are never recorded. Content is
        read only on request, never cached in browser storage, and cleared when closed, hidden or
        after 30 seconds. Revocation denies subsequent reads; previously delivered text cannot be
        recalled.
      </p>
      <div className="pagebar">
        <label>
          Exact invocation ID{' '}
          <input
            value={invocation}
            maxLength={32}
            onChange={(e) => {
              cancel();
              setInvocation(e.target.value);
              setList(null);
              setDetail(null);
              setStatus('Choose an exact invocation.');
            }}
          />
        </label>
        <button disabled={!hexId(invocation)} onClick={() => void readList()}>
          Read capture metadata
        </button>
      </div>
      <p role="status" className="notice">
        {status}
      </p>
      {list?.captures.map((capture) => (
        <button
          key={capture.captureId}
          className="debug-invocation"
          onClick={() => void inspect(capture)}
        >
          <strong>
            Round {capture.round} · {capture.classification}
            {capture.consultationOrdinal ? ' · consultation ' + capture.consultationOrdinal : ''}
          </strong>
          <small>
            {capture.plaintextBytes} bytes ·{' '}
            {capture.redacted ? 'Redaction/omission marked' : 'No redaction marked'}
            {capture.truncated ? ' · Truncated' : ''} · expires {capture.expiresUtc}
          </small>
          <small>{capture.captureId}</small>
        </button>
      ))}
      {detail && (
        <section aria-label="Protected capture detail" className="protected-detail">
          <div className="panel-header">
            <h3>
              {detail.capture.classification} · round {detail.capture.round}
            </h3>
            <button onClick={clearDetail}>Close protected content</button>
          </div>
          <pre>{detail.text}</pre>
        </section>
      )}
    </section>
  );
}
