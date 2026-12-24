import type { ReactNode } from 'react';

/** The one layout every route renders inside: a persistent navigation rail, a
 * page-specific centre pane, and a persistent diagnostic console. Only the centre
 * slot changes with the route; the two side regions keep their position. */
export function WorkstationShell({
  nav,
  children,
  console: consolePane,
  mainLabel = 'Project workroom',
}: {
  nav: ReactNode;
  children: ReactNode;
  console: ReactNode;
  mainLabel?: string;
}) {
  return (
    <div className="workspace ef-workspace dx-workspace">
      <aside className="sidebar ef-rail" aria-label="Projects and navigation">
        {nav}
      </aside>
      <main id="mission-content" className="main-workspace" aria-label={mainLabel} tabIndex={-1}>
        {children}
      </main>
      {consolePane !== null && <div className="dx-region">{consolePane}</div>}
    </div>
  );
}
