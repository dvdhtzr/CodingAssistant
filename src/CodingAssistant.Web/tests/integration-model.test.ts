import { test } from 'node:test';
import assert from 'node:assert/strict';
import { imports, importRequest, importedPath } from '../src/product/importModel.ts';
import {
  repairAdmission,
  grantRoot,
  hostChoice,
  decisionMessage,
  type BoundSession,
  type Decision,
  type Message,
  type Proposal,
} from '../src/product/coordinationModel.ts';
import { scopedCapabilityTransport } from '../src/product/capabilityTransport.ts';
import type { ProductClient } from '../src/product/client.ts';
const id = (v: string) => v.repeat(32),
  hash = (v: string) => v.repeat(64);
test('public imports require exact GitHub commit, safe retained path and project identity', () => {
  const sha = 'a'.repeat(40);
  assert.deepEqual(importRequest('https://github.com/example/repo.git', sha), {
    repositoryUrl: 'https://github.com/example/repo',
    commitSha: sha,
  });
  for (const url of [
    'https://gitlab.com/example/repo',
    'https://github.com/example/repo/tree/main',
    'https://github.com/example/repo?ref=main',
    'https://user@github.com/example/repo',
  ])
    assert.throws(() => importRequest(url, sha));
  assert.throws(() => importRequest('https://github.com/example/repo', 'main'));
  for (const path of ['../a', '/a', 'a/../b', 'a\\b', 'C:/a'])
    assert.throws(() => importedPath(path));
  assert.equal(importedPath('src/file.ts'), 'src/file.ts');
  const row = {
    id: id('b'),
    projectId: id('a'),
    repositoryUrl: 'https://github.com/example/repo',
    commitSha: sha,
    sourceRevision: hash('c'),
    coverage: 'Complete',
    indexedFiles: 1,
    excludedFiles: 0,
    createdUtc: '2026-12-12T00:00:00Z',
  };
  assert.equal(imports([row], id('a')).length, 1);
  assert.throws(() => imports([row], id('d')));
  assert.throws(() => imports([row, row], id('a')));
});
test('repair admission requires current session, exact committed message and authorized paths', () => {
  const binding = {
    projectId: id('a'),
    runId: id('b'),
    planSha256: hash('c'),
    sourceSha256: hash('d'),
    lineageSha256: hash('e'),
    policyRevision: 1,
    policySha256: hash('f'),
  };
  const s: BoundSession = {
    id: id('c'),
    revision: 1,
    bindingSha256: hash('1'),
    current: true,
    state: 'Active',
    binding,
  };
  const p: Proposal = {
    id: id('d'),
    hash: hash('2'),
    triage: hash('3'),
    revision: 1,
    current: true,
    runId: binding.runId,
    source: binding.sourceSha256,
    lineage: binding.lineageSha256,
    plan: binding.planSha256,
    state: 'Classified',
    paths: ['app.js'],
    unclassified: [],
  };
  const d: Decision = {
    id: id('e'),
    sessionRevision: 1,
    assignmentSequence: 1,
    requestId: id('f'),
    jobState: 'Succeeded',
    messageSequence: 2,
    outcome: 'Accepted',
    reviewDispatchState: 'None',
    reviewId: null,
    errorCode: null,
  };
  const m: Message = {
    sequence: 2,
    sessionId: s.id,
    sessionRevision: 1,
    runId: binding.runId,
    sourceSha256: binding.sourceSha256,
    planSha256: binding.planSha256,
    policyRevision: 1,
    policySha256: binding.policySha256,
    assignmentSequence: 1,
    kind: 'RepairRequested',
    from: 'TechnicalLead',
    to: 'SoftwareEngineer',
    summary: 'Fix app',
    leaseId: id('1'),
    hostReason: null,
  };
  const admit = (session = s, msg = m, paths = ['app.js']) =>
    repairAdmission(session, p, d, [msg], id('2'), hash('4'), paths, ['app.js'], false);
  assert.equal(admit().decisionId, d.id);
  assert.throws(() => admit({ ...s, current: false }));
  assert.throws(() => admit(s, { ...m, sourceSha256: hash('0') }));
  assert.throws(() => admit(s, { ...m, leaseId: null }));
  assert.throws(() => admit(s, m, ['other.js']));
  // A step the app chose has no model lease. Anything that claims both, or neither, is not shown.
  const chosen: Message = {
    ...m,
    kind: 'BlockerRaised',
    to: 'ProductOwner',
    leaseId: null,
    hostReason: 'ModelRepliesRejected',
  };
  assert.equal(decisionMessage(d, s, [chosen]), chosen);
  assert.match(hostChoice(chosen)!, /not the model: every model reply was rejected/);
  assert.equal(hostChoice(m), undefined);
  assert.equal(decisionMessage(d, s, [{ ...chosen, leaseId: id('1') }]), undefined);
  assert.equal(decisionMessage(d, s, [{ ...chosen, hostReason: null }]), undefined);
  const grant = {
    grantId: id('2'),
    allowedPaths: ['app.js'],
    sessionId: s.id,
    sessionRevision: 1,
    sessionBindingSha256: s.bindingSha256,
    source: binding,
  };
  assert.equal(grantRoot(grant, s, id('2'), ['app.js']).id, id('2'));
  assert.throws(() => grantRoot({ ...grant, sessionRevision: 2 }, s));
});
test('capability adapter refuses foreign projects, arbitrary operations and cross-capability writes before transport', async () => {
  const calls: unknown[][] = [];
  const client = {
    capability: async (...args: unknown[]) => {
      calls.push(args);
      return [];
    },
  } as unknown as ProductClient;
  const signal = new AbortController().signal;
  const t = scopedCapabilityTransport(client, id('a'), 'knowledge');
  await assert.rejects(() => t.read('/api/projects/' + id('b') + '/knowledge/sources', signal));
  await assert.rejects(() => t.read('https://github.com/example/repo', signal));
  await assert.rejects(() => t.write(id('a'), 'grants/approve', {}, signal));
  await assert.rejects(() => t.write(id('b'), 'sources/approve', {}, signal));
  await assert.rejects(() => t.write(id('a'), 'unknown', {}, signal));
  assert.equal(calls.length, 0);
  assert.deepEqual(await t.read('/api/projects/' + id('a') + '/knowledge/sources', signal), []);
  assert.equal(calls[0][0], 'V9KnowledgeSources');
  assert.equal(calls[0][1], id('a'));
});
