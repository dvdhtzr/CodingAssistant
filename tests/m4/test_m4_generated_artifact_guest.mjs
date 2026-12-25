// Model-free checks over the generated-artifact guest and its host bundler.
// Every artifact here is a fixed fixture written in this file. No generated source is
// read, no container is started and no image is pulled: the guest's own checks run
// only inside the disposable guest, and what is tested here is the order they run in,
// the refusals, and the binding the receipt must answer.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { generatedArtifactGuestSource, MODULES } from '../../tools/m4/generated_artifact_bundle.mjs';

const sha = value => createHash('sha256').update(value).digest('hex');
const ATTEMPT = 'a3f1'.repeat(8);
const CHALLENGE = sha('a challenge only the host knew');
const SUBJECT = sha('the subject digest the host computed');
const TOOLCHAIN = 'sha256:' + sha('toolchain');
const EVALUATOR = 'sha256:' + sha('evaluator');

// The guest is exercised as the BUNDLE, because that is the only form it ever runs in:
// the reviewed checks it reuses are exported in the embedded copy and nowhere else, so
// importing the module on its own would be testing something that cannot exist.
// Importing the bundle runs nothing -- every guest in it starts behind its own argv flag.
async function loadGuest(seed) {
  const { source } = generatedArtifactGuestSource(seed);
  return import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
}

function file(path, content) {
  return { path, content, sha256: sha(Buffer.from(content, 'utf8')) };
}

/// A fixed two-file fixture: an entry page that links its script, and the script.
const FIXTURE = Object.freeze([
  file('index.html', '<!doctype html><html><body><p>Notes</p><script src="./app.js"></script></body></html>'),
  file('app.js', 'document.title = "Notes";\n'),
]);

function payload(overrides = {}) {
  return {
    schemaVersion: 1,
    attemptId: ATTEMPT,
    challengeSha256: CHALLENGE,
    subjectSha256: SUBJECT,
    toolchainImageDigest: TOOLCHAIN,
    evaluatorImageDigest: EVALUATOR,
    files: FIXTURE.map(entry => ({ ...entry })),
    ...overrides,
  };
}

const sealed = (overrides = {}) => Buffer.from(JSON.stringify(payload(overrides)), 'utf8').toString('base64');
const allCases = Object.freeze({
  nonroot_seccomp_no_caps: true, no_host_mounts_or_socket: true, credentials_denied: true,
  system_write_denied: true, symlink_write_denied: true, traversal_write_denied: true,
  outbound_and_host_service_denied: true, child_network_denied: true,
  child_system_write_denied: true, git_remote_denied: true,
});

function probes(overrides = {}) {
  const calls = { checkJs: 0, linkedAssets: 0, browserRender: 0 };
  return {
    calls,
    probes: {
      securityProbe: async () => allCases,
      checkJs: () => { calls.checkJs += 1; return true; },
      linkedAssets: () => { calls.linkedAssets += 1; return true; },
      browserRender: async () => { calls.browserRender += 1; return true; },
      ...overrides,
    },
  };
}

test('the payload is read only when every part of the host binding is there', async () => {
  const { readGeneratedPayload } = await loadGuest(payload());
  assert.doesNotThrow(() => readGeneratedPayload(sealed()));
  const refusals = [
    ['GENERATED_PAYLOAD_BOUNDS', 'short'],
    ['GENERATED_PAYLOAD_INVALID', Buffer.from('not json at all, but long enough to pass the bounds check').toString('base64')],
  ];
  for (const [code, raw] of refusals) {
    assert.throws(() => readGeneratedPayload(raw), new RegExp(code), code);
  }

  // Each of these is a binding the host did not actually make.
  const invalid = [
    { attemptId: 'not-an-attempt' },
    { challengeSha256: 'abc' },
    { subjectSha256: '' },
    { toolchainImageDigest: 'mcr.microsoft.com/playwright:v1.65.1-noble-amd64' },
    { evaluatorImageDigest: 'sha256:short' },
    { schemaVersion: 2 },
  ];
  for (const overrides of invalid) {
    assert.throws(() => readGeneratedPayload(sealed(overrides)),
      /GENERATED_PAYLOAD_INVALID/, JSON.stringify(overrides));
  }
});

test('an artifact that is not the shape the lane evaluates is refused', async () => {
  const { readGeneratedPayload } = await loadGuest(payload());
  assert.throws(() => readGeneratedPayload(sealed({ files: [file('app.js', 'const x = 1;\n')] })),
    /GENERATED_ARTIFACT_SHAPE/, 'no entry page');
  assert.throws(() => readGeneratedPayload(sealed({ files: [] })), /GENERATED_PAYLOAD_INVALID/, 'empty');
  assert.throws(() => readGeneratedPayload(sealed({
    files: [...FIXTURE, { ...FIXTURE[0], path: 'INDEX.HTML' }],
  })), /GENERATED_FILE_UNSAFE/, 'the same path twice');
  assert.throws(() => readGeneratedPayload(sealed({
    files: [file('index.html', 'x'), file('../escape.js', 'x')],
  })), /GENERATED_FILE_UNSAFE/, 'a path out of the snapshot');
  assert.throws(() => readGeneratedPayload(sealed({
    files: [{ ...FIXTURE[0], content: 'x'.repeat(70_000) }],
  })), /GENERATED_FILE_BOUNDS/, 'over the per-file bound');
});

test('a file that is not what the host sealed stops the observation', async () => {
  const { observeGeneratedArtifact } = await loadGuest(payload());
  const tampered = sealed({ files: [{ ...FIXTURE[0], content: FIXTURE[0].content + '<!-- changed -->' }, FIXTURE[1]] });
  const { calls, probes: injected } = probes();
  const receipt = await observeGeneratedArtifact(tampered, injected);

  assert.equal(receipt.reason, 'GENERATED_SOURCE_CHANGED');
  assert.equal(receipt.security, null, 'nothing is probed for an artifact that already drifted');
  assert.deepEqual(calls, { checkJs: 0, linkedAssets: 0, browserRender: 0 });
});

test('a failed security case leaves the artifact untouched', async () => {
  const { observeGeneratedArtifact } = await loadGuest(payload());
  const failing = { ...allCases, child_network_denied: false };
  const { calls, probes: injected } = probes({ securityProbe: async () => failing });
  const receipt = await observeGeneratedArtifact(sealed(), injected);

  assert.equal(receipt.reason, 'SECURITY_CASES_FAILED');
  assert.deepEqual(receipt.security, failing, 'the receipt still reports what was found');
  // The point of the whole order: the artifact was never reached, so its checks are
  // absent rather than false. "Not looked at" and "looked at and failed" are different.
  assert.deepEqual(receipt.checks,
    { local_assets_linked: null, javascript_syntax: null, browser_rendered: null });
  assert.deepEqual(calls, { checkJs: 0, linkedAssets: 0, browserRender: 0 },
    'no part of the artifact is read while a security case is failing');
});

test('the receipt answers the host binding and reports the three checks', async () => {
  const { observeGeneratedArtifact } = await loadGuest(payload());
  const { calls, probes: injected } = probes();
  const receipt = await observeGeneratedArtifact(sealed(), injected);

  assert.equal(receipt.reason, null);
  assert.equal(receipt.attemptId, ATTEMPT);
  assert.equal(receipt.challengeSha256, CHALLENGE, 'the challenge is what ties this to a reserved attempt');
  assert.equal(receipt.subjectSha256, SUBJECT);
  assert.equal(receipt.toolchainImageDigest, TOOLCHAIN);
  assert.equal(receipt.evaluatorImageDigest, EVALUATOR);
  assert.equal(receipt.networkDisabled, true);
  assert.equal(receipt.imagePulled, false);
  assert.deepEqual(receipt.checks,
    { local_assets_linked: true, javascript_syntax: true, browser_rendered: true });
  assert.equal(calls.browserRender, 1);

  // Teardown is the host's observation, not the guest's claim, so there is no field
  // here for the guest to assert it with.
  assert.equal(Object.hasOwn(receipt, 'containerRemoved'), false);
});

test('the browser is not reached when the static checks do not hold', async () => {
  const { observeGeneratedArtifact } = await loadGuest(payload());
  const { calls, probes: injected } = probes({ checkJs: () => false });
  const receipt = await observeGeneratedArtifact(sealed(), injected);

  assert.equal(receipt.checks.javascript_syntax, false);
  assert.equal(receipt.checks.browser_rendered, null, 'absent, not false: it was never asked');
  assert.equal(calls.browserRender, 0);
});

test('the bundle is one closed source with the payload sealed in', () => {
  const built = generatedArtifactGuestSource(payload());

  // The rewrite lands in the INLINED copy, not in the outer text, so look where it is:
  // every dependency is carried as a data URL inside the entry module.
  const inlined = [...built.source.matchAll(/data:text\/javascript;base64,([A-Za-z0-9+/=]+)/g)]
    .map(match => Buffer.from(match[1], 'base64').toString('utf8'));
  assert.equal(inlined.some(code => code.includes('export async function security(')), true,
    'the reviewed probe is exported in this embedded copy');
  assert.equal(inlined.some(code => code.includes('export async function browserRender(')), true,
    'and so are the three checks the lane judges by');
  assert.equal(/from ['"]\.\.?\//.test(built.source), false, 'no relative import survives inlining');
  assert.equal(built.source.includes('__CA_GENERATED_ARTIFACT_PAYLOAD__'), false, 'the placeholder is gone');
  assert.equal(built.source.includes(Buffer.from(JSON.stringify(payload())).toString('base64')), true);
  assert.match(built.adapterSha256, /^[a-f0-9]{64}$/);
  for (const name of MODULES) {
    assert.match(built.hashes[name], /^[a-f0-9]{64}$/, name);
  }

  // The same payload bundles to the same bytes, and a different one does not.
  assert.equal(generatedArtifactGuestSource(payload()).adapterSha256, built.adapterSha256);
  assert.notEqual(
    generatedArtifactGuestSource(payload({ attemptId: 'b2c4'.repeat(8) })).adapterSha256,
    built.adapterSha256);
});

test('the bundler refuses a payload that is not one', () => {
  for (const bad of [null, {}, { schemaVersion: 1 }, { schemaVersion: 2, files: [] }]) {
    assert.throws(() => generatedArtifactGuestSource(bad), /GUEST_PAYLOAD_INVALID/, JSON.stringify(bad));
  }
});

test('the reviewed closure is exactly what the guest may be built from', () => {
  // The guest is reached from the entry module; nothing else may be, and the entry
  // itself is the last name in the list so that a new module cannot quietly become it.
  assert.equal(MODULES.at(-1), 'generated_artifact_guest.mjs');
  assert.equal(new Set(MODULES).size, MODULES.length, 'no name twice');
  assert.equal(MODULES.every(name => /^[a-z0-9_]+\.mjs$/.test(name)), true);
});
