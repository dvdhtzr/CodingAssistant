import React from 'react';
import { createRoot } from 'react-dom/client';
import App from './components/App';
import './styles/styles.css';
import './styles/workbench.css';
import './styles/journey.css';
import './styles/mission-control.css';
import './styles/agent-presence.css';
import './styles/conversation-workroom.css';
import './styles/owner-decision-inbox.css';
import './styles/source-explorer.css';
import './styles/code-atlas.css';
import './styles/team-workroom.css';
import './styles/verification-timeline.css';
import './styles/design-system.css';
import './styles/engineering-studio.css';

// Theme foundation: dark-first, with an opt-in light palette honored once a
// stored preference exists. A visible toggle ships after screens are migrated.
try {
  const stored = localStorage.getItem('ca-theme');
  document.documentElement.dataset.theme = stored === 'light' ? 'light' : 'dark';
} catch {
  document.documentElement.dataset.theme = 'dark';
}

const target = document.getElementById('root');
if (!target) throw new Error('Missing CodingAssistant mount');
createRoot(target).render(<React.StrictMode><App /></React.StrictMode>);
