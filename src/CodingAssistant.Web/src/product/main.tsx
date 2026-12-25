import { createRoot } from 'react-dom/client';
import { ProductApp } from './ProductApp';
import './product.css';
// Scoped to .obs-pane, so the Observatory panes carry their own rules into the shell
// without page-level resets. standalone.css stays with the standalone entry.
import '../observatory/observatory.css';
import '../coordination/coordination.css';

createRoot(document.getElementById('root')!).render(<ProductApp />);
