import { createRoot } from 'react-dom/client';
import { Coordination } from './coordination/Coordination';
import './coordination/coordination.css';
import { Observatory } from './observatory/Observatory';
import './observatory/observatory.css';

createRoot(document.getElementById('root')!).render(location.hash === '#coordination' ? <Coordination /> : <Observatory />);
