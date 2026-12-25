// The grant conditions, checked against the shared vectors the .NET side also reads.
// Nothing here starts a container, creates one, or runs generated source: every path
// that could be mistaken for an admission is asserted to end in a refusal.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import {
  subjectDigest, confirmationPhrase, generatedExecutionBlockers, requireClosedGeneratedExecution,
  ADAPTER_BLOCKER, AUTHORIZATION_BLOCKER, PROVENANCE_BLOCKER, RUNTIME_BLOCKER,
} from '../../tools/m4/generated_execution_grant.mjs';

const vectors = JSON.parse(fs.readFileSync(new URL('../../tools/m4/generated_execution_vectors.json',
  import.meta.url), 'utf8'));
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
