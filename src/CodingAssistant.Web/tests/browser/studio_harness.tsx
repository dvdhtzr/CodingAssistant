import React from 'react';
import { createRoot } from 'react-dom/client';
import { EngineeringStudio } from '../../src/components/EngineeringStudio';
import '../../src/styles/styles.css';
import '../../src/styles/workbench.css';
import '../../src/styles/journey.css';
import '../../src/styles/mission-control.css';
import '../../src/styles/agent-presence.css';
import '../../src/styles/conversation-workroom.css';
import '../../src/styles/owner-decision-inbox.css';
import '../../src/styles/source-explorer.css';
import '../../src/styles/code-atlas.css';
import '../../src/styles/team-workroom.css';
import '../../src/styles/verification-timeline.css';
import '../../src/styles/design-system.css';
import '../../src/styles/engineering-studio.css';

const task = { id: 'a'.repeat(32), title: 'Historic',
  objective: 'A small local history website', status: 'Active',
  currentVersion: 1, createdUtc: '2026-11-23T12:00:00Z' };
createRoot(document.getElementById('root')!).render(
  <EngineeringStudio task={task} token={'f'.repeat(64)}
    onTeam={() => { document.body.dataset.teamNavigation = 'requested'; }}/>
);
