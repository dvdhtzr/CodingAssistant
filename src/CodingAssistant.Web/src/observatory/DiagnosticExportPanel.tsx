import { useEffect, useRef, useState } from 'react';
import { getJson, projectPath } from '../shared/api';
import { exportDiagnostics, exportPhrase, inventory, type Inventory } from './diagnosticExport';
import { hexId, type ProtectedLevel } from './protectedCaptures';

export function DiagnosticExportPanel({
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
  const [rows, setRows] = useState<Inventory | null>(null);
  const [captureId, setCaptureId] = useState('');
  const [phrase, setPhrase] = useState('');
  const [busy, setBusy] = useState(false);
  const [status, setStatus] = useState('Read retained inventory explicitly.');
  const pending = useRef<AbortController | null>(null);
  const selected =
    rows?.captures.find((row) => row.capture.captureId === captureId)?.capture ?? null;
  const expected = exportPhrase(projectId, invocation, revision, selected?.captureId ?? null);
  function clear() {
    pending.current?.abort();
    pending.current = null;
    setRows(null);
    setCaptureId('');
    setPhrase('');
    setBusy(false);
  }
  useEffect(() => {
    const hidden = () => {
      if (document.visibilityState !== 'visible') clear();
    };
    const hide = () => clear();
    document.addEventListener('visibilitychange', hidden);
    window.addEventListener('pagehide', hide);
    return () => {
      document.removeEventListener('visibilitychange', hidden);
      window.removeEventListener('pagehide', hide);
      pending.current?.abort();
    };
  }, []);
  async function read() {
    clear();
    const abort = new AbortController();
    pending.current = abort;
    setBusy(true);
    try {
      const raw = await getJson<unknown>(
        projectPath(projectId) +
          '/observatory/invocations/' +
          invocation +
          '/inventory?revision=' +
          revision,
        abort.signal,
      );
      if (!abort.signal.aborted) {
        const parsed = inventory(raw, projectId, invocation, revision, level);
        setRows(parsed);
        setStatus(
          parsed.hasMore
            ? 'First 50 retained metadata records; additional records not shown.'
            : 'Retained inventory readback.',
        );
      }
    } catch {
      if (!abort.signal.aborted) setStatus('Inventory unavailable or consent changed.');
    } finally {
      if (pending.current === abort) {
        pending.current = null;
        setBusy(false);
      }
    }
  }
  async function download() {
    if (!rows || busy || phrase !== expected) return;
    const abort = new AbortController();
    pending.current = abort;
    setBusy(true);
    setPhrase('');
    try {
      const blob = await exportDiagnostics(
        projectId,
        invocation,
        revision,
        level,
        selected,
        phrase,
        abort.signal,
      );
      if (abort.signal.aborted || document.visibilityState !== 'visible') return;
      const url = URL.createObjectURL(blob);
      try {
        const link = document.createElement('a');
        link.href = url;
        link.download =
          'observatory-' +
          invocation +
          '-' +
          (selected ? selected.captureId : 'metadata') +
          '.json';
        link.click();
        setStatus('Local JSON download requested. Manage the exported file separately.');
      } finally {
        setTimeout(() => URL.revokeObjectURL(url), 0);
      }
    } catch {
      if (!abort.signal.aborted) {
        clear();
        setStatus('Export unavailable or consent changed. Read inventory again.');
      }
    } finally {
      if (pending.current === abort) {
        pending.current = null;
        setBusy(false);
      }
    }
  }
  return (
    <section className="protected-inspector" aria-label="Diagnostic inventory and export">
      <h3>Retained capture inventory and local JSON export</h3>
      <p>
        Metadata can outlive encrypted bodies. Current consent is required for inventory and export.
        Content expiry is not proof of physical deletion. An exported file is outside the retention
        and revocation boundary. It can contain sensitive sanitized text; no automatic uploads.
      </p>
      <label>
        Inventory invocation ID{' '}
        <input
          value={invocation}
          maxLength={32}
          onChange={(e) => {
            clear();
            setInvocation(e.target.value);
            setStatus('Choose an exact invocation.');
          }}
        />
      </label>
      <button disabled={!hexId(invocation) || busy} onClick={() => void read()}>
        Read retained inventory
      </button>
      <p role="status">{status}</p>
      {rows && (
        <>
          {rows.captures.map((row) => (
            <p key={row.capture.captureId}>
              {row.capture.classification} · round {row.capture.round} ·
              {Date.parse(row.capture.expiresUtc) <= Date.now()
                ? ' Content expired'
                : ' Content expiry ' + row.capture.expiresUtc}
              {' · metadata expiry ' + row.metadataExpiresUtc} ·{' '}
              {row.capture.redacted ? 'Redaction/omission marked' : 'No redaction marked'}
              {row.capture.truncated ? ' · Truncated' : ''}
            </p>
          ))}
          <label>
            Export selection{' '}
            <select
              value={captureId}
              disabled={busy}
              onChange={(e) => {
                setCaptureId(e.target.value);
                setPhrase('');
              }}
            >
              <option value="">Metadata only (default)</option>
              {rows.captures
                .filter((row) => Date.parse(row.capture.expiresUtc) > Date.now())
                .map((row) => (
                  <option key={row.capture.captureId} value={row.capture.captureId}>
                    {row.capture.classification} · {row.capture.captureId}
                  </option>
                ))}
            </select>
          </label>
          <code>{expected}</code>
          <label>
            Export confirmation{' '}
            <input
              autoComplete="off"
              spellCheck={false}
              maxLength={160}
              value={phrase}
              disabled={busy}
              onChange={(e) => setPhrase(e.target.value)}
            />
          </label>
          <button disabled={busy || phrase !== expected} onClick={() => void download()}>
            Download confirmed JSON
          </button>
        </>
      )}
    </section>
  );
}
