import { createRoot } from 'react-dom/client';
import { Coordination } from './coordination/Coordination';
import './coordination/coordination.css';
import { Capabilities } from './capabilities/Capabilities';
import { Knowledge } from './knowledge/Knowledge';
import './knowledge/knowledge.css';
import { Observatory } from './observatory/Observatory';
import './observatory/observatory.css';

createRoot(document.getElementById('root')!).render(
  location.hash === '#mcp' ? (
    <Capabilities />
  ) : location.hash === '#knowledge' ? (
    <Knowledge />
  ) : location.hash === '#coordination' ? (
    <Coordination />
  ) : (
    <Observatory />
  ),
);
