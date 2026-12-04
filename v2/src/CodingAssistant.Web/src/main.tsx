import { createRoot } from 'react-dom/client';
import { Observatory } from './observatory/Observatory';
import './observatory/observatory.css';

createRoot(document.getElementById('root')!).render(<Observatory />);
