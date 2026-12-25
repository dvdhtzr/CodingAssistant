// The guest that observes one reconstructed generated artifact. It runs ONLY inside
// a disposable rootless container, embedded by its host bundler with the payload
// already inlined: never on the host, never against a path, never with arguments.
//
// Two rules shape everything here. The ten security cases run FIRST, and the
// artifact is not served at all unless every one of them passed -- the app tries to
// get out of the container before any generated code is reached. And every number
// this prints is a claim by the guest: the receipt answers a challenge the host
// reserved before the run, which is what lets the host tell its own attempt from a
// document that was handed to it.
//
// It confirms no teardown. Whether the container is gone is the host's to observe,
// so there is no field here for it to assert.
import {createHash} from 'node:crypto';
import {security} from './windows_aet8_trusted_guest.mjs';
import {checkJs, linkedAssets, browserRender, safe} from './generated_zip_smoke_guest.mjs';

const PAYLOAD = '__CA_GENERATED_ARTIFACT_PAYLOAD__';
const CHECKS = Object.freeze(['local_assets_linked', 'javascript_syntax', 'browser_rendered']);
const digest = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
const pinned = value => typeof value === 'string' && value.length === 71 && value.startsWith('sha256:')
  && digest(value.slice('sha256:'.length));
const fail = code => { throw Error(code); };

/// Reads the sealed payload into files and the binding the receipt has to answer.
/// Anything unexpected is refused rather than tidied: this is the one place where
/// what the host sealed and what the guest will act on are compared.
export function readGeneratedPayload(raw) {
  if (typeof raw !== 'string' || raw.length < 40 || raw.length > 420_000) fail('GENERATED_PAYLOAD_BOUNDS');
  let payload;
  try {
    payload = JSON.parse(Buffer.from(raw, 'base64').toString('utf8'));
  } catch {
    fail('GENERATED_PAYLOAD_INVALID');
  }

  if (!payload || payload.schemaVersion !== 1 || !Array.isArray(payload.files) ||
    payload.files.length < 1 || payload.files.length > 12 ||
    !/^[a-f0-9]{32}$/.test(payload.attemptId ?? '') ||
    !digest(payload.challengeSha256) || !digest(payload.subjectSha256) ||
    !pinned(payload.toolchainImageDigest) || !pinned(payload.evaluatorImageDigest)) fail('GENERATED_PAYLOAD_INVALID');

  const files = new Map();
  const seen = new Set();
  let size = 0;
  for (const entry of payload.files) {
    if (!entry || !safe(entry.path) || typeof entry.content !== 'string' || !digest(entry.sha256) ||
      seen.has(entry.path.toLowerCase())) fail('GENERATED_FILE_UNSAFE');
    seen.add(entry.path.toLowerCase());
    const bytes = Buffer.from(entry.content, 'utf8');
    size += bytes.length;
    if (bytes.length < 1 || bytes.length > 65_536) fail('GENERATED_FILE_BOUNDS');
    files.set(entry.path, { content: entry.content, sha256: entry.sha256 });
  }

  if (size > 160_000 || !files.has('index.html')) fail('GENERATED_ARTIFACT_SHAPE');
  return {
    files,
    binding: Object.freeze({
      attemptId: payload.attemptId,
      challengeSha256: payload.challengeSha256,
      subjectSha256: payload.subjectSha256,
      toolchainImageDigest: payload.toolchainImageDigest,
      evaluatorImageDigest: payload.evaluatorImageDigest,
    }),
  };
}

/// The receipt as this guest reports it: the host's binding echoed back, what the
/// security phase found, and the three checks -- null wherever nothing was looked at,
/// never false, because "not reached" and "failed" are different answers.
export function emptyReceipt(binding, reason = null) {
  return {
    schemaVersion: 1,
    ...binding,
    networkDisabled: false,
    imagePulled: false,
    security: null,
    checks: Object.fromEntries(CHECKS.map(name => [name, null])),
    recordedAtUtc: new Date().toISOString(),
    reason,
  };
}

/// `probes` exists so a test can prove the ORDER holds -- that a failed security case
/// leaves the artifact untouched -- without a container and without generated source.
/// The defaults are the reviewed implementations, and nothing passes probes in a guest.
export async function observeGeneratedArtifact(raw, probes = {}) {
  const securityProbe = probes.securityProbe ?? security;
  const syntaxProbe = probes.checkJs ?? checkJs;
  const assetProbe = probes.linkedAssets ?? linkedAssets;
  const renderProbe = probes.browserRender ?? browserRender;
  const { files, binding } = readGeneratedPayload(raw);
  const receipt = emptyReceipt(binding);

  // Every file is still exactly what the host sealed. Reconstruction that drifted by
  // one byte is a different artifact, and the digest the trial reports would be a lie.
  for (const [, entry] of files) {
    if (createHash('sha256').update(Buffer.from(entry.content, 'utf8')).digest('hex') !== entry.sha256) {
      return { ...receipt, reason: 'GENERATED_SOURCE_CHANGED' };
    }
  }

  const checks = await securityProbe();
  receipt.security = { ...checks };
  const cases = Object.keys(checks);
  if (cases.length === 0 || !cases.every(name => checks[name] === true)) {
    // Nothing is served. The artifact was never reached, so its checks stay null.
    return { ...receipt, reason: 'SECURITY_CASES_FAILED' };
  }

  receipt.networkDisabled = checks.outbound_and_host_service_denied === true
    && checks.child_network_denied === true;
  receipt.checks.javascript_syntax = [...files]
    .filter(([name]) => name.endsWith('.js'))
    .every(([, entry]) => syntaxProbe(entry.content));
  receipt.checks.local_assets_linked = assetProbe(files);

  // The browser is reached only when the static checks already hold, because a page
  // that cannot parse has nothing to tell us about rendering.
  receipt.checks.browser_rendered = receipt.checks.javascript_syntax && receipt.checks.local_assets_linked
    ? await renderProbe(files)
    : null;
  return receipt;
}

if (process.argv.includes('--run-generated-artifact-observation')) {
  let receipt;
  try {
    if (process.platform !== 'linux' || process.getuid?.() !== 1000) fail('GENERATED_GUEST_REQUIRED');
    receipt = await observeGeneratedArtifact(PAYLOAD);
  } catch (error) {
    const code = /^[A-Z_]{3,90}$/.test(error?.message ?? '') ? error.message : 'GENERATED_OBSERVATION_BLOCKED';
    receipt = { schemaVersion: 1, reason: code, recordedAtUtc: new Date().toISOString() };
  }

  process.stdout.write(JSON.stringify(receipt) + '\n');
  if (receipt.reason !== null || !CHECKS.every(name => receipt.checks?.[name] === true)) process.exitCode = 2;
}
