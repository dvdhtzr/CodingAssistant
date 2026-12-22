import { useEffect, useRef, useState } from 'react';
import { getJson, projectPath } from '../shared/api';
import { DiagnosticExportPanel } from './DiagnosticExportPanel';
import { ProtectedCaptureInspector } from './ProtectedCaptureInspector';
import {
  changeRecording,
  confirmationFor,
  purgeConfirmation,
  purgeDiagnostics,
  recordingState,
  type QualifiedPolicy,
  type RecordingLevel,
  type RecordingState,
} from './recordingPolicy';

export function RecordingPanel({
  projectId,
  initialInvocationId,
}: {
  projectId: string;
  initialInvocationId?: string;
}) {
  const [state, setState] = useState<RecordingState>('loading');
  const [refresh, setRefresh] = useState(0);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const pending = useRef<AbortController | null>(null);
  useEffect(() => {
    if (!projectId) return;
    const abort = new AbortController();
    setState('loading');
    getJson<unknown>(projectPath(projectId) + '/observatory/recording', abort.signal)
      .then((raw) => {
        if (!abort.signal.aborted) setState(recordingState(raw, projectId));
      })
      .catch(() => {
        if (!abort.signal.aborted) setState('unavailable');
      });
    return () => {
      abort.abort();
      pending.current?.abort();
    };
  }, [projectId, refresh]);

  async function change(current: QualifiedPolicy, level: RecordingLevel, confirmation: string) {
    if (pending.current) return;
    const abort = new AbortController();
    pending.current = abort;
    setBusy(true);
    setNotice('Submitting exact revision and confirmation.');
    try {
      const next = await changeRecording(projectId, current, level, confirmation, abort.signal);
      if (!abort.signal.aborted) {
        setState(next);
        setNotice('Recording consent changed. Earlier revisions are unavailable.');
      }
    } catch {
      if (!abort.signal.aborted) {
        setState('unavailable');
        setNotice('Policy change not confirmed. Refresh current policy before another attempt.');
      }
    } finally {
      if (pending.current === abort) pending.current = null;
      if (!abort.signal.aborted) setBusy(false);
    }
  }

  async function purge(current: QualifiedPolicy, confirmation: string) {
    if (pending.current) return;
    const abort = new AbortController();
    pending.current = abort;
    setBusy(true);
    setNotice('Submitting one bounded diagnostic purge.');
    try {
      const result = await purgeDiagnostics(projectId, current, confirmation, abort.signal);
      if (!abort.signal.aborted) {
        setState(result.next);
        setNotice(
          'Purged ' +
            result.contentRemoved +
            ' encrypted captures and ' +
            result.metadataRemoved +
            ' optional metadata records. ' +
            (result.hasMore
              ? 'More remain; confirm the next revision explicitly.'
              : 'No optional captures remain.'),
        );
      }
    } catch {
      if (!abort.signal.aborted) {
        setState('unavailable');
        setNotice('Purge result not confirmed. Refresh current policy before another attempt.');
      }
    } finally {
      if (pending.current === abort) pending.current = null;
      if (!abort.signal.aborted) setBusy(false);
    }
  }

  return (
    <section className="feed" aria-label="Project recording policy">
      <div className="panel-header">
        <h2>Recording policy</h2>
        <span>
          {typeof state === 'object' && state.canChange
            ? state.keyReady === undefined
              ? 'Qualification only'
              : 'Owner consent'
            : 'Read only'}
        </span>
      </div>
      <div className="scroll">
        <p className="notice" role="status">
          {!projectId
            ? 'Choose a project'
            : state === 'locked'
              ? 'Operational · Protected capture locked'
              : state === 'loading'
                ? 'Reading policy'
                : state === 'unavailable'
                  ? 'Recording status unavailable'
                  : state.level === 'Operational'
                    ? 'Operational · No current protected consent'
                    : state.level +
                      (state.keyReady === undefined
                        ? ' · Qualification-only protected readback'
                        : state.keyReady
                          ? ' · Current protected consent'
                          : ' · Key unavailable')}
        </p>
        <p>
          Detailed and Full Protocol require Windows protected availability and explicit project
          consent. Operational is the default.
        </p>
        <p className="notice">Operational observations continue to contain metadata only.</p>
        {typeof state === 'object' && state.keyReady === false && (
          <p role="status" className="notice">
            Protected key unavailable. Initial setup requires the separate offline Host key
            initialization command. Do not replace a missing or corrupt previously initialized key.
            Revocation remains available.
          </p>
        )}
        {notice && (
          <p role="status" className="notice">
            {notice}
          </p>
        )}
        {(state === 'unavailable' || (typeof state === 'object' && state.keyReady === false)) &&
          projectId && (
            <button
              onClick={() => {
                setNotice('');
                setRefresh((n) => n + 1);
              }}
            >
              Refresh recording policy
            </button>
          )}
        {typeof state === 'object' && state.canChange && (
          <PolicyControls
            key={projectId + ':' + state.revision}
            projectId={projectId}
            current={state}
            busy={busy}
            onChange={change}
          />
        )}
        {typeof state === 'object' && state.canPurge && state.level === 'Operational' && (
          <PurgeControls
            key={'purge:' + projectId + ':' + state.revision}
            projectId={projectId}
            current={state}
            busy={busy}
            onPurge={purge}
          />
        )}
        {typeof state === 'object' &&
          state.level !== 'Operational' &&
          state.canAccessDiagnostics &&
          !busy && (
            <DiagnosticExportPanel
              key={'inventory:' + projectId + ':' + state.revision}
              projectId={projectId}
              revision={state.revision}
              level={state.level}
              initialInvocationId={initialInvocationId}
            />
          )}
        {typeof state === 'object' && state.level !== 'Operational' && !busy && (
          <ProtectedCaptureInspector
            key={projectId + ':' + state.revision}
            projectId={projectId}
            revision={state.revision}
            level={state.level}
            initialInvocationId={initialInvocationId}
          />
        )}
      </div>
    </section>
  );
}

function PolicyControls({
  projectId,
  current,
  busy,
  onChange,
}: {
  projectId: string;
  current: QualifiedPolicy;
  busy: boolean;
  onChange: (
    current: QualifiedPolicy,
    level: RecordingLevel,
    confirmation: string,
  ) => Promise<void>;
}) {
  const [level, setLevel] = useState<RecordingLevel>(current.level);
  const [phrase, setPhrase] = useState('');
  const expected = confirmationFor(projectId, current.revision, level);
  return (
    <section className="protected-inspector" aria-label="Recording consent controls">
      <h3>Explicit project consent · revision {current.revision}</h3>
      <p className="notice">
        Detailed persists sanitized instructions, context, answers and tool results locally. Full
        Protocol additionally retains selected provider-native fields. Sanitization cannot recognize
        every secret. Protected content is encrypted, may remain for up to seven days, and never
        collected retroactively. Operational revokes access; revocation does not purge retained
        encrypted records. Every change invalidates previous revisions, including renewal of the
        same level.
      </p>
      <label>
        New recording level{' '}
        <select
          value={level}
          disabled={busy}
          onChange={(e) => {
            setLevel(e.target.value as RecordingLevel);
            setPhrase('');
          }}
        >
          <option>Operational</option>
          <option>Detailed</option>
          <option>FullProtocol</option>
        </select>
      </label>
      <p>Type this exact confirmation to authorize this project and revision:</p>
      <code>{expected}</code>
      <label>
        Recording confirmation{' '}
        <input
          autoComplete="off"
          spellCheck={false}
          maxLength={100}
          value={phrase}
          disabled={busy}
          onChange={(e) => setPhrase(e.target.value)}
        />
      </label>
      <button
        disabled={
          busy || phrase !== expected || (level !== 'Operational' && current.keyReady === false)
        }
        onClick={() => {
          const confirmation = phrase;
          setPhrase('');
          void onChange(current, level, confirmation);
        }}
      >
        Confirm recording change
      </button>
    </section>
  );
}

function PurgeControls({
  projectId,
  current,
  busy,
  onPurge,
}: {
  projectId: string;
  current: QualifiedPolicy;
  busy: boolean;
  onPurge: (current: QualifiedPolicy, confirmation: string) => Promise<void>;
}) {
  const [phrase, setPhrase] = useState('');
  const expected = purgeConfirmation(projectId, current.revision);
  return (
    <section className="protected-inspector" aria-label="Purge optional diagnostics">
      <h3>Permanent logical removal of optional diagnostics</h3>
      <p className="notice">
        Each confirmation removes at most 64 encrypted captures and 64 optional metadata records for
        this project only. Authoritative activity, engineering records and audit receipts are
        retained. SQLite WAL, backups and filesystem remnants are not guaranteed erased. Revocation
        is required first.
      </p>
      <code>{expected}</code>
      <label>
        Purge confirmation{' '}
        <input
          autoComplete="off"
          spellCheck={false}
          maxLength={100}
          value={phrase}
          disabled={busy}
          onChange={(e) => setPhrase(e.target.value)}
        />
      </label>
      <button
        disabled={busy || phrase !== expected}
        onClick={() => {
          const confirmation = phrase;
          setPhrase('');
          void onPurge(current, confirmation);
        }}
      >
        Purge one batch
      </button>
    </section>
  );
}
