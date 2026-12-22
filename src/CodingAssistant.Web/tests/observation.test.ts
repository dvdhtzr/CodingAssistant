import { test } from 'node:test';
import { workflowProjection, readWorkspaceLayout } from '../src/observatory/workflow.ts';
import { liveRounds } from '../src/observatory/liveRounds.ts';
import assert from 'node:assert/strict';
import { protectedList, protectedDetail } from '../src/observatory/protectedCaptures.ts';
import { historyPage, historyDetail } from '../src/observatory/history.ts';
import {
  invocationGroups,
  findInvocations,
  implementationPointer,
  invocationRoundLink,
} from '../src/observatory/debugger.ts';
import {
  appendPage,
  emptyFeed,
  eventRun,
  observedWorkBinding,
  observedOperation,
  operationalTrace,
  knowledgeSaveEvidence,
  roleArtifactEvidence,
  ordinaryArtifactReceipt,
  ordinaryArtifactOperation,
  lineageReceipt,
  roleContext,
  providerMetadata,
  contextManifest,
  decisionReceipt,
  leaseRun,
  roleState,
  sourceWriteReceipt,
  visibleEvents,
  type ActivityEvent,
  type Lease,
} from '../src/observatory/observation.ts';

const event = (sequence: number, fields: Partial<ActivityEvent> = {}): ActivityEvent => ({
  sequence,
  kind: 'OllamaRequestStarted',
  category: 'Engineering',
  label: 'Local Ollama request started',
  actor: 'SoftwareEngineer',
  origin: 'HostObservation',
  toActor: null,
  referenceType: 'OllamaRequest',
  referenceId: 'lease-1',
  referenceSequence: null,
  sourceSha256: null,
  model: 'local:7b',
  payload: {},
  createdUtc: '2026-12-04T12:00:00Z',
  ...fields,
});
const lease: Lease = {
  id: 'lease-1',
  role: 'SoftwareEngineer',
  referenceId: 'engineering:' + 'a'.repeat(32) + ':task',
  model: 'local:7b',
  state: 'Active',
  startedUtc: '2026-12-04T12:00:00Z',
  finishedUtc: null,
};

test('ordered cursor readback tolerates global sequence gaps, rejects duplicate/regressing pages', () => {
  const first = appendPage(emptyFeed(), { events: [event(2), event(8)], nextAfter: 8 });
  const second = appendPage(first, { events: [event(13)], nextAfter: 13 });
  assert.deepEqual(
    second.events.map((e) => e.sequence),
    [2, 8, 13],
  );
  assert.throws(() => appendPage(second, { events: [event(13)], nextAfter: 13 }));
  assert.throws(() => appendPage(second, { events: [], nextAfter: 14 }));
  assert.throws(() => appendPage(second, { events: [event(15), event(14)], nextAfter: 14 }));
});
test('bounded retained window, explicit eviction count, and immutable frozen presentation', () => {
  const first = appendPage(emptyFeed(), { events: [event(1), event(2)], nextAfter: 2 }, 2);
  const second = appendPage(first, { events: [event(4)], nextAfter: 4 }, 2);
  assert.deepEqual(
    first.events.map((e) => e.sequence),
    [1, 2],
  );
  assert.deepEqual(
    second.events.map((e) => e.sequence),
    [2, 4],
  );
  assert.equal(second.evicted, 1);
});
test('only exact recorded run links are included; unrelated actor events are not inferred', () => {
  const id = 'a'.repeat(32);
  assert.equal(leaseRun(lease), id);
  assert.equal(eventRun(event(1), new Map([[lease.id, lease]])), id);
  assert.equal(
    eventRun(event(2, { referenceType: 'EngineeringMessage', referenceId: id }), new Map()),
    id,
  );
  assert.equal(eventRun(event(3, { referenceType: 'Job', referenceId: id }), new Map()), null);
  assert.equal(eventRun(event(4), new Map()), null);
});
test('role status distinguishes transport acceptance, stale, and absence of observed activity', () => {
  assert.equal(roleState('SoftwareEngineer', [lease], false), 'Active inference');
  assert.equal(roleState('SoftwareEngineer', [lease], true), 'Stale');
  assert.equal(roleState('QaEngineer', [lease], false), 'No active lease observed');
  assert.equal(
    roleState('SoftwareEngineer', [{ ...lease, state: 'ResponseAccepted' }], false),
    'No active lease observed',
  );
});
test('filters are presentation-only and do not change cursor or original events', () => {
  const feed = appendPage(emptyFeed(), {
    events: [event(1), event(3, { actor: 'Host', category: 'System' })],
    nextAfter: 3,
  });
  assert.deepEqual(
    visibleEvents(
      feed.events,
      { role: 'SoftwareEngineer', category: '', search: 'ollama', run: '' },
      new Map(),
    ).map((e) => e.sequence),
    [1],
  );
  assert.equal(feed.cursor, 3);
  assert.equal(feed.events.length, 2);
});
test('1,000-event catch-up and 10,000-event client window retain unique ordered IDs', () => {
  let feed = emptyFeed();
  for (let batch = 0; batch < 55; batch++) {
    const events = Array.from({ length: 200 }, (_, i) => event(batch * 400 + i * 2 + 2));
    feed = appendPage(feed, { events, nextAfter: events[199].sequence });
  }
  assert.equal(feed.events.length, 10_000);
  assert.equal(feed.evicted, 1000);
  assert.equal(new Set(feed.events.map((e) => e.sequence)).size, 10_000);
  assert.equal(feed.cursor, 22_000);
});

test('operational trace displays only known metadata and rejects invalid stage or identity', () => {
  const invocation = 'a'.repeat(32);
  const trace = event(1, {
    kind: 'ObservatoryInvocationObserved',
    referenceType: 'ObservatoryInvocation',
    referenceId: invocation,
    payload: {
      schemaVersion: 1,
      stage: 'LeaseLinked',
      round: 2,
      attempt: 1,
      leaseId: 'b'.repeat(32),
      hostMessageCount: null,
      secret: 'must-not-display',
    },
  });
  assert.deepEqual(operationalTrace(trace), {
    stage: 'LeaseLinked',
    round: 2,
    attempt: 1,
    leaseId: 'b'.repeat(32),
    hostMessageCount: null,
  });
  assert.equal(
    operationalTrace({ ...trace, payload: { ...(trace.payload as object), stage: 'untrusted' } }),
    null,
  );
  assert.equal(operationalTrace({ ...trace, referenceId: 'untrusted' }), null);
  assert.equal(operationalTrace({ ...trace, actor: 'ProductOwner' }), null);
  assert.equal(
    operationalTrace({ ...trace, payload: { ...(trace.payload as object), leaseId: 'secret' } }),
    null,
  );
  assert.equal(
    operationalTrace({ ...trace, payload: { ...(trace.payload as object), attempt: '1' } }),
    null,
  );
});

test('source-write readback requires exact lease, valid hashes and non-verified status', () => {
  const leaseId = 'd'.repeat(32);
  const hash = 'a'.repeat(64);
  const receipt = {
    sequence: 7,
    runId: 'b'.repeat(32),
    workItemId: 'notes-page',
    leaseId,
    planSha256: hash,
    beforeSourceSha256: hash,
    afterSourceSha256: hash,
    changesSha256: hash,
    modelDigest: hash,
    responseSha256: hash,
    status: 'PersistedNotVerified',
  };
  assert.deepEqual(sourceWriteReceipt({ ...receipt, content: 'private-canary' }, leaseId), receipt);
  assert.equal(sourceWriteReceipt(receipt, 'c'.repeat(32)), null);
  assert.equal(sourceWriteReceipt({ ...receipt, status: 'Verified' }, leaseId), null);
  assert.equal(sourceWriteReceipt({ ...receipt, responseSha256: 'secret' }, leaseId), null);
  assert.equal(sourceWriteReceipt({ ...receipt, sequence: 0 }, leaseId), null);
});

test('provider observation accepts only bounded serialized message metadata and actual nullable counters', () => {
  const provider = {
    messages: [
      { role: 'system', characters: 12 },
      { role: 'user', characters: 0 },
    ],
    requestBytes: 123,
    outcome: 'AnswerRejected',
    httpStatus: 200,
    completion: {
      done: true,
      doneReason: 'length',
      promptEvalCount: 23,
      evalCount: 0,
      totalDuration: 9000,
      loadDuration: null,
      promptEvalDuration: 0,
      evalDuration: null,
    },
  };
  const payload = {
    schemaVersion: 1,
    stage: 'ProviderObserved',
    round: 1,
    attempt: 1,
    leaseId: 'b'.repeat(32),
    hostMessageCount: null,
    provider,
  };
  const observation = event(1, {
    kind: 'ObservatoryInvocationObserved',
    referenceType: 'ObservatoryInvocation',
    referenceId: 'a'.repeat(32),
    payload: { ...payload, provider: { ...provider, content: 'private-canary' } },
  });
  assert.deepEqual(providerMetadata(observation), provider);
  const withProvider = (p: unknown) => ({ ...observation, payload: { ...payload, provider: p } });
  assert.equal(
    providerMetadata(
      withProvider({ ...provider, completion: { ...provider.completion, doneReason: 'secret' } }),
    ),
    null,
  );
  assert.equal(
    providerMetadata(
      withProvider({ ...provider, completion: { ...provider.completion, evalCount: -1 } }),
    ),
    null,
  );
  assert.equal(
    providerMetadata(withProvider({ ...provider, messages: [{ role: 'tool', characters: 1 }] })),
    null,
  );
  assert.equal(
    providerMetadata(withProvider({ ...provider, messages: Array(37).fill(provider.messages[0]) })),
    null,
  );
  assert.equal(providerMetadata({ ...observation, payload: { ...payload, leaseId: null } }), null);
  const failed = { ...provider, outcome: 'RequestFailed', httpStatus: null, completion: null };
  assert.deepEqual(providerMetadata(withProvider(failed)), failed);
});

test('semantic context manifest preserves source selection and rejects inconsistent budgets or categories', () => {
  const hash = 'a'.repeat(64);
  const manifest = {
    planSha256: hash,
    specificationSha256: hash,
    architectureSha256: hash,
    launchPreparation: false,
    perFileLimit: 12000,
    totalBudget: 14000,
    categories: [
      'Objective',
      'ApprovedSpecification',
      'ApprovedArchitecture',
      'ApprovedPlan',
      'AssignedTask',
      'IntegrationRequirement',
      'PriorSource',
      'AtlasConsultation',
    ],
    sourceFiles: [
      {
        sha256: hash,
        originalCharacters: 13000,
        includedCharacters: 12000,
        reason: 'PerFileLimit',
      },
      { sha256: hash, originalCharacters: 3000, includedCharacters: 2000, reason: 'TotalBudget' },
      { sha256: hash, originalCharacters: 50, includedCharacters: 0, reason: 'TotalBudget' },
    ],
  };
  const payload = {
    schemaVersion: 1,
    stage: 'RoundStarted',
    round: 2,
    attempt: 1,
    leaseId: null,
    hostMessageCount: 8,
    contextManifest: manifest,
  };
  const observation = event(1, {
    kind: 'ObservatoryInvocationObserved',
    referenceType: 'ObservatoryInvocation',
    referenceId: 'b'.repeat(32),
    payload,
  });
  const withManifest = (value: unknown) => ({
    ...observation,
    payload: { ...payload, contextManifest: value },
  });
  assert.deepEqual(
    contextManifest(
      withManifest({
        ...manifest,
        secret: 'private-canary',
        sourceFiles: manifest.sourceFiles.map((f) => ({
          ...f,
          path: 'private-path',
          content: 'private-canary',
        })),
      }),
    ),
    manifest,
  );
  assert.equal(contextManifest(withManifest({ ...manifest, totalBudget: 15000 })), null);
  assert.equal(
    contextManifest(withManifest({ ...manifest, categories: [...manifest.categories, 'unknown'] })),
    null,
  );
  assert.equal(
    contextManifest(
      withManifest({
        ...manifest,
        sourceFiles: [{ ...manifest.sourceFiles[0], includedCharacters: 1 }],
      }),
    ),
    null,
  );
  assert.equal(
    contextManifest(
      withManifest({
        ...manifest,
        sourceFiles: [{ ...manifest.sourceFiles[0], reason: 'Complete' }],
      }),
    ),
    null,
  );
  assert.equal(contextManifest(withManifest({ ...manifest, planSha256: 'private-canary' })), null);
});

test('debugger groups only explicit invocation evidence, preserves chronology and avoids inferred outcomes', () => {
  const id = 'a'.repeat(32);
  const other = 'b'.repeat(32);
  const leaseId = 'c'.repeat(32);
  const run = 'd'.repeat(32);
  const step = (
    sequence: number,
    invocation: string,
    stage: string,
    round: number,
    linked: string | null = null,
  ) =>
    event(sequence, {
      kind: 'ObservatoryInvocationObserved',
      referenceType: 'ObservatoryInvocation',
      referenceId: invocation,
      payload: {
        schemaVersion: 1,
        stage,
        round,
        attempt: round ? 1 : 0,
        leaseId: linked,
        hostMessageCount: null,
      },
    });
  const events = [
    step(1, id, 'InvocationStarted', 0),
    step(3, other, 'RoundStarted', 1),
    step(5, id, 'LeaseLinked', 1, leaseId),
    event(6),
    step(8, id, 'CandidateAccepted', 3),
  ];
  const links = new Map([
    [leaseId, { ...lease, id: leaseId, referenceId: 'engineering:' + run + ':task' }],
  ]);
  const groups = invocationGroups(events, links);
  assert.deepEqual(
    groups.map((g) => g.id),
    [id, other],
  );
  assert.deepEqual(
    groups[0].steps.map((s) => s.event.sequence),
    [1, 5, 8],
  );
  assert.deepEqual(
    groups[0].rounds.map((r) => r.round),
    [0, 1, 3],
  );
  assert.equal(groups[0].workReference, 'engineering:' + run + ':task');
  assert.equal(groups[0].outcome, 'Candidate accepted · save not established');
  assert.equal(groups[1].outcome, 'Terminal outcome unknown');
  assert.equal(groups[1].workReference, null);
  assert.deepEqual(
    findInvocations(groups, leaseId).map((g) => g.id),
    [id],
  );
  assert.deepEqual(
    findInvocations(groups, 'CandidateAccepted').map((g) => g.id),
    [id],
  );
  const contradictory = invocationGroups(
    [...events, step(9, id, 'InvocationStopped', 3)],
    links,
  )[0];
  assert.equal(contradictory.outcome, 'Conflicting invocation observations');
  assert.equal(contradictory.identityConflict, true);
  assert.equal(contradictory.workReference, null);
  assert.equal(contradictory.jobId, null);
  assert.equal(invocationRoundLink(contradictory, events[2]), null);
  assert.equal(implementationPointer('private-canary'), null);
  assert.match(implementationPointer('ProviderObserved')!, /OllamaChatClient.GetResponseAsync/);
});

test('history pages enforce a stable watermark, unique invocation IDs and exact detail scope', () => {
  const id = 'a'.repeat(32);
  const row = { invocationId: id, firstSequence: 1, lastSequence: 3, observationCount: 2 };
  const page = { watermark: 10, invocations: [row], nextBefore: 3 };
  assert.deepEqual(historyPage(page, 10, null, 'a'), page);
  assert.throws(() => historyPage(page, 11, null, 'a'));
  assert.throws(() => historyPage(page, 10, 3, 'a'));
  assert.throws(() => historyPage(page, 10, null, 'b'));
  assert.throws(() => historyPage({ ...page, invocations: [row, row] }, 10, null, ''));
  const observation = event(3, {
    kind: 'ObservatoryInvocationObserved',
    referenceType: 'ObservatoryInvocation',
    referenceId: id,
    payload: {
      schemaVersion: 1,
      stage: 'CandidateAccepted',
      round: 1,
      attempt: 1,
      leaseId: null,
      hostMessageCount: null,
    },
  });
  const detail = { watermark: 10, events: [observation], nextAfter: null };
  assert.deepEqual(historyDetail(detail, id, 10, 0), detail);
  assert.throws(() => historyDetail(detail, 'b'.repeat(32), 10, 0));
  assert.throws(() => historyDetail(detail, id, 10, 3));
  assert.throws(() => historyDetail({ ...detail, nextAfter: 4 }, id, 10, 0));
});

test('durable work identity survives missing lease cache and conflicting evidence is not linked', () => {
  const id = 'a'.repeat(32);
  const run = 'b'.repeat(32);
  const job = 'c'.repeat(32);
  const leaseId = 'd'.repeat(32);
  const binding = { runId: run, jobId: job, workItemId: 'notes-page' };
  const observation = event(1, {
    kind: 'ObservatoryInvocationObserved',
    referenceType: 'ObservatoryInvocation',
    referenceId: id,
    payload: {
      schemaVersion: 1,
      stage: 'LeaseLinked',
      round: 1,
      attempt: 1,
      leaseId,
      hostMessageCount: null,
      workBinding: { ...binding, path: 'private-canary' },
    },
  });
  assert.deepEqual(observedWorkBinding(observation), binding);
  assert.equal(eventRun(observation, new Map()), run);
  const groups = invocationGroups([observation], new Map());
  assert.equal(groups[0].workReference, 'engineering:' + run + ':notes-page');
  assert.equal(groups[0].jobId, job);
  assert.deepEqual(
    findInvocations(groups, job).map((group) => group.id),
    [id],
  );
  const conflict = new Map([[leaseId, { ...lease, id: leaseId }]]);
  assert.equal(eventRun(observation, conflict), null);
  assert.equal(invocationGroups([observation], conflict)[0].workReference, null);
  const otherJob = {
    ...observation,
    sequence: 2,
    payload: {
      ...(observation.payload as object),
      workBinding: { ...binding, jobId: 'e'.repeat(32) },
    },
  };
  assert.equal(invocationGroups([observation, otherJob], new Map())[0].jobId, null);
  assert.equal(
    observedWorkBinding({
      ...observation,
      payload: {
        ...(observation.payload as object),
        workBinding: { ...binding, workItemId: '../secret' },
      },
    }),
    null,
  );
});

test('decision receipts distinguish Atlas completion, validation rejection and final stop without text', () => {
  const base = {
    phase: 'Atlas',
    outcome: 'Completed',
    code: null,
    category: null,
    tool: 'atlas.find_symbols',
    sourceRevision: 'a'.repeat(64),
    resultCount: 0,
    consultationOrdinal: 1,
    consultationLimit: 2,
    willRetry: null,
  };
  const make = (stage: string, decision: unknown) =>
    event(1, {
      kind: 'ObservatoryInvocationObserved',
      referenceType: 'ObservatoryInvocation',
      referenceId: 'b'.repeat(32),
      payload: {
        schemaVersion: 1,
        stage,
        round: 1,
        attempt: 1,
        leaseId: null,
        hostMessageCount: null,
        decision,
      },
    });
  assert.deepEqual(
    decisionReceipt(make('ConsultationAppended', { ...base, argument: 'private-canary' })),
    base,
  );
  assert.equal(
    decisionReceipt(make('ConsultationAppended', { ...base, tool: 'private-canary' })),
    null,
  );
  assert.equal(
    decisionReceipt(
      make('ConsultationAppended', { ...base, consultationOrdinal: 2, consultationLimit: 1 }),
    ),
    null,
  );
  assert.equal(decisionReceipt(make('ConsultationAppended', { ...base, resultCount: -1 })), null);
  const rejected = {
    phase: 'Validation',
    outcome: 'Rejected',
    code: 'MODEL_OUTPUT_REJECTED',
    category: 'JSON_SYNTAX',
    tool: null,
    sourceRevision: null,
    resultCount: null,
    consultationOrdinal: null,
    consultationLimit: null,
    willRetry: false,
  };
  assert.deepEqual(decisionReceipt(make('ValidationRejected', rejected)), rejected);
  for (const category of [
    'STATIC_WEB_ASSET_LINKS',
    'INCOMPLETE_SOURCE_PLACEHOLDER',
    'TASK_SOURCE_CONTRACT',
  ]) {
    const contract = { ...rejected, category, willRetry: true };
    assert.deepEqual(decisionReceipt(make('ValidationRejected', contract)), contract);
    assert.equal(
      decisionReceipt(
        make('ValidationRejected', { ...contract, category: `${category}: private-canary` }),
      ),
      null,
    );
  }
  const aborted = {
    ...rejected,
    phase: 'Transport',
    code: 'MODEL_OUTPUT_ABORTED',
    category: null,
    willRetry: null,
  };
  assert.deepEqual(decisionReceipt(make('TransportRejected', aborted)), aborted);
  assert.equal(decisionReceipt(make('CandidateAccepted', rejected)), null);
  assert.equal(
    decisionReceipt(make('ValidationRejected', { ...rejected, category: 'private-canary' })),
    null,
  );
  assert.equal(
    decisionReceipt(
      make('InvocationStopped', {
        ...rejected,
        phase: 'Invocation',
        outcome: 'Stopped',
        category: null,
        willRetry: null,
      }),
    )?.code,
    'MODEL_OUTPUT_REJECTED',
  );
});

test('protected DTOs require exact scope, consent revision, bounded metadata and explicit content identity', () => {
  const projectId = 'a'.repeat(32),
    invocationId = 'b'.repeat(32);
  const row = {
    captureId: 'c'.repeat(32),
    invocationId,
    round: 2,
    consultationOrdinal: null,
    policyRevision: 3,
    level: 'Detailed',
    classification: 'Response',
    createdUtc: '2026-12-04T12:00:00Z',
    expiresUtc: '2026-12-11T12:00:00Z',
    redacted: false,
    truncated: false,
    plaintextBytes: 100,
  };
  const payload = { projectId, invocationId, policyRevision: 3, captures: [row], hasMore: false };
  const list = protectedList(payload, projectId, invocationId, 3, 'Detailed');
  assert.equal(list.captures[0].captureId, row.captureId);
  assert.throws(() =>
    protectedList(
      { ...payload, projectId: 'd'.repeat(32) },
      projectId,
      invocationId,
      3,
      'Detailed',
    ),
  );
  assert.throws(() =>
    protectedList({ ...payload, policyRevision: 2 }, projectId, invocationId, 3, 'Detailed'),
  );
  assert.throws(() =>
    protectedList({ ...payload, captures: [row, row] }, projectId, invocationId, 3, 'Detailed'),
  );
  assert.throws(() =>
    protectedList(
      { ...payload, captures: [{ ...row, content: 'unexpected' }] },
      projectId,
      invocationId,
      3,
      'Detailed',
    ),
  );
  assert.throws(() =>
    protectedList(
      { ...payload, captures: [{ ...row, plaintextBytes: 2 * 1024 * 1024 + 1 }] },
      projectId,
      invocationId,
      3,
      'Detailed',
    ),
  );
  assert.throws(() =>
    protectedList(
      { ...payload, captures: [{ ...row, classification: 'ProviderRequest' }] },
      projectId,
      invocationId,
      3,
      'Detailed',
    ),
  );
  const selected = list.captures[0];
  const content = { segments: ['<img src=x onerror=alert(1)>'] };
  assert.match(protectedDetail({ projectId, capture: row, content }, projectId, selected), /<img/);
  assert.throws(() =>
    protectedDetail(
      { projectId, capture: { ...row, captureId: 'e'.repeat(32) }, content },
      projectId,
      selected,
    ),
  );
  assert.throws(() =>
    protectedDetail(
      { projectId, capture: row, content: { segments: ['x'.repeat(2 * 1024 * 1024)] } },
      projectId,
      selected,
    ),
  );
});

test('live readback is fixed-size exact-project metadata only; foreign or malformed data rejected', () => {
  const projectId = 'a'.repeat(32);
  const sample = {
    projectId,
    invocationId: 'b'.repeat(32),
    leaseId: 'c'.repeat(32),
    runId: 'd'.repeat(32),
    workItemId: 'notes-page',
    round: 1,
    streaming: true,
    offset: 4,
    coalesced: 2,
    wireBytes: 200,
    frames: 3,
    contentCharacters: 42,
    elapsedMilliseconds: 1000,
    state: 'Receiving',
    content: 'private-canary',
  };
  const rows = liveRounds({ rounds: [sample] }, projectId);
  assert.equal(rows[0].frames, 3);
  assert.equal('content' in rows[0], false);
  assert.throws(() => liveRounds({ rounds: [sample] }, 'e'.repeat(32)));
  assert.throws(() => liveRounds({ rounds: [sample, sample] }, projectId));
  assert.throws(() => liveRounds({ rounds: Array(5).fill(sample) }, projectId));
  assert.throws(() => liveRounds({ rounds: [{ ...sample, frames: 8193 }] }, projectId));
  assert.throws(() => liveRounds({ rounds: [{ ...sample, coalesced: 5 }] }, projectId));
  assert.throws(() => liveRounds({ rounds: [{ ...sample, state: '<script>' }] }, projectId));
});

test('AO4 role operations are host metadata, not authority or invented caller validation', () => {
  const operation = {
    id: 'TechnicalLeadCommunication',
    purpose: 'TechnicalLead',
    path: 'DirectRound',
    referenceSha256: 'c'.repeat(64),
    knowledgeContextSha256: null,
  };
  const row = (sequence: number, stage: string) =>
    event(sequence, {
      actor: 'TechnicalLead',
      kind: 'ObservatoryInvocationObserved',
      referenceType: 'ObservatoryInvocation',
      referenceId: 'a'.repeat(32),
      payload: {
        schemaVersion: 1,
        round: 1,
        attempt: 1,
        stage,
        leaseId: null,
        hostMessageCount: null,
        operation,
      },
    });
  const start = row(1, 'RoundStarted'),
    returned = row(2, 'TransportReturned');
  assert.deepEqual(observedOperation(returned), operation);
  assert.ok(operationalTrace(start));
  assert.equal(operationalTrace({ ...returned, actor: 'QaEngineer' }), null);
  assert.equal(operationalTrace(row(3, 'CandidateAccepted')), null);
  const groups = invocationGroups([start, returned], new Map());
  assert.equal(groups[0].role, 'TechnicalLead');
  assert.equal(groups[0].operation, operation.id);
  assert.equal(groups[0].outcome, 'Transport returned · caller validation not established');
  assert.equal(findInvocations(groups, 'TechnicalLead').length, 1);
  assert.match(implementationPointer('TransportReturned', true)!, /AgentInvoker/);
  const mixed = {
    ...returned,
    actor: 'ProductOwner',
    payload: {
      ...(returned.payload as object),
      operation: {
        ...operation,
        id: 'ProductOwnerKnowledgeSpecification',
        purpose: 'Specification',
      },
    },
  };
  assert.equal(
    invocationGroups([start, mixed], new Map())[0].outcome,
    'Conflicting invocation observations',
  );
});

test('AO4 knowledge save readback joins an exact retained lease and committed context receipt only', () => {
  const context = 'a'.repeat(64),
    digest = 'b'.repeat(64),
    response = 'c'.repeat(64),
    leaseId = 'd'.repeat(32);
  const observed = event(1, {
    actor: 'ProductOwner',
    kind: 'ObservatoryInvocationObserved',
    referenceType: 'ObservatoryInvocation',
    referenceId: 'e'.repeat(32),
    sourceSha256: digest,
    payload: {
      schemaVersion: 1,
      stage: 'LeaseLinked',
      round: 1,
      attempt: 1,
      leaseId,
      hostMessageCount: null,
      operation: {
        id: 'ProductOwnerKnowledgeSpecification',
        path: 'DirectRound',
        purpose: 'Specification',
        referenceSha256: digest,
        knowledgeContextSha256: context,
      },
    },
  });
  const accepted = {
    ...lease,
    id: leaseId,
    role: 'ProductOwner',
    state: 'ResponseAccepted',
    sourceSha256: digest,
    modelDigest: digest,
    responseSha256: response,
  };
  const saved = event(2, {
    actor: 'ProductOwner',
    kind: 'RoleKnowledgeContextUsed',
    referenceType: 'Specification',
    referenceId: response,
    sourceSha256: context,
    payload: { LeaseId: leaseId, ModelDigest: digest, ResponseSha256: response, count: 2 },
  });
  assert.equal(knowledgeSaveEvidence(observed, accepted, [saved])?.sequence, 2);
  assert.equal(knowledgeSaveEvidence(observed, accepted, [saved, { ...saved, sequence: 3 }]), null);
  assert.equal(
    knowledgeSaveEvidence(observed, { ...accepted, responseSha256: context }, [saved]),
    null,
  );
  assert.equal(
    knowledgeSaveEvidence(observed, accepted, [{ ...saved, sourceSha256: digest }]),
    null,
  );
  assert.equal(
    knowledgeSaveEvidence(observed, accepted, [{ ...saved, origin: 'AgentProposal' }]),
    null,
  );
});

test('AO4 role artifact readback requires exact accepted response and recorded handoff identity', () => {
  const digest = 'a'.repeat(64),
    response = 'b'.repeat(64),
    leaseId = 'c'.repeat(32);
  const observed = event(1, {
    actor: 'TechnicalLead',
    kind: 'ObservatoryInvocationObserved',
    referenceType: 'ObservatoryInvocation',
    referenceId: 'd'.repeat(32),
    sourceSha256: digest,
    payload: {
      schemaVersion: 1,
      stage: 'LeaseLinked',
      round: 1,
      attempt: 1,
      leaseId,
      hostMessageCount: null,
      operation: {
        id: 'TechnicalLeadCommunication',
        path: 'DirectRound',
        purpose: 'TechnicalLead',
        referenceSha256: digest,
        knowledgeContextSha256: null,
      },
    },
  });
  const accepted = {
    ...lease,
    id: leaseId,
    role: 'TechnicalLead',
    state: 'ResponseAccepted',
    sourceSha256: digest,
    modelDigest: digest,
    responseSha256: response,
  };
  const saved = event(2, {
    actor: 'TechnicalLead',
    toActor: 'LeadSoftwareEngineer',
    kind: 'ReviewRequested',
    origin: 'AgentProposal',
    referenceType: 'AgentCommunication',
    referenceId: 'e'.repeat(32),
    sourceSha256: digest,
    payload: { leaseId, ModelDigest: digest, ResponseSha256: response },
  });
  assert.equal(roleArtifactEvidence(observed, accepted, [saved])?.toActor, 'LeadSoftwareEngineer');
  assert.equal(roleArtifactEvidence(observed, accepted, [saved, { ...saved, sequence: 3 }]), null);
  assert.equal(
    roleArtifactEvidence(observed, accepted, [{ ...saved, origin: 'HostObservation' }]),
    null,
  );
  assert.equal(
    roleArtifactEvidence(observed, { ...accepted, responseSha256: digest }, [saved]),
    null,
  );
  assert.equal(roleArtifactEvidence(observed, accepted, [{ ...saved, sequence: 0 }]), null);
});

test('AO4 round receipt join is withheld for contradictory, duplicate or substituted evidence', () => {
  const id = 'a'.repeat(32),
    leaseId = 'b'.repeat(32),
    otherLease = 'c'.repeat(32),
    source = 'd'.repeat(64);
  const operation = {
    id: 'TechnicalLeadCommunication',
    path: 'DirectRound',
    purpose: 'TechnicalLead',
    referenceSha256: source,
    knowledgeContextSha256: null,
  };
  const row = (sequence: number, stage: string, linked: string | null = null) =>
    event(sequence, {
      actor: 'TechnicalLead',
      kind: 'ObservatoryInvocationObserved',
      referenceType: 'ObservatoryInvocation',
      referenceId: id,
      sourceSha256: source,
      payload: {
        schemaVersion: 1,
        stage,
        round: 1,
        attempt: 1,
        leaseId: linked,
        hostMessageCount: null,
        operation,
      },
    });
  const link = row(2, 'LeaseLinked', leaseId);
  const provider = row(3, 'ProviderObserved', leaseId);
  const terminal = row(4, 'TransportReturned');
  const actual = {
    ...lease,
    id: leaseId,
    role: 'TechnicalLead',
    sourceSha256: source,
    state: 'ResponseAccepted',
  };
  const links = new Map([[leaseId, actual]]);
  const group = (events: ActivityEvent[], cached = links) => invocationGroups(events, cached)[0];
  assert.equal(invocationRoundLink(group([link, provider, terminal]), terminal)?.sequence, 2);
  assert.equal(invocationRoundLink(group([provider, terminal]), terminal), null);
  for (const conflicting of [
    [link, row(3, 'LeaseLinked', otherLease), terminal],
    [link, row(3, 'ProviderObserved', otherLease), terminal],
    [link, { ...provider, actor: 'QaEngineer' }, terminal],
    [link, { ...provider, sourceSha256: 'e'.repeat(64) }, terminal],
    [link, link, terminal],
  ]) {
    const result = group(conflicting);
    assert.equal(result.identityConflict, true);
    assert.equal(invocationRoundLink(result, terminal), null);
  }
  const wrongSource = group(
    [link, provider, terminal],
    new Map([[leaseId, { ...actual, sourceSha256: 'f'.repeat(64) }]]),
  );
  assert.equal(wrongSource.identityConflict, true);
  assert.equal(invocationRoundLink(wrongSource, terminal), null);
  const wrongReference = group(
    [link, provider, terminal],
    new Map([[leaseId, { ...actual, referenceSha256: 'e'.repeat(64) }]]),
  );
  assert.equal(wrongReference.identityConflict, true);
  assert.equal(invocationRoundLink(wrongReference, terminal), null);
});

test('AO4 optional observed contract limits and policy identity remain bounded and direct rounds do not claim a caller contract', () => {
  const operation = {
    id: 'TechnicalLeadPlan',
    path: 'Pipeline',
    purpose: 'TechnicalLead',
    referenceSha256: 'a'.repeat(64),
    knowledgeContextSha256: null,
    policySha256: 'b'.repeat(64),
    maxAttempts: 3,
    maxConsultations: 0,
  };
  const row = (identity: unknown) =>
    event(1, {
      actor: 'TechnicalLead',
      kind: 'ObservatoryInvocationObserved',
      referenceType: 'ObservatoryInvocation',
      referenceId: 'c'.repeat(32),
      payload: {
        schemaVersion: 1,
        stage: 'RoundStarted',
        round: 1,
        attempt: 1,
        leaseId: null,
        hostMessageCount: 3,
        operation: identity,
      },
    });
  assert.deepEqual(observedOperation(row(operation)), operation);
  assert.equal(observedOperation(row({ ...operation, maxAttempts: 101 })), null);
  assert.equal(observedOperation(row({ ...operation, policySha256: '<private policy>' })), null);
  assert.equal(
    observedOperation(row({ ...operation, id: 'TechnicalLeadCommunication', path: 'DirectRound' })),
    null,
  );
  // These operations moved to validated retries. New rows carry limits, and older saved rows stay readable.
  const {
    policySha256: _policy,
    maxAttempts: _attempts,
    maxConsultations: _consultations,
    ...direct
  } = operation;
  for (const id of ['TechnicalLeadCommunication', 'TechnicalLeadDelegatedTriage']) {
    assert.equal(observedOperation(row({ ...operation, id }))?.maxAttempts, 3);
    assert.equal(
      observedOperation(row({ ...direct, id, path: 'DirectRound' }))?.path,
      'DirectRound',
    );
  }
  assert.equal(observedOperation(row({ ...direct, path: 'DirectRound' })), null);
});

test('AO4 historical lineage receipt requires exact job, role, lease, model, work and source scope', () => {
  const hash = 'd'.repeat(64),
    jobId = 'a'.repeat(32),
    leaseId = 'b'.repeat(32);
  const expected = {
    jobId,
    leaseId,
    role: 'LeadSoftwareEngineer',
    model: 'local:7b',
    referenceSha256: hash,
    sourceSha256: hash,
  };
  const saved = {
    jobId,
    leaseId,
    role: expected.role,
    model: expected.model,
    referenceSha256: hash,
    modelDigest: hash,
    responseSha256: hash,
    bindingSha256: hash,
    verdictsSha256: hash,
    proposalSha256: hash,
    repairJobId: 'c'.repeat(32),
    parentRunId: 'd'.repeat(32),
    childRunId: 'e'.repeat(32),
    parentSourceSha256: hash,
    parentLineageSha256: hash,
    childSourceSha256: hash,
    childLineageSha256: hash,
    verdict: 'UnableToDetermine',
    jobState: 'Succeeded',
    status: 'PersistedStaticRecheck',
    handoff: {
      receiptSha256: hash,
      previousSessionId: '1'.repeat(32),
      childSessionId: '2'.repeat(32),
      admission: 1,
    },
    rationale: 'private-canary',
    path: 'private-canary',
  };
  const parsed = lineageReceipt(saved, expected);
  assert.equal(parsed?.verdict, 'UnableToDetermine');
  assert.equal(parsed?.handoff?.admission, 1);
  assert.ok(!JSON.stringify(parsed).includes('private-canary'));
  for (const changed of [
    { jobId: 'f'.repeat(32) },
    { leaseId: 'f'.repeat(32) },
    { role: 'QaEngineer' },
    { model: 'other:7b' },
    { referenceSha256: 'f'.repeat(64) },
    { childSourceSha256: 'f'.repeat(64) },
    { status: 'Verified' },
    { handoff: { ...saved.handoff, admission: 9 } },
  ]) {
    assert.equal(lineageReceipt({ ...saved, ...changed }, expected), null);
  }
});

test('AO4 host message category readback is bounded, exact and excludes arbitrary strings', () => {
  const row = (categories: unknown) =>
    event(1, {
      actor: 'TechnicalLead',
      kind: 'ObservatoryInvocationObserved',
      referenceType: 'ObservatoryInvocation',
      referenceId: 'a'.repeat(32),
      payload: {
        schemaVersion: 1,
        stage: 'RoundStarted',
        round: 1,
        attempt: 1,
        leaseId: null,
        hostMessageCount: 3,
        operation: {
          id: 'TechnicalLeadPlan',
          path: 'Pipeline',
          purpose: 'TechnicalLead',
          referenceSha256: 'b'.repeat(64),
          knowledgeContextSha256: null,
        },
        roleContext: categories,
      },
    });
  assert.deepEqual(
    roleContext(row(['Objective', 'ApprovedSpecification', 'ApprovedArchitecture'])),
    ['Objective', 'ApprovedSpecification', 'ApprovedArchitecture'],
  );
  assert.equal(roleContext(row(['Objective', 'private-canary', 'ApprovedArchitecture'])), null);
  assert.equal(roleContext(row(['Objective'])), null);
});

test('AO4 ordinary artifact readback requires exact durable scope and accepts honest missing digest pins', () => {
  const hash = 'd'.repeat(64);
  const expected = {
    projectId: 'a'.repeat(32),
    invocationId: 'b'.repeat(32),
    leaseId: 'c'.repeat(32),
    round: 2,
    attempt: 2,
    operation: 'ProductOwnerSpecification',
    role: 'ProductOwner',
    model: 'local:7b',
    referenceSha256: hash,
    sourceSha256: null,
  };
  const saved = {
    ...expected,
    modelDigest: null,
    responseSha256: null,
    evidenceSequence: 20,
    artifactType: 'Specification',
    artifactId: hash,
    artifactSequence: 1,
    artifactSha256: hash,
    status: 'PersistedArtifact',
    handoffs: [
      {
        sequence: 25,
        kind: 'SpecificationHandoff',
        actor: 'ProductOwner',
        recipient: 'SolutionArchitect',
      },
    ],
    privateText: 'private-canary',
  };
  assert.equal(ordinaryArtifactOperation(expected.operation), true);
  assert.equal(ordinaryArtifactOperation('toString'), false);
  const parsed = ordinaryArtifactReceipt(saved, expected);
  assert.equal(parsed?.modelDigest, null);
  assert.equal(parsed?.handoffs[0].sequence, 25);
  assert.ok(!JSON.stringify(parsed).includes('private-canary'));
  for (const change of [
    { projectId: 'f'.repeat(32) },
    { invocationId: 'f'.repeat(32) },
    { leaseId: 'f'.repeat(32) },
    { round: 1 },
    { attempt: 1 },
    { operation: 'TechnicalLeadPlan' },
    { model: 'other:7b' },
    { sourceSha256: hash },
    { referenceSha256: 'f'.repeat(64) },
    { artifactId: 'e'.repeat(64) },
    { modelDigest: hash },
    { status: 'Verified' },
    { artifactSequence: 0 },
    { handoffs: [{ ...saved.handoffs[0], sequence: 19 }] },
    { handoffs: [{ ...saved.handoffs[0], recipient: 'QaEngineer' }] },
    { handoffs: [...saved.handoffs, ...saved.handoffs] },
  ]) {
    assert.equal(ordinaryArtifactReceipt({ ...saved, ...change }, expected), null);
  }
  const draftScope = { ...expected, role: 'SoftwareEngineer', operation: 'DraftManifest' };
  const decision = {
    ...saved,
    ...draftScope,
    artifactType: 'DraftManifestDecision',
    artifactId: '1'.repeat(32),
    status: 'PersistedManifestDecision',
    handoffs: [],
  };
  assert.equal(ordinaryArtifactReceipt(decision, draftScope)?.status, 'PersistedManifestDecision');
  assert.equal(
    ordinaryArtifactReceipt({ ...decision, status: 'PersistedArtifact' }, draftScope),
    null,
  );
});

test('AO5 uses only recorded sender, recipient and reference, not adjacent events', () => {
  const id = 'a'.repeat(32);
  const handoff = event(2, {
    kind: 'SpecificationHandoff',
    actor: 'ProductOwner',
    toActor: 'SolutionArchitect',
    referenceType: 'Specification',
    referenceId: 'b'.repeat(64),
  });
  const proposal = event(4, {
    kind: 'ReviewRequested',
    actor: 'TechnicalLead',
    toActor: 'LeadSoftwareEngineer',
    origin: 'AgentProposal',
    referenceType: 'AgentCommunication',
    referenceId: 'c'.repeat(32),
  });
  const records = workflowProjection(
    id,
    id,
    [
      proposal,
      event(3),
      handoff,
      event(5, { ...handoff, sequence: 5, toActor: null }),
      event(6, { ...handoff, sequence: 6, referenceId: null }),
      event(7, { toActor: 'QaEngineer' }),
    ],
    new Map(),
  ).records;
  assert.deepEqual(
    records.map((r) => r.event.sequence),
    [2, 3, 4, 5, 6, 7],
  );
  assert.deepEqual(
    records.flatMap((r) => (r.edge ? [r.edge.sequence, r.edge.classification] : [])),
    [2, 'recorded-handoff', 4, 'recorded-proposal'],
  );
  assert.equal(records[0].edge?.to, 'SolutionArchitect');
  assert.equal(workflowProjection(id, 'f'.repeat(32), [handoff], new Map()).scopeUnavailable, true);
});
test('AO5 excludes all duplicate-sequence rows and unknown actors without inventing endpoints', () => {
  const id = 'a'.repeat(32);
  const p = workflowProjection(
    id,
    id,
    [
      event(1),
      event(1),
      event(2, { actor: 'Unrecognized' }),
      event(3, { kind: 'TaskAssignment', actor: 'TechnicalLead', toActor: 'Unrecognized' }),
    ],
    new Map(),
  );
  assert.equal(p.rejected, 3);
  assert.deepEqual(
    p.records.map((r) => r.event.sequence),
    [3],
  );
  assert.equal(p.records[0].edge, null);
});
test('AO5 layout preferences are bounded and contain no project or selection data', () => {
  // A stored width from an earlier version is ignored like any other unknown key.
  assert.deepEqual(
    readWorkspaceLayout('{"width":4,"collapsed":false,"pane":"inspector","project":"discard"}'),
    { collapsed: false, pane: 'inspector' },
  );
  assert.deepEqual(readWorkspaceLayout('{"collapsed":true,"pane":"inspector"}'), {
    collapsed: false,
    pane: 'normal',
  });
  assert.deepEqual(readWorkspaceLayout('invalid'), { collapsed: false, pane: 'normal' });
});

test('AO5 retains distinct round and retry evidence, withholds conflicting invocation identity', () => {
  const id = 'a'.repeat(32),
    invocationId = 'b'.repeat(32);
  const step = (sequence: number, stage: string, round: number, attempt: number) =>
    event(sequence, {
      kind: 'ObservatoryInvocationObserved',
      referenceType: 'ObservatoryInvocation',
      referenceId: invocationId,
      payload: { schemaVersion: 1, stage, round, attempt, leaseId: null, hostMessageCount: null },
    });
  const steps = [
    step(1, 'InvocationStarted', 0, 0),
    step(2, 'ValidationRejected', 1, 1),
    step(3, 'CorrectionAppended', 1, 1),
    step(4, 'RoundStarted', 2, 2),
    step(5, 'InvocationStopped', 2, 2),
  ];
  const projected = workflowProjection(id, id, steps, new Map());
  assert.deepEqual(
    projected.records.map((r) => [r.stage, r.round, r.attempt]),
    [
      ['InvocationStarted', 0, 0],
      ['ValidationRejected', 1, 1],
      ['CorrectionAppended', 1, 1],
      ['RoundStarted', 2, 2],
      ['InvocationStopped', 2, 2],
    ],
  );
  assert.ok(projected.records.every((r) => r.edge === null && r.outcome === 'Invocation stopped'));
  const conflict = workflowProjection(id, id, [...steps, step(2, 'RoundStarted', 3, 3)], new Map());
  assert.equal(conflict.rejected, 2);
  assert.ok(conflict.records.every((r) => r.identityConflict && r.invocationId === null));
});
