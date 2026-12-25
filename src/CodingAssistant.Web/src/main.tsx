import { createRoot } from 'react-dom/client';
import { Coordination } from './coordination/Coordination';
import './coordination/coordination.css';
import { Capabilities } from './capabilities/Capabilities';
import { Knowledge } from './knowledge/Knowledge';
import './knowledge/knowledge.css';
import { Observatory } from './observatory/Observatory';
// The page-level resets belong to this standalone entry only. observatory.css carries the
// pane rules, scoped to .obs-pane, so the product shell can mount the same panes.
import './observatory/standalone.css';
import './observatory/observatory.css';

createRoot(document.getElementById('root')!).render(
  <div className="obs-pane">
    {location.hash === '#mcp' ? (
      <Capabilities />
    ) : location.hash === '#knowledge' ? (
      <Knowledge />
    ) : location.hash === '#coordination' ? (
      <Coordination />
    ) : (
      <Observatory />
    )}
  </div>,
);
