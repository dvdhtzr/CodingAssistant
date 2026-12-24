// The page canvases are projections of saved state. These tests hold them to that: no
// node without a record behind it, no edge between two spokes, and a quiet readback that
// says so instead of drawing something.
import test from 'node:test';
import assert from 'node:assert/strict';
import {
  engineeringFlow,
  historyFlow,
  qualityFlow,
  recordState,
  teamFlow,
} from '../src/product/pageFlows.ts';
import { flowConsistent, prune, type Flow } from '../src/product/flowModel.ts';
import type { Message, Run } from '../src/product/engineeringModel.ts';
import type { Review } from '../src/product/qualityModel.ts';
import type { Cycle } from '../src/product/repairReadback.ts';
import type { Activity } from '../src/product/model.ts';

const hash = (c: string) => c.repeat(64);
const ids = (flow: Flow) => flow.columns.flatMap((c) => c.nodes.map((n) => n.id));
const node = (flow: Flow, id: string) => {
  const found = flow.columns.flatMap((c) => c.nodes).find((n) => n.id === id);
  assert.ok(found, 'no node ' + id);
  return found;
};

const run = (over: Partial<Run['run']> = {}, tasks: Partial<Run['tasks'][number]>[] = []): Run =>
  ({
    run: {
      id: '2'.repeat(32),
      projectId: 'a'.repeat(32),
      state: 'Generated',
      phase: 'SourceOnlyGenerated',
      model: 'fixture:7b',
      errorCode: null,
      planSha256: hash('a'),
      specificationSha256: hash('b'),
      architectureSha256: hash('c'),
      planRevision: 1,
      specificationVersion: 1,
      createdUtc: '2026-12-24T10:00:00Z',
      updatedUtc: '2026-12-24T10:30:00Z',
      ...over,
    },
    tasks: tasks.map((t, i) => ({
      id: String(i + 1).repeat(32),
      ordinal: i,
      title: 'Task ' + (i + 1),
      state: 'Completed',
      summary: null,
      startedUtc: null,
      completedUtc: null,
      ...t,
    })),
    files: [],
    events: [],
  }) as unknown as Run;

test('an unreadable or empty engineering readback draws nothing and says why', () => {
  for (const flow of [engineeringFlow(null, false), engineeringFlow(run(), false)]) {
    assert.deepEqual(flow.columns, []);
    assert.match(flow.empty ?? '', /Readback unavailable/);
  }
  const none = engineeringFlow(null, true);
  assert.deepEqual(none.columns, []);
  assert.match(none.empty ?? '', /No engineering run is saved/);
});

test('engineering draws the run, its tasks in recorded order, and the return to the owner', () => {
  const saved = run({}, [{ state: 'Completed' }, { state: 'Running' }, { state: 'Pending' }]);
  const flow = engineeringFlow(saved, true);
  assert.ok(flowConsistent(flow), 'an edge names a node that is not drawn');
  assert.equal(node(flow, 'task:' + '1'.repeat(32)).state, 'COMPLETE');
  assert.equal(node(flow, 'task:' + '2'.repeat(32)).state, 'ACTIVE');
  assert.equal(node(flow, 'task:' + '3'.repeat(32)).state, 'NOT STARTED');
  // The chain between tasks is the run's own ordinal order, and says so.
  const chain = flow.edges.filter((e) => e.label === 'recorded order');
  assert.equal(chain.length, 2, 'one edge between each neighbouring pair');
  // Work returns to the Product Owner, drawn as a return edge.
  const back = flow.edges.filter((e) => e.back);
  assert.equal(back.length, 1);
  assert.equal(back[0].to, 'return:owner');
});

test('engineering joins a file to the task the host recorded as writing it, and no other', () => {
  const saved = run({}, [{ state: 'Completed' }, { state: 'Completed' }]);
  saved.files = [
    {
      path: 'src/app.ts',
      purpose: 'Entry point',
      sha256: hash('d'),
      lastWorkItemId: '2'.repeat(32),
      content: '',
      updatedUtc: '2026-12-24T10:20:00Z',
    },
    // A file whose work item is not among the saved tasks joins to nothing.
    {
      path: 'src/orphan.ts',
      purpose: 'Unknown',
      sha256: hash('e'),
      lastWorkItemId: '9'.repeat(32),
      content: '',
      updatedUtc: '2026-12-24T10:21:00Z',
    },
  ] as Run['files'];
  const flow = engineeringFlow(saved, true);
  const joins = flow.edges.filter((e) => e.to.startsWith('file:'));
  assert.deepEqual(
    joins.map((e) => e.from + '→' + e.to),
    ['task:' + '2'.repeat(32) + '→file:src/app.ts'],
  );
  assert.ok(ids(flow).includes('file:src/orphan.ts'), 'the orphan file is still shown');
});

const review = (over: Partial<Review> = {}): Review =>
  ({
    id: '3'.repeat(32),
    runId: '2'.repeat(32),
    projectId: 'a'.repeat(32),
    planSha256: hash('a'),
    sourceSha256: hash('f'),
    lineageSha256: hash('g'),
    bindingSha256: hash('h'),
    model: 'fixture:7b',
    modelDigest: 'sha256:abc',
    state: 'Reviewed',
    disposition: 'Escalated',
    errorCode: null,
    current: true,
    reports: [],
    criteria: [],
    ...over,
  }) as unknown as Review;

const withFindings = (severities: string[]) =>
  review({
    reports: [
      {
        path: 'src/app.ts',
        sourceSha256: hash('f'),
        leaseId: '4'.repeat(32),
        responseSha256: hash('i'),
        summary: 'Reviewed',
        notes: [],
        findings: severities.map((severity) => ({
          severity,
          description: 'A finding',
          evidence: 'Evidence',
          recommendation: 'Fix it',
          verification: null,
        })),
      },
    ],
  } as Partial<Review>);

test('quality counts findings by the severity the review recorded, and never scores them', () => {
  const flow = qualityFlow({ lead: withFindings(['High', 'High', 'Low']), qa: null }, [], true);
  assert.ok(flowConsistent(flow));
  const findings = node(flow, 'findings:lead');
  assert.equal(findings.detail, '3 recorded');
  assert.match(findings.meta ?? '', /High 2/);
  assert.match(findings.meta ?? '', /Low 1/);
  // Findings return to the owner, who classifies them. Nothing else acts on them.
  const back = flow.edges.filter((e) => e.back);
  assert.equal(back.length, 1);
  assert.equal(back[0].to, 'return:owner');
  assert.match(node(flow, 'return:owner').detail ?? '', /Classifies each finding/);
});

test('quality draws a repair cycle only where one is saved', () => {
  const none = qualityFlow({ lead: withFindings(['High']), qa: null }, [], true);
  assert.ok(!ids(none).some((id) => id.startsWith('cycle:')), 'a repair was drawn with none saved');

  const cycle = {
    id: '5'.repeat(32),
    runId: '2'.repeat(32),
    jobState: 'Running',
    runStatus: 'InProgress',
    paths: ['src/app.ts'],
    model: 'fixture:7b',
  } as unknown as Cycle;
  const flow = qualityFlow({ lead: withFindings(['High']), qa: null }, [cycle], true);
  assert.equal(node(flow, 'cycle:' + '5'.repeat(32)).state, 'ACTIVE');
  assert.ok(flowConsistent(flow));
});

test('quality with nothing saved says so rather than drawing an empty frame', () => {
  const flow = qualityFlow({ lead: null, qa: null }, [], true);
  assert.deepEqual(flow.columns, []);
  assert.match(flow.empty ?? '', /No review is saved/);
});

const message = (over: Partial<Message>): Message =>
  ({
    sequence: 1,
    runId: '2'.repeat(32),
    workItemId: '1'.repeat(32),
    kind: 'TaskAssignment',
    fromAgent: 'ProductOwner',
    toAgent: 'SoftwareEngineer',
    createdUtc: '2026-12-24T10:05:00Z',
    planSha256: hash('a'),
    sourceSha256: hash('f'),
    summary: null,
    leaseId: null,
    messageId: null,
    assignmentSequence: null,
    sessionId: null,
    ...over,
  }) as Message;

test('every team edge has the hub at one end, so no role can hand work to another', () => {
  const saved = run({ state: 'Running' }, [{ state: 'Running' }, { state: 'Completed' }]);
  const flow = teamFlow(
    saved,
    [
      message({ sequence: 1, workItemId: '1'.repeat(32), toAgent: 'SoftwareEngineer' }),
      message({ sequence: 2, workItemId: '2'.repeat(32), toAgent: 'QaEngineer' }),
    ],
    () => 'fixture:7b',
    true,
  );
  assert.ok(flowConsistent(flow));
  // Each edge runs hub → assignment, assignment → role, or role → hub. A role is never
  // at both ends of an edge, so the shape cannot express spoke-to-spoke work.
  for (const edge of flow.edges) {
    const pair = [edge.from, edge.to];
    const roles = pair.filter((id) => id.startsWith('role:'));
    assert.ok(roles.length <= 1, 'an edge joined two roles: ' + pair.join(' → '));
    if (roles.length === 1)
      assert.ok(
        pair.includes('hub') || pair.some((id) => id.startsWith('assignment:')),
        'a role is joined to something that is not the hub or its assignment',
      );
  }
  assert.equal(node(flow, 'role:SoftwareEngineer').state, 'ACTIVE');
  assert.equal(node(flow, 'role:QaEngineer').state, 'COMPLETE');
});

test('team shows only the newest assignment for each work item', () => {
  const saved = run({ state: 'Running' }, [{ state: 'Running' }]);
  const flow = teamFlow(
    saved,
    [
      message({ sequence: 1, toAgent: 'SoftwareEngineer' }),
      message({ sequence: 4, toAgent: 'LeadSoftwareEngineer' }),
    ],
    () => 'fixture:7b',
    true,
  );
  const assignments = ids(flow).filter((id) => id.startsWith('assignment:'));
  assert.equal(assignments.length, 1, 'one assignment per work item');
  assert.equal(node(flow, assignments[0]).meta, '#4', 'the newest assignment is the one in force');
  assert.ok(!ids(flow).includes('role:SoftwareEngineer'), 'a superseded role was still drawn');
});

test('team with no recorded assignment draws nothing', () => {
  assert.match(teamFlow(run(), [], () => '', true).empty ?? '', /No coordination round/);
  assert.match(teamFlow(null, [], () => '', true).empty ?? '', /No coordination round/);
});

const activity = (over: Partial<Activity>): Activity =>
  ({
    sequence: 1,
    actor: 'ProductOwner',
    kind: 'SpecificationApproved',
    category: 'Team',
    label: 'Requirements approved',
    origin: 'OwnerAction',
    createdUtc: '2026-12-24T20:14:02Z',
    toActor: null,
    referenceType: null,
    referenceId: null,
    ...over,
  }) as Activity;

test('history groups saved events and joins only a handoff the event recorded', () => {
  const flow = historyFlow(
    [
      activity({ sequence: 1, actor: 'ProductOwner', toActor: 'SolutionArchitect' }),
      activity({
        sequence: 2,
        actor: 'SolutionArchitect',
        label: 'Lease acquired',
        category: 'Engineering',
      }),
      activity({
        sequence: 3,
        actor: 'Host',
        origin: 'HostObservation',
        label: 'Readback retried',
        category: 'Diagnostics',
      }),
    ],
    true,
  );
  assert.ok(flowConsistent(flow));
  assert.equal(node(flow, 'event:3').state, 'BLOCKED', 'a diagnostics event is marked');
  const handoffs = flow.edges.filter((e) => e.label === 'recorded handoff');
  assert.equal(handoffs.length, 1);
  assert.deepEqual([handoffs[0].from, handoffs[0].to], ['event:1', 'event:2']);

  // An event naming a recipient with no event of its own in view draws no edge.
  const dangling = historyFlow(
    [activity({ sequence: 1, actor: 'ProductOwner', toActor: 'QaEngineer' })],
    true,
  );
  assert.deepEqual(dangling.edges, []);
});

test('history reports an unreadable or empty feed instead of drawing one', () => {
  assert.match(historyFlow([], true).empty ?? '', /No saved events/);
  assert.match(historyFlow([activity({})], false).empty ?? '', /Readback unavailable/);
});

test('a state the host has not used before is unavailable, never guessed', () => {
  assert.equal(recordState('Completed'), 'COMPLETE');
  assert.equal(recordState('Running'), 'ACTIVE');
  assert.equal(recordState('Interrupted'), 'BLOCKED');
  assert.equal(recordState('SomethingNew'), 'UNAVAILABLE');
  assert.equal(recordState(''), 'UNAVAILABLE');
});

test('pruning drops an edge whose ends are not both drawn, rather than inventing one', () => {
  const flow: Flow = {
    columns: [
      { id: 'c', title: 'C', nodes: [{ id: 'a', title: 'A', kind: 'role', state: 'ACTIVE' }] },
    ],
    edges: [
      { from: 'a', to: 'missing' },
      { from: 'missing', to: 'a' },
    ],
    empty: null,
  };
  assert.equal(flowConsistent(flow), false);
  assert.deepEqual(prune(flow).edges, []);
});

// What a model wrote must never ride into the inspector on a selected node. These put a
// canary in every place the host stores prose and assert the whole flow is free of it.
const canary = 'CANARY-MODEL-PROSE';

test('no finding wording reaches a node, only counts and severities', () => {
  const reviewed = review({
    reports: [
      {
        path: 'src/app.ts',
        sourceSha256: hash('f'),
        leaseId: '4'.repeat(32),
        responseSha256: hash('i'),
        summary: canary,
        notes: [canary],
        findings: [
          {
            severity: 'High',
            description: canary,
            evidence: canary,
            recommendation: canary,
            verification: canary,
          },
        ],
      },
    ],
  } as Partial<Review>);
  const flow = qualityFlow({ lead: reviewed, qa: null }, [], true);
  assert.equal(JSON.stringify(flow).includes(canary), false, 'review prose reached the canvas');
  // The count is still reported, so the owner knows there is something to read.
  const facts = node(flow, 'findings:lead').facts ?? [];
  assert.deepEqual(
    facts.filter((f) => f.label === 'Findings recorded' || f.label === 'High'),
    [
      { label: 'Findings recorded', value: '1' },
      { label: 'High', value: '1' },
    ],
  );
});

test('no saved source text reaches a node, only its path, hash and size', () => {
  const saved = run({}, [{ state: 'Completed' }]);
  saved.files = [
    {
      path: 'src/app.ts',
      purpose: 'Entry point',
      sha256: hash('d'),
      lastWorkItemId: '1'.repeat(32),
      content: canary,
      updatedUtc: '2026-12-24T10:20:00Z',
    },
  ] as Run['files'];
  const flow = engineeringFlow(saved, true);
  assert.equal(JSON.stringify(flow).includes(canary), false, 'file contents reached the canvas');
  const facts = node(flow, 'file:src/app.ts').facts ?? [];
  assert.deepEqual(
    facts.find((f) => f.label === 'Characters saved'),
    { label: 'Characters saved', value: String(canary.length) },
  );
  assert.ok(facts.some((f) => f.label === 'Source sha256' && f.value === hash('d')));
});

test('a task summary the host wrote stays off the node', () => {
  const saved = run({}, [{ state: 'Completed', summary: canary }]);
  const flow = engineeringFlow(saved, true);
  assert.equal(JSON.stringify(flow).includes(canary), false, 'a task summary reached the canvas');
});

test('every fact has a value behind it; a missing one is left out, not blanked', () => {
  const saved = run({ errorCode: null }, [{ state: 'Pending', startedUtc: null }]);
  const flow = engineeringFlow(saved, true);
  for (const column of flow.columns)
    for (const n of column.nodes)
      for (const fact of n.facts ?? []) {
        assert.notEqual(fact.value, '', n.id + ': ' + fact.label + ' is blank');
        assert.notEqual(fact.value, 'null', n.id + ': ' + fact.label + ' is a null');
        assert.notEqual(fact.value, 'undefined', n.id + ': ' + fact.label + ' is undefined');
      }
  // A run with no error code says nothing about one rather than showing an empty line.
  assert.ok(!(node(flow, 'run').facts ?? []).some((f) => f.label === 'Error code'));
  assert.ok(!(node(flow, 'task:' + '1'.repeat(32)).facts ?? []).some((f) => f.label === 'Started'));
});

test('a repair cycle reports its bindings, grant and both source hashes', () => {
  const cycle = {
    id: '5'.repeat(32),
    runId: '6'.repeat(32),
    parentRunId: '2'.repeat(32),
    proposalId: '7'.repeat(32),
    grantId: '8'.repeat(32),
    jobState: 'Completed',
    runStatus: 'Finished',
    phase: 'RepairApplied',
    model: 'fixture:7b',
    errorCode: null,
    current: true,
    paths: ['src/app.ts'],
    parentSourceSha256: hash('a'),
    sourceSha256: hash('b'),
    bindingSha256: hash('c'),
    createdUtc: '2026-12-24T11:00:00Z',
    stagedProtocol: null,
  } as unknown as Cycle;
  const flow = qualityFlow({ lead: withFindings(['High']), qa: null }, [cycle], true);
  const labels = (node(flow, 'cycle:' + '5'.repeat(32)).facts ?? []).map((f) => f.label);
  for (const expected of [
    'Cycle id',
    'Owner grant id',
    'Parent run id',
    'Parent source sha256',
    'Source sha256',
    'Binding sha256',
  ])
    assert.ok(labels.includes(expected), 'a repair cycle should report ' + expected);
});
