// The grant conditions, checked against the shared vectors the .NET side also reads.
// Nothing here starts a container, creates one, or runs generated source: every path
// that could be mistaken for an admission is asserted to end in a refusal.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import {
  subjectDigest, confirmationPhrase, generatedExecutionBlockers, requireClosedGeneratedExecution,
  preRunBlockers, postRunBlockers, requireClosedBeforeRun,
  ADAPTER_BLOCKER, AUTHORIZATION_BLOCKER, PROVENANCE_BLOCKER, RUNTIME_BLOCKER,
} from '../../tools/m4/generated_execution_grant.mjs';
import { SECURITY_CASES } from '../../tools/m4/windows_aet8_trusted_guest.mjs';

const vectors = JSON.parse(fs.readFileSync(new URL('../../tools/m4/generated_execution_vectors.json',
  import.meta.url), 'utf8'));
// The historical vectors predate the generated-artifact receipt's security object. Keep their
// subject/authorization cases useful while making the new receipt contract explicit below.
for (const item of vectors.cases) {
  if (item.attempt.receipt) {
    item.attempt.receipt.security = Object.fromEntries(SECURITY_CASES.map(name => [name, true]));
  }
}
const admissible = vectors.cases.find(item => item.blockers.length === 0);

test('the shared vectors are the decisions this side reaches', () => {
  assert.equal(vectors.schemaVersion, 1);
  assert.equal(vectors.cases.length, 15);
  for (const item of vectors.cases) {
    assert.deepEqual([...generatedExecutionBlockers(item.attempt, vectors.readUtc)], item.blockers,
      item.name);
  }
});

test('the subject digest covers every part of what was authorized', () => {
  const { subject } = admissible.attempt;
  assert.equal(subjectDigest(subject), vectors.subjectSha256);

  // Change any one field and it is a different subject, so the owner's yes no longer
  // covers it. This is the whole reason the phrase names a digest and not a file.
  for (const field of Object.keys(subject)) {
    const changed = { ...subject };
    changed[field] = field.endsWith('ImageDigest')
      ? 'sha256:' + 'f'.repeat(64)
      : /Sha256$/.test(field) ? 'e'.repeat(64) : subject[field] + '-x';
    assert.notEqual(subjectDigest(changed), vectors.subjectSha256, field);
  }
});

test('an image named by a tag is refused where a digest is required', () => {
  for (const field of ['toolchainImageDigest', 'evaluatorImageDigest']) {
    const subject = { ...admissible.attempt.subject, [field]: 'mcr.microsoft.com/playwright:v1.65.1-noble-amd64' };
    assert.throws(() => subjectDigest(subject), /GENERATED_SUBJECT_INVALID/, field);
  }
});

test('the phrase is the subject, said out loud', () => {
  assert.equal(confirmationPhrase(vectors.subjectSha256),
    'AUTHORIZE GENERATED VERIFICATION ' + vectors.subjectSha256);
  assert.notEqual(confirmationPhrase('a'.repeat(64)), confirmationPhrase(vectors.subjectSha256));
});

test('the gate refuses even when every condition it can check is met', () => {
  // The one vector with no blockers is the whole point: everything the host could
  // establish is established, and it still does not run. Only the owner lifts this.
  assert.deepEqual([...generatedExecutionBlockers(admissible.attempt, vectors.readUtc)], []);
  assert.throws(() => requireClosedGeneratedExecution(admissible.attempt, vectors.readUtc),
    new RegExp('EVALUATION_' + ADAPTER_BLOCKER));

  // And where a condition is not met, it refuses with that reason first.
  for (const item of vectors.cases.filter(entry => entry.blockers.length > 0)) {
    assert.throws(() => requireClosedGeneratedExecution(item.attempt, vectors.readUtc),
      new RegExp('^Error: ' + item.blockers[0] + '$'), item.name);
  }
});

test('no caller-supplied value turns the gate into a pass', () => {
  // Shapes a caller might hope are special-cased. None of them is a success path: the
  // only outcomes this module has are a blocker or the adapter refusal.
  const hopeful = [
    { ...admissible.attempt, executionEnabled: true },
    { ...admissible.attempt, adapterQualified: true },
    { ...admissible.attempt, profile: { ...admissible.attempt.profile, executableViaRegistry: true } },
  ];
  for (const attempt of hopeful) {
    assert.throws(() => requireClosedGeneratedExecution(attempt, vectors.readUtc), /^Error: [A-Z_]+$/);
  }

  assert.throws(() => generatedExecutionBlockers(admissible.attempt, 'not a time'),
    /GENERATED_READ_TIME_INVALID/);
  assert.throws(() => generatedExecutionBlockers(null, vectors.readUtc), /GENERATED_SUBJECT_INVALID/);
});

test('the blockers are the ones the non-executing admission already names', () => {
  const named = fs.readFileSync(new URL('../../tools/m4/static_web_evaluation_admission.mjs',
    import.meta.url), 'utf8');
  for (const blocker of [ADAPTER_BLOCKER, AUTHORIZATION_BLOCKER, PROVENANCE_BLOCKER]) {
    assert.equal(named.includes(blocker), true, blocker);
  }

  assert.equal(RUNTIME_BLOCKER, 'EVALUATION_RUNTIME_UNQUALIFIED');
});

test('the pre-run half is what a gate in front of a run can ask', () => {
  // Split on purpose: the receipt half needs a receipt, which needs a run. A gate
  // standing in front of the run that claimed to check it would be checking nothing.
  for (const item of vectors.cases) {
    const pre = [...preRunBlockers(item.attempt, vectors.readUtc)];
    const post = [...postRunBlockers(item.attempt, vectors.readUtc)];
    assert.deepEqual([...pre, ...post], item.blockers, item.name);
    assert.equal(post.every(blocker => blocker === PROVENANCE_BLOCKER), true, item.name);
    assert.equal(pre.includes(PROVENANCE_BLOCKER), false, item.name);
  }

  // The receipt half, asked without a receipt, is not "fine" -- it is unanswered.
  const { receipt, ...withoutReceipt } = admissible.attempt;
  assert.ok(receipt);
  assert.deepEqual([...postRunBlockers(withoutReceipt, vectors.readUtc)], [PROVENANCE_BLOCKER]);
  assert.deepEqual([...preRunBlockers(withoutReceipt, vectors.readUtc)], [],
    'while the pre-run half is answerable without one');
});

test('a missing or partial security list is not accepted as host provenance', () => {
  const missing = structuredClone(admissible.attempt);
  delete missing.receipt.security;
  assert.deepEqual([...postRunBlockers(missing, vectors.readUtc)], [PROVENANCE_BLOCKER]);

  const partial = structuredClone(admissible.attempt);
  delete partial.receipt.security[SECURITY_CASES[0]];
  assert.deepEqual([...postRunBlockers(partial, vectors.readUtc)], [PROVENANCE_BLOCKER]);
});

test('the gate refuses with no grant, with a bad grant, and with a good one', () => {
  // No grant is every caller today: it must refuse with exactly the code it refused with
  // before this module existed, having asked nothing.
  assert.throws(() => requireClosedBeforeRun(null, vectors.readUtc),
    new RegExp('^Error: EVALUATION_' + ADAPTER_BLOCKER + '$'));
  assert.throws(() => requireClosedBeforeRun(undefined, 'not a time'),
    new RegExp('^Error: EVALUATION_' + ADAPTER_BLOCKER + '$'),
    'and without even needing a readable clock, since it asks nothing');

  // A grant that is not answered refuses with that reason first.
  const spent = {
    ...admissible.attempt,
    authorization: { ...admissible.attempt.authorization, spentByAttemptId: 'b2c4'.repeat(8) },
  };
  assert.throws(() => requireClosedBeforeRun(spent, vectors.readUtc),
    new RegExp('^Error: ' + AUTHORIZATION_BLOCKER + '$'));

  // And a grant with everything answered still refuses. This is the one that matters.
  assert.deepEqual([...preRunBlockers(admissible.attempt, vectors.readUtc)], []);
  assert.throws(() => requireClosedBeforeRun(admissible.attempt, vectors.readUtc),
    new RegExp('^Error: EVALUATION_' + ADAPTER_BLOCKER + '$'));
});

test('the dispatch gate consults this module and still refuses after it', () => {
  const dispatch = fs.readFileSync(new URL('../../tools/m4/static_web_candidate_dispatch.mjs',
    import.meta.url), 'utf8');
  assert.match(dispatch, /import \{requireClosedBeforeRun\} from '\.\/generated_execution_grant\.mjs';/);

  // The order is the point: establish, then refuse. If the refusal came first the check
  // would be unreachable, and if the refusal were gone the gate would be open.
  const consulted = dispatch.indexOf('requireClosedBeforeRun(grant,');
  const refused = dispatch.indexOf("fail('EVALUATION_EXECUTION_ADAPTER_NOT_QUALIFIED');");
  assert.ok(consulted > 0, 'the gate calls the grant');
  assert.ok(refused > consulted, 'and refuses after it, not before');
  assert.match(dispatch, /requireGeneratedExecutionGrant\(grant\);/);
});
