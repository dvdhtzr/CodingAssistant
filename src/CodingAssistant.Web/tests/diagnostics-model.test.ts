import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  diagnosticReport,
  stationEngaged,
  stationReading,
  stationsReadable,
  streamMatches,
  type DiagnosticInput,
  type JourneyFacts,
  type RoleEvidence,
} from '../src/product/diagnosticsModel.ts';
import { appendActivity, blankFeed } from '../src/product/model.ts';
import type { Activity } from '../src/product/model.ts';

const quiet: RoleEvidence = { activeLeases: 0, recordedLeases: 0, assignments: [] };
const facts = (over: Partial<JourneyFacts> = {}): JourneyFacts => ({
  stage: 'implementation',
  status: 'running',
  role: 'Software Engineer',
  ...over,
});

test('an unreadable readback is reported as unavailable, never as a quiet role', () => {
  assert.deepEqual(stationReading('SoftwareEngineer', quiet, facts(), false), {
    state: 'UNAVAILABLE',
    detail: 'Readback unavailable',
  });
  assert.equal(
    stationReading('SoftwareEngineer', quiet, facts({ status: 'uncertain' }), true).state,
    'UNAVAILABLE',
  );
  assert.equal(stationsReadable('Live', true), true);
  for (const status of ['Stale', 'Connecting', 'Catching up'])
    assert.equal(stationsReadable(status, true), false, status);
  assert.equal(stationsReadable('Live', false), false);
});

test('recorded leases and assignments drive the active and reviewing states', () => {
  assert.deepEqual(
    stationReading(
      'SoftwareEngineer',
      { activeLeases: 2, recordedLeases: 5, assignments: [] },
      facts(),
      true,
    ),
    { state: 'ACTIVE', detail: '2 active leases' },
  );
  assert.deepEqual(
    stationReading(
      'SoftwareEngineer',
      { activeLeases: 1, recordedLeases: 1, assignments: [] },
      facts(),
      true,
    ),
    { state: 'ACTIVE', detail: '1 active lease' },
  );
  // A saved run assignment is more specific than a lease count, so it wins.
  assert.deepEqual(
    stationReading(
      'SoftwareEngineer',
      { activeLeases: 1, recordedLeases: 1, assignments: ['Implement tool', 'Write the page'] },
      facts(),
      true,
    ),
    { state: 'ACTIVE', detail: 'Implement tool · Write the page' },
  );
  // The same evidence at the review stage is a review, for the reviewing roles only.
  assert.equal(
    stationReading(
      'QaEngineer',
      { activeLeases: 1, recordedLeases: 1, assignments: [] },
      facts({ stage: 'review', role: 'QA Engineer' }),
      true,
    ).state,
    'REVIEWING',
  );
  assert.equal(
    stationReading(
      'SolutionArchitect',
      { activeLeases: 1, recordedLeases: 1, assignments: [] },
      facts({ stage: 'review' }),
      true,
    ).state,
    'ACTIVE',
  );
});

test('the journey names one role at a time, and only that role is blocked or starting', () => {
  const blocked = facts({ status: 'blocked', role: 'Software Engineer' });
  assert.equal(stationReading('SoftwareEngineer', quiet, blocked, true).state, 'BLOCKED');
  // A blocked engineer does not make the architect blocked.
  assert.equal(stationReading('SolutionArchitect', quiet, blocked, true).state, 'NOT STARTED');
  assert.equal(
    stationReading('SoftwareEngineer', quiet, facts({ status: 'queued' }), true).state,
    'WAITING',
  );
  assert.equal(
    stationReading(
      'SoftwareEngineer',
      quiet,
      facts({ status: 'running', role: 'Engineering team' }),
      true,
    ).state,
    'NOT STARTED',
  );
});

test('a role is complete only once the stage has passed it and it has recorded work', () => {
  const later = facts({ stage: 'review', role: 'QA Engineer' });
  assert.deepEqual(
    stationReading(
      'SolutionArchitect',
      { activeLeases: 0, recordedLeases: 3, assignments: [] },
      later,
      true,
    ),
    { state: 'COMPLETE', detail: 'Finished its part' },
  );
  // No recorded work means the role never ran, whatever the stage says.
  assert.equal(stationReading('SolutionArchitect', quiet, later, true).state, 'NOT STARTED');
  const done = facts({ status: 'source-only-complete', role: 'Engineering team' });
  assert.equal(
    stationReading(
      'LeadSoftwareEngineer',
      { activeLeases: 0, recordedLeases: 1, assignments: [] },
      done,
      true,
    ).state,
    'COMPLETE',
  );
  assert.equal(stationReading('LeadSoftwareEngineer', quiet, done, true).state, 'NOT STARTED');
});

test('the Product Owner coordinates throughout and waits on the owner', () => {
  // Its own stages are the first two, but a later stage never retires the hub.
  assert.equal(
    stationReading(
      'ProductOwner',
      { activeLeases: 0, recordedLeases: 4, assignments: [] },
      facts({ stage: 'delivery', role: 'Engineering team' }),
      true,
    ).state,
    'WAITING',
  );
  assert.deepEqual(
    stationReading(
      'ProductOwner',
      { activeLeases: 0, recordedLeases: 2, assignments: [] },
      facts({ status: 'owner-action', role: 'Product Owner' }),
      true,
    ),
    { state: 'WAITING', detail: 'Waiting for your decision' },
  );
});

test('a connection is engaged only for real work', () => {
  for (const state of ['ACTIVE', 'REVIEWING', 'BLOCKED'] as const)
    assert.equal(stationEngaged({ state, detail: '' }), true, state);
  for (const state of ['WAITING', 'COMPLETE', 'NOT STARTED', 'UNAVAILABLE'] as const)
    assert.equal(stationEngaged({ state, detail: '' }), false, state);
});

const event = (over: Partial<Activity> = {}): Activity => ({
  sequence: 1,
  actor: 'Host',
  kind: 'JobProgress',
  category: 'Engineering',
  label: 'Task started',
  origin: 'HostObservation',
  createdUtc: '2026-12-23T10:00:00.000Z',
  ...over,
});

test('the stream filters on the authoritative categories and keeps System under All', () => {
  assert.equal(streamMatches(event({ category: 'Engineering' }), 'Engineering'), true);
  assert.equal(streamMatches(event({ category: 'Engineering' }), 'Team'), false);
  assert.equal(streamMatches(event({ category: 'System' }), 'All'), true);
  assert.equal(streamMatches(event({ category: 'System' }), 'Diagnostics'), false);
});

const input = (over: Partial<DiagnosticInput> = {}): DiagnosticInput => ({
  capturedUtc: '2026-12-23T10:05:00.000Z',
  route: 'engineering',
  projectId: 'a'.repeat(32),
  projectTitle: 'A saved project',
  runId: 'b'.repeat(32),
  runState: 'Running',
  runPhase: 'Generating source',
  runModel: 'qwen2.5-coder:14b',
  planSha256: 'c'.repeat(64),
  specificationSha256: 'd'.repeat(64),
  architectureSha256: 'e'.repeat(64),
  stage: 'Writing the code (implementation)',
  status: 'Work in progress (running)',
  activeRole: 'Software Engineer',
  hostLocalOnly: true,
  hostExecutionEnabled: false,
  connection: 'Live',
  checkedUtc: '2026-12-23T10:04:55.000Z',
  omitted: 12,
  frozen: false,
  paused: false,
  filter: 'All',
  selection: 'Event · #7',
  selectionFacts: [],
  roles: [
    {
      role: 'Software Engineer',
      state: 'ACTIVE',
      detail: 'Implement tool',
      model: 'qwen2.5-coder:14b',
    },
  ],
  events: [event({ sequence: 7, toActor: 'TechnicalLead' })],
  ...over,
});

test('the diagnostic report carries identifiers, states and evidence hashes', () => {
  const report = diagnosticReport(input());
  for (const expected of [
    'a'.repeat(32),
    'b'.repeat(32),
    'c'.repeat(64),
    'engineering',
    'Running · Generating source'.split(' · ')[0],
    'qwen2.5-coder:14b',
    'Software Engineer [ACTIVE] Implement tool',
    '#7 2026-12-23T10:00:00.000Z Host · Engineering · HostObservation · JobProgress · Task started → TechnicalLead',
    '12 earlier retained on the Host',
    'Execution enabled: false',
  ])
    assert.ok(report.includes(expected), 'missing: ' + expected);
  assert.ok(diagnosticReport(input({ events: [] })).includes('No events shown.'));
  // An absent value is marked, never guessed.
  assert.ok(diagnosticReport(input({ runId: null })).includes('Run id: —'));
});

test('no raw prompt, response or payload can reach the report, because none is retained', () => {
  const page = {
    events: [
      {
        sequence: 1,
        actor: 'SoftwareEngineer',
        kind: 'SourceGenerated',
        category: 'Engineering',
        label: 'Source saved',
        origin: 'HostObservation',
        createdUtc: '2026-12-23T10:00:00.000Z',
        toActor: 'ProductOwner',
        referenceType: 'run',
        referenceId: 'f'.repeat(32),
        // Fields a Host response may carry that must never be retained.
        payload: 'SECRET-PAYLOAD',
        prompt: 'SECRET-PROMPT',
        response: 'SECRET-RESPONSE',
        ownerToken: 'SECRET-TOKEN',
        sourceText: 'SECRET-SOURCE',
      },
    ],
    nextAfter: 1,
  };
  const { feed } = appendActivity(blankFeed(), page);
  assert.deepEqual(Object.keys(feed.events[0]).sort(), [
    'actor',
    'category',
    'createdUtc',
    'kind',
    'label',
    'origin',
    'referenceId',
    'referenceType',
    'sequence',
    'toActor',
  ]);
  const report = diagnosticReport(input({ events: feed.events }));
  for (const secret of [
    'SECRET-PAYLOAD',
    'SECRET-PROMPT',
    'SECRET-RESPONSE',
    'SECRET-TOKEN',
    'SECRET-SOURCE',
  ])
    assert.ok(!report.includes(secret), 'leaked: ' + secret);
});

test('the selected object contributes the rows the inspector is showing, and only those', () => {
  const facts = [
    { label: 'Page', value: 'Quality & Delivery' },
    { label: 'Object', value: 'src/Splitter/Bill.cs' },
    { label: 'Kind', value: 'review' },
    { label: 'State', value: 'ACTIVE' },
    { label: 'Review id', value: 'f'.repeat(32) },
    { label: 'Source sha256', value: '9'.repeat(64) },
  ];
  const report = diagnosticReport(input({ selectionFacts: facts }));
  assert.ok(report.includes('--- SELECTED OBJECT ---'));
  for (const fact of facts)
    assert.ok(report.includes(fact.label + ': ' + fact.value), 'missing: ' + fact.label);
  // The section is the object's own, so it stays out of the roles and events below it.
  const section = report.split('--- SELECTED OBJECT ---')[1].split('--- HOST ---')[0];
  assert.equal(section.trim().split('\n').length, facts.length);
  // With nothing selected there is no empty heading to read past.
  assert.ok(!diagnosticReport(input()).includes('SELECTED OBJECT'));
});

test('a selected object cannot carry prose into the report, only what the page derived', () => {
  // The canary is what a model or a source file would contribute. page-flows.test.ts holds
  // the same line at the canvas; this holds it at the clipboard, where the text leaves the
  // application.
  const report = diagnosticReport(
    input({
      selectionFacts: [
        { label: 'Object', value: 'src/Splitter/Bill.cs' },
        { label: 'Task state', value: 'Completed' },
      ],
    }),
  );
  assert.doesNotMatch(report, /CANARY-MODEL-PROSE/);
  assert.ok(report.includes('Object: src/Splitter/Bill.cs'));
});
