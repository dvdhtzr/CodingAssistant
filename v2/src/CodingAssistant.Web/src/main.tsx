import { createRoot } from 'react-dom/client';
import { Coordination } from './coordination/Coordination';
import './coordination/coordination.css';
import { Knowledge } from './knowledge/Knowledge';
import './knowledge/knowledge.css';
import { Observatory } from './observatory/Observatory';
import './observatory/observatory.css';

createRoot(document.getElementById('root')!).render(location.hash === '#knowledge' ? <Knowledge /> : location.hash === '#coordination' ? <Coordination /> : <Observatory />);
