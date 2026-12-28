import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import {
  appendActivity,
  blankFeed,
  defaultTitle,
  isKnowledgeActivity,
  primaryDestinations,
  projectList,
  projectView,
  readNavigation,
  navigationHash,
  resourceDestinations,
  safeInteger,
} from '../src/product/model.ts';
const id = 'a'.repeat(32);
const record = {
  id,
  title: 'Fixture',
  objective: 'A project',
  createdUtc: '2026-12-12T00:00:00Z',
  revision: '1',
  languageTarget: {
    language: 4,
    languageVersion: '5.9',
    runtimeFamily: 'Node',
    stability: 0,
  },
  languageTargetDigest: 'b'.repeat(64),
  frameworkTarget: { framework: 0, frameworkVersion: '19.3.1' },
  frameworkTargetDigest: 'c'.repeat(64),
};
test('project identity and integer normalization reject unsafe or cross-project wire values', () => {
  const parsed = projectView(record, id);
  assert.equal(parsed.revision, 1);
  assert.deepEqual(parsed.languageTarget, record.languageTarget);
  assert.equal(parsed.languageTargetDigest, record.languageTargetDigest);
  assert.deepEqual(parsed.frameworkTarget, record.frameworkTarget);
  assert.equal(parsed.frameworkTargetDigest, record.frameworkTargetDigest);
  assert.throws(() => projectView(record, 'b'.repeat(32)));
  assert.throws(() => projectList([record, record]));
  for (const value of ['1e3', '-1', '9007199254740992', NaN, Infinity, 1.5, {}, null])
    assert.throws(() => safeInteger(value));
});
test('navigation accepts only exact project IDs and known destinations', () => {
  assert.deepEqual(readNavigation('#project=' + id + '&view=activity'), {
    projectId: id,
    destination: 'activity',
  });
  assert.deepEqual(readNavigation('#project=../secret&view=activity'), {
    projectId: '',
    destination: 'home',
  });
  assert.equal(readNavigation('#project=' + id + '&view=unknown').destination, 'home');
  assert.equal(
    navigationHash({ projectId: id, destination: 'home' }),
    '#project=' + id + '&view=home',
  );
  assert.deepEqual(readNavigation('#project=' + id + '&view=collaborate'), {
    projectId: id,
    destination: 'collaborate',
  });
  assert.deepEqual(readNavigation('#project=' + id + '&view=team'), {
    projectId: id,
    destination: 'team',
  });
  assert.equal(
    navigationHash({ projectId: id, destination: 'team' }),
    '#project=' + id + '&view=team',
  );
  assert.equal(defaultTitle('  A   test\nproject  '), 'A test project');
});
test('workspace navigation keeps primary page ownership separate from resources', () => {
  assert.deepEqual(
    primaryDestinations.map((destination) => destination.label),
    ['Overview', 'Product Owner', 'Team', 'Engineering', 'Quality & Delivery', 'History'],
  );
  assert.deepEqual(
    resourceDestinations.map((destination) => destination.id),
    ['floor', 'knowledge', 'mcp'],
  );
  assert.equal(
    resourceDestinations.some((resource) =>
      primaryDestinations.some((primary) => primary.id === resource.id),
    ),
    false,
  );
});
test('mission control shell exposes a keyboard skip target and named evidence region', () => {
  const source = readFileSync(new URL('../src/product/ProductApp.tsx', import.meta.url), 'utf8');
  assert.match(source, /className="skip-link" href="#mission-content"/);
  // The three regions live in one shared shell, so every route renders the same layout.
  const shell = readFileSync(
    new URL('../src/product/WorkstationShell.tsx', import.meta.url),
    'utf8',
  );
  assert.match(shell, /id="mission-content" className="main-workspace"/);
  assert.match(shell, /aria-label="Projects and navigation"/);
  assert.match(shell, /className="dx-region"/);
  // One inspector landmark, owned by the shell: a route contributes detail into it and
  // never raises a second one of its own.
  assert.match(shell, /aria-label="Contextual inspector"/);
  const floor = readFileSync(new URL('../src/product/FloorWorkspace.tsx', import.meta.url), 'utf8');
  assert.doesNotMatch(floor, /aria-label="Contextual inspector"/);
  const dx = readFileSync(new URL('../src/product/DiagnosticConsole.tsx', import.meta.url), 'utf8');
  assert.match(dx, /aria-label="Diagnostic console"/);
});
test('project shell owns the guarded reset workflow control', () => {
  const source = readFileSync(new URL('../src/product/ProjectForms.tsx', import.meta.url), 'utf8');
  assert.match(source, /Reset workflow/);
  assert.match(source, /const expected = 'RESET ' \+ scope\.toUpperCase\(\)/);
  assert.match(source, /active jobs\s+are refused/);
});
test('activity uses ordered durable cursor, bounds retention, discards raw payload', () => {
  const event = {
    sequence: 2,
    actor: 'Host',
    kind: 'TaskCompleted',
    category: 'Engineering',
    label: 'Saved',
    origin: 'HostObservation',
    referenceType: 'error-code',
    referenceId: 'DOCUMENTATION_SELECTION_EMPTY',
    createdUtc: '2026-12-12T00:00:00Z',
    payload: { secret: 'do not retain' },
    toActor: 'SoftwareEngineer',
    referenceType: 'EngineeringRun',
    referenceId: id,
  };
  const first = appendActivity(blankFeed(), { events: [event], nextAfter: '2' }, 1).feed;
  assert.equal(first.cursor, 2);
  assert.equal('payload' in first.events[0], false);
  assert.equal(first.events[0].toActor, 'SoftwareEngineer');
  assert.equal(first.events[0].referenceId, id);
  assert.equal(
    appendActivity(blankFeed(), {
      events: [{ ...event, referenceId: 'x'.repeat(201) }],
      nextAfter: 2,
    }).feed.events[0].referenceId,
    null,
  );
  const next = appendActivity(first, { events: [{ ...event, sequence: 5 }], nextAfter: 5 }, 1).feed;
  assert.equal(next.omitted, 1);
  assert.equal(next.events[0].sequence, 5);
  assert.throws(() => appendActivity(next, { events: [event], nextAfter: 2 }));
  assert.throws(() => appendActivity(next, { events: [], nextAfter: 6 }));
});

test('knowledge activity retains only bounded retrieval metadata', () => {
  const event = {
    sequence: 1,
    actor: 'Host',
    kind: 'DocumentationSelectionRecorded',
    category: 'System',
    label: 'Selection',
    origin: 'HostObservation',
    createdUtc: '2026-12-27T17:00:00.000Z',
    referenceType: 'error-code',
    referenceId: 'DOCUMENTATION_SELECTION_EMPTY',
    payload: {
      language: 'JavaScript',
      version: 'ES2022',
      framework: 'React',
      frameworkVersion: '19.3.1',
      authority: 'NormativeReference',
      provenance: 'ApprovedDocumentation',
      cacheStatus: 'Fetched',
      snapshotCount: 1,
      snapshotSha256: 'a'.repeat(64),
      chosen: [{ sourceId: 'safe' }],
      skipped: [],
      secret: 'RAW-SOURCE-TEXT',
    },
  };
  const { feed } = appendActivity(blankFeed(), { events: [event], nextAfter: 1 });
  assert.deepEqual(feed.events[0].knowledge, {
    language: 'JavaScript',
    version: 'ES2022',
    framework: 'React',
    frameworkVersion: '19.3.1',
    authority: 'NormativeReference',
    provenance: 'ApprovedDocumentation',
    cacheStatus: 'Fetched',
    snapshotCount: 1,
    snapshotSha256: 'a'.repeat(64),
    chosenCount: 1,
    skippedCount: 0,
    proceededWithoutKnowledge: false,
    failureReason: 'DOCUMENTATION_SELECTION_EMPTY',
  });
  assert.equal(JSON.stringify(feed.events[0]).includes('RAW-SOURCE-TEXT'), false);
});

test('documentation activity is included with knowledge diagnostics', () => {
  assert.equal(isKnowledgeActivity('KnowledgeRetrievalRefused'), true);
  assert.equal(isKnowledgeActivity('DocumentationSelectionRecorded'), true);
  assert.equal(isKnowledgeActivity('TaskStarted'), false);
});
