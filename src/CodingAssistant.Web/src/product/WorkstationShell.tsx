import type { ReactNode } from 'react';

/** The one layout every route renders inside: a persistent navigation rail, a
 * page-specific centre pane, a persistent inspector, and a persistent session log across
 * the foot. Only the centre slot changes with the route; the three other regions keep
 * their position, so navigating never moves the owner's instruments. */
export function WorkstationShell({
  nav,
  children,
  console: consolePane,
  log,
  mainLabel = 'Project workroom',
}: {
  nav: ReactNode;
  children: ReactNode;
  console: ReactNode;
  log?: ReactNode;
  mainLabel?: string;
}) {
  return (
    <div className="workspace ef-workspace dx-workspace" data-log={log ? 'on' : 'off'}>
      <aside className="sidebar ef-rail" aria-label="Projects and navigation">
        {nav}
      </aside>
      <main id="mission-content" className="main-workspace" aria-label={mainLabel} tabIndex={-1}>
        {children}
      </main>
      {consolePane !== null && <div className="dx-region">{consolePane}</div>}
      {log != null && <div className="dx-session-region">{log}</div>}
    </div>
  );
}
