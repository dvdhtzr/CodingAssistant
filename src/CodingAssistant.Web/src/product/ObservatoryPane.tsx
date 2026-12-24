import { ProjectWorkspace } from '../observatory/Observatory';
import { AuthorizationWorkspace } from '../coordination/Coordination';
import { useProjectScope } from './scope';

/** The Observatory and repair-coordination workspaces, mounted in the product shell.
 *
 * Only the inner, project-scoped workspace is mounted: the standalone bundle's own topbar
 * and project picker stay behind, because the shell already owns project selection. The
 * panes read the same authenticated, feature-gated Host readback as the standalone
 * /observatory route, which the Host still serves unchanged. Every rule in
 * observatory.css is scoped to `.obs-pane`, so mounting it here cannot reach the shell's
 * theme tokens, base font size or navigation.
 *
 * The pane opens its own activity readback while it is mounted, exactly as the standalone
 * page does. Unmounting it on a route change aborts that readback, so only the route that
 * needs it pays for it. */
export function ObservatoryPane({ kind }: { kind: 'observatory' | 'coordination' }) {
  const { projectId } = useProjectScope();
  if (!projectId) return <p>Select a project to read its saved operational evidence.</p>;
  return (
    <section className="obs-pane obs-embedded" aria-label={title[kind]}>
      <h2 className="obs-embedded-title">{title[kind]}</h2>
      {kind === 'observatory' ? (
        <ProjectWorkspace key={projectId} projectId={projectId} />
      ) : (
        <AuthorizationWorkspace key={projectId} project={projectId} />
      )}
    </section>
  );
}

const title = {
  observatory: 'Inference Observatory',
  coordination: 'Repair coordination',
} as const;
