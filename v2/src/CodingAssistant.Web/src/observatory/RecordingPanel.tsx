import { useEffect, useState } from 'react';
import { getJson, projectPath } from '../shared/api';

export function RecordingPanel({ projectId }: { projectId: string }) {
  const [state, setState] = useState<'loading' | 'locked' | 'unavailable'>('loading');
  useEffect(() => {
    if (!projectId) return;
    const abort = new AbortController();
    getJson<unknown>(projectPath(projectId) + '/observatory/recording', abort.signal).then(raw => {
      if (abort.signal.aborted) return;
      const value = raw as Record<string, unknown> | null;
      setState(value && value.projectId === projectId && value.revision === 0 &&
        value.level === 'Operational' && value.protectedCaptureQualified === false &&
        value.protectedCaptureAvailable === false && value.reason === 'SecurityQualificationPending'
        ? 'locked' : 'unavailable');
    }).catch(() => { if (!abort.signal.aborted) setState('unavailable'); });
    return () => abort.abort();
  }, [projectId]);
  return <section className="feed" aria-label="Project recording policy">
    <div className="panel-header"><h2>Recording policy</h2><span>Read only</span></div>
    <div className="scroll">
      <p className="notice" role="status">{!projectId ? 'Choose a project' :
        state === 'locked' ? 'Operational · Protected capture locked' :
        state === 'loading' ? 'Reading policy' : 'Recording status unavailable'}</p>
      <p>Detailed and Full Protocol require security qualification and explicit project consent. Collection cannot be enabled in this build.</p>
      <p className="notice">Operational observations continue to contain metadata only. No protected recording action is available.</p>
    </div>
  </section>;
}
