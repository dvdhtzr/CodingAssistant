import { useEffect, useState } from 'react';
import { getJson, projectPath } from '../shared/api';
import { ProtectedCaptureInspector } from './ProtectedCaptureInspector';
import type { ProtectedLevel } from './protectedCaptures';

type State = 'loading' | 'locked' | 'unavailable' | 'no-consent' | { level: ProtectedLevel; revision: number };

export function RecordingPanel({ projectId, initialInvocationId }: { projectId: string; initialInvocationId?: string }) {
  const [state, setState] = useState<State>('loading');
  useEffect(() => {
    if (!projectId) return;
    const abort = new AbortController();
    getJson<unknown>(projectPath(projectId) + '/observatory/recording', abort.signal).then(raw => {
      if (abort.signal.aborted) return;
      const value = raw as Record<string, unknown> | null;
      if (!value || value.projectId !== projectId) { setState('unavailable'); return; }
      if (value.revision === 0 && value.level === 'Operational' && value.protectedCaptureQualified === false &&
          value.protectedCaptureAvailable === false && value.reason === 'SecurityQualificationPending') {
        setState('locked');
      } else if (value.protectedCaptureQualified === true && typeof value.revision === 'number' &&
          Number.isSafeInteger(value.revision) && value.revision >= 0) {
        if (value.level === 'Operational' && value.protectedCaptureAvailable === false && value.reason === 'NoCurrentConsent')
          setState('no-consent');
        else if (value.revision > 0 && (value.level === 'Detailed' || value.level === 'FullProtocol') &&
            value.protectedCaptureAvailable === true && value.reason === 'QualificationOnly')
          setState({ level: value.level, revision: value.revision });
        else setState('unavailable');
      } else setState('unavailable');
    }).catch(() => { if (!abort.signal.aborted) setState('unavailable'); });
    return () => abort.abort();
  }, [projectId]);
  return <section className="feed" aria-label="Project recording policy">
    <div className="panel-header"><h2>Recording policy</h2><span>Read only</span></div>
    <div className="scroll">
      <p className="notice" role="status">{!projectId ? 'Choose a project' :
        state === 'locked' ? 'Operational · Protected capture locked' :
        state === 'no-consent' ? 'Operational · No current protected consent' :
        state === 'loading' ? 'Reading policy' : state === 'unavailable' ? 'Recording status unavailable' :
        state.level + ' · Qualification-only protected readback'}</p>
      <p>Detailed and Full Protocol require security qualification and explicit project consent. Collection cannot be enabled through this view.</p>
      <p className="notice">Operational observations continue to contain metadata only. No protected recording action is available.</p>
      {typeof state === 'object' && <ProtectedCaptureInspector key={projectId + ':' + state.revision}
        projectId={projectId} revision={state.revision} level={state.level} initialInvocationId={initialInvocationId} />}
    </div>
  </section>;
}
