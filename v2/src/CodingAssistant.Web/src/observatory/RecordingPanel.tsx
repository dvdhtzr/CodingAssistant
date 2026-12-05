import { useEffect, useRef, useState } from 'react';
import { getJson, projectPath } from '../shared/api';
import { ProtectedCaptureInspector } from './ProtectedCaptureInspector';
import { changeRecording, confirmationFor, recordingState, type QualifiedPolicy, type RecordingLevel, type RecordingState } from './recordingPolicy';

export function RecordingPanel({ projectId, initialInvocationId }: { projectId: string; initialInvocationId?: string }) {
  const [state, setState] = useState<RecordingState>('loading');
  const [refresh, setRefresh] = useState(0);
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState('');
  const pending = useRef<AbortController | null>(null);
  useEffect(() => {
    if (!projectId) return;
    const abort = new AbortController();
    setState('loading');
    getJson<unknown>(projectPath(projectId) + '/observatory/recording', abort.signal).then(raw => {
      if (!abort.signal.aborted) setState(recordingState(raw, projectId));
    }).catch(() => { if (!abort.signal.aborted) setState('unavailable'); });
    return () => { abort.abort(); pending.current?.abort(); };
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

  return <section className="feed" aria-label="Project recording policy">
    <div className="panel-header"><h2>Recording policy</h2><span>{typeof state === 'object' && state.canChange ? 'Qualification only' : 'Read only'}</span></div>
    <div className="scroll">
      <p className="notice" role="status">{!projectId ? 'Choose a project' :
        state === 'locked' ? 'Operational · Protected capture locked' :
        state === 'loading' ? 'Reading policy' : state === 'unavailable' ? 'Recording status unavailable' :
        state.level === 'Operational' ? 'Operational · No current protected consent' :
        state.level + ' · Qualification-only protected readback'}</p>
      <p>Detailed and Full Protocol require security qualification and explicit project consent. Production collection remains locked in this build.</p>
      <p className="notice">Operational observations continue to contain metadata only.</p>
      {notice && <p role="status" className="notice">{notice}</p>}
      {state === 'unavailable' && projectId && <button onClick={() => { setNotice(''); setRefresh(n => n + 1); }}>Refresh recording policy</button>}
      {typeof state === 'object' && state.canChange && <PolicyControls key={projectId + ':' + state.revision}
        projectId={projectId} current={state} busy={busy} onChange={change} />}
      {typeof state === 'object' && state.level !== 'Operational' && !busy &&
        <ProtectedCaptureInspector key={projectId + ':' + state.revision}
          projectId={projectId} revision={state.revision} level={state.level} initialInvocationId={initialInvocationId} />}
    </div>
  </section>;
}

function PolicyControls({ projectId, current, busy, onChange }: {
  projectId: string; current: QualifiedPolicy; busy: boolean;
  onChange: (current: QualifiedPolicy, level: RecordingLevel, confirmation: string) => Promise<void>;
}) {
  const [level, setLevel] = useState<RecordingLevel>(current.level);
  const [phrase, setPhrase] = useState('');
  const expected = confirmationFor(projectId, current.revision, level);
  return <section className="protected-inspector" aria-label="Recording consent controls">
    <h3>Explicit project consent · revision {current.revision}</h3>
    <p className="notice">Detailed persists sanitized instructions, context, answers and tool results locally.
      Full Protocol additionally retains selected provider-native fields. Sanitization cannot recognize every secret.
      Protected content is encrypted, may remain for up to seven days, and never collected retroactively.
      Operational revokes access; revocation does not purge retained encrypted records.
      Every change invalidates previous revisions, including renewal of the same level.</p>
    <label>New recording level <select value={level} disabled={busy} onChange={e => {
      setLevel(e.target.value as RecordingLevel); setPhrase('');
    }}><option>Operational</option><option>Detailed</option><option>FullProtocol</option></select></label>
    <p>Type this exact confirmation to authorize this project and revision:</p>
    <code>{expected}</code>
    <label>Recording confirmation <input autoComplete="off" spellCheck={false} maxLength={100}
      value={phrase} disabled={busy} onChange={e => setPhrase(e.target.value)} /></label>
    <button disabled={busy || phrase !== expected} onClick={() => {
      const confirmation = phrase; setPhrase(''); void onChange(current, level, confirmation);
    }}>Confirm recording change</button>
  </section>;
}
