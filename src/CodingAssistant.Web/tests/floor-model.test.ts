import test from 'node:test';
import assert from 'node:assert/strict';
import {
  floorFilter,
  floorHandoffs,
  currentMessages,
  roleAssignments,
  recordedRoleTasks,
  captureTask,
  taskReadbackStatus,
  planForRun,
  taskReview,
  taskIssues,
  hubRole,
  spokeRoles,
  hubSpokeRoute,
} from '../src/product/floorModel.ts';
import type { Activity } from '../src/product/model.ts';
import type { Run, Message } from '../src/product/engineeringModel.ts';

const event: Activity = {
  sequence: 1,
  actor: 'Host',
  kind: 'TaskAssignment',
  category: 'Engineering',
  origin: 'HostObservation',
  label: 'Saved',
  createdUtc: '2026-12-12T12:00:00Z',
};
test('floor model exposes one Product Owner hub and five spokes', () => {
  assert.equal(hubRole, 'ProductOwner');
  assert.equal(spokeRoles.length, 5);
  assert.ok(spokeRoles.every((role) => hubSpokeRoute(hubRole, role)));
  assert.equal(hubSpokeRoute('TechnicalLead', 'QaEngineer'), false);
  assert.equal(hubSpokeRoute('QaEngineer', 'ProductOwner'), true);
});
test('terminal filters preserve all and distinguish recorded metadata', () => {
  assert.equal(floorFilter(event, 'All'), true);
  assert.equal(floorFilter(event, 'Team'), false);
  assert.equal(floorFilter(event, 'Engineering'), true);
  assert.equal(floorFilter(event, 'Diagnostics'), false);
  assert.equal(floorFilter({ ...event, category: 'Team' }, 'Team'), true);
  assert.equal(floorFilter({ ...event, category: 'Diagnostics' }, 'Diagnostics'), true);
  assert.equal(floorFilter({ ...event, category: 'System' }, 'All'), true);
  assert.equal(
    floorFilter(
      { ...event, actor: 'SoftwareEngineer', kind: 'Unknown', category: 'Unknown' },
      'Team',
    ),
    false,
  );
});
test('floor never joins different run, plan or work item; latest assignment wins', () => {
  const run = {
    run: { id: 'run', planSha256: 'plan', state: 'Running' },
    tasks: [
      { id: 'task', state: 'Running', title: 'Implement' },
      { id: 'done', state: 'Completed', title: 'Saved' },
    ],
  } as Run;
  const message = {
    sequence: 1,
    runId: 'run',
    planSha256: 'plan',
    workItemId: 'task',
    kind: 'TaskAssignment',
    fromAgent: 'TechnicalLead',
    toAgent: 'SoftwareEngineer',
  } as Message;
  const input = [
    { ...message, runId: 'old' },
    { ...message, planSha256: 'old' },
    { ...message, workItemId: 'other' },
    message,
    { ...message, sequence: 2, toAgent: 'QaEngineer' },
  ];
  assert.equal(currentMessages(run, input).length, 2);
  assert.deepEqual(roleAssignments(run, input, 'SoftwareEngineer'), []);
  assert.equal(roleAssignments(run, input, 'QaEngineer')[0]?.title, 'Implement');
  assert.deepEqual(currentMessages(null, input), []);
  const completed = { ...message, workItemId: 'done' };
  assert.deepEqual(
    recordedRoleTasks(run, [...input, completed], 'SoftwareEngineer').map((t) => t.id),
    ['done'],
  );
  assert.deepEqual(roleAssignments(run, [...input, completed], 'SoftwareEngineer'), []);
});

test('shared Observatory edge projection requires exact explicit metadata and rejects duplicate or conflicting rows', () => {
  const handoff: Activity = {
    ...event,
    actor: 'TechnicalLead',
    toActor: 'SoftwareEngineer',
    referenceType: 'EngineeringRun',
    referenceId: 'a'.repeat(32),
  };
  assert.equal(floorHandoffs([handoff])[0]?.edge.from, 'TechnicalLead');
  assert.equal(floorHandoffs([handoff])[0]?.edge.to, 'SoftwareEngineer');
  assert.equal(
    floorHandoffs([{ ...handoff, origin: 'AgentProposal' }])[0]?.edge.classification,
    'recorded-proposal',
  );
  for (const bad of [
    { ...handoff, toActor: null },
    { ...handoff, referenceId: null },
    { ...handoff, toActor: 'TechnicalLead' },
    { ...handoff, actor: 'Unknown' },
    { ...handoff, kind: 'JobSucceeded' },
    { ...handoff, origin: 'Unknown' },
  ])
    assert.equal(floorHandoffs([bad]).length, 0);
  assert.equal(floorHandoffs([handoff, { ...handoff, toActor: 'QaEngineer' }]).length, 0);
});

test('task inspection retains the selected snapshot and never adopts a different task or run', () => {
  const run = {
    run: { id: 'run', planSha256: 'plan', state: 'Generated' },
    tasks: [
      { id: 'task', state: 'Completed', title: 'Saved' },
      { id: 'other', state: 'Pending', title: 'Other' },
    ],
    files: [
      { path: 'index.html', lastWorkItemId: 'task', content: '<script>not executed</script>' },
      { path: 'other.ts', lastWorkItemId: 'other' },
    ],
    events: [],
  } as Run;
  const assignment = {
    sequence: 1,
    runId: 'run',
    planSha256: 'plan',
    workItemId: 'task',
    kind: 'TaskAssignment',
    fromAgent: 'TechnicalLead',
    toAgent: 'SoftwareEngineer',
  } as Message;
  const proposal = { ...assignment, kind: 'ReviewProposal', sequence: 2 };
  const snapshot = captureTask(
    run,
    'task',
    null,
    [{ ...assignment, runId: 'old' }, assignment],
    [{ ...proposal, workItemId: 'other' }, proposal],
  );
  assert.ok(snapshot);
  assert.equal(snapshot.assignment?.sequence, 1);
  assert.equal(snapshot.proposals.length, 1);
  assert.equal(snapshot.files.length, 1);
  assert.equal(snapshot.files[0].content, '<script>not executed</script>');
  assert.equal(snapshot.item, null);
  assert.equal(captureTask(run, 'missing', null, [], []), null);
  assert.equal(taskReadbackStatus(snapshot, run, true), 'Matches latest saved run snapshot');
  assert.equal(taskReadbackStatus(snapshot, run, false), 'Current readback unavailable');
  const changed = { ...run, files: [...run.files.map((f) => ({ ...f, content: 'changed' }))] };
  assert.match(taskReadbackStatus(snapshot, changed, true), /Historical snapshot/);
  assert.equal(snapshot.files[0].content, '<script>not executed</script>');
});

test('inspection accepts exact historical plan only and keeps missing readbacks explicit', () => {
  const run = {
    run: {
      id: 'run',
      projectId: 'project',
      planRevision: 2,
      planSha256: 'plan',
      specificationVersion: 1,
      specificationSha256: 'spec',
      architectureSha256: 'arch',
    },
    tasks: [{ id: 'task' }],
    files: [],
    events: [],
  } as Run;
  const plan = {
    projectId: 'project',
    revision: 2,
    planSha256: 'plan',
    specificationVersion: 1,
    specificationSha256: 'spec',
    architectureSha256: 'arch',
    effectiveStatus: 'Superseded',
    outline: { tasks: [{ id: 'task' }] },
  } as import('../src/product/planningModel.ts').Plan;
  const wrong = { ...plan, revision: 3 };
  const read = { plan: wrong, history: [plan] } as ReturnType<
    typeof import('../src/product/planningModel.ts').planReadView
  >;
  assert.equal(planForRun(run, read), plan);
  assert.equal(planForRun(run, { ...read, history: [plan, plan] }), null);
  const snapshot = captureTask(run, 'task', plan, null, null);
  assert.ok(snapshot);
  assert.equal(snapshot.item?.id, 'task');
  assert.equal(snapshot.planStatus, 'Superseded');
  assert.equal(snapshot.assignmentsAvailable, false);
  assert.equal(snapshot.proposalsAvailable, false);
  assert.equal(captureTask(run, 'task', wrong, [], [])?.item, null);
});
test('task review and issue joins require exact run, plan and file bytes', () => {
  const run = {
    run: { id: 'run', projectId: 'project', planSha256: 'plan' },
    tasks: [{ id: 'task' }],
    files: [{ path: 'a.ts', sha256: 'a', lastWorkItemId: 'task' }],
    events: [],
  } as Run;
  const snapshot = captureTask(run, 'task', null, [], []);
  assert.ok(snapshot);
  const review = {
    projectId: 'project',
    runId: 'run',
    planSha256: 'plan',
    reports: [
      { path: 'a.ts', sourceSha256: 'a' },
      { path: 'a.ts', sourceSha256: 'b' },
    ],
    criteria: [{ workItemId: 'task' }],
  } as import('../src/product/qualityModel.ts').Review;
  assert.equal(taskReview(snapshot, review, false)?.reports.length, 1);
  assert.equal(taskReview(snapshot, review, false)?.criteria.length, 0);
  assert.equal(taskReview(snapshot, review, true)?.criteria.length, 1);
  assert.equal(taskReview(snapshot, { ...review, runId: 'other' }, true), null);
  const page = {
    runId: 'run',
    planSha256: 'plan',
    issues: [
      { path: 'a.ts', fileSha256: 'a' },
      { path: 'a.ts', fileSha256: 'b' },
    ],
  } as import('../src/product/issueModel.ts').IssuePage;
  assert.equal(taskIssues(snapshot, page).length, 1);
  assert.equal(taskIssues(snapshot, { ...page, planSha256: 'other' }).length, 0);
});
