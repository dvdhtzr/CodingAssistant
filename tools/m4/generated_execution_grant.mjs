// The conditions the host must have established before a generated artifact could be
// dispatched, decided on this side of the gate -- next to a gate that stays shut.
//
// static_web_candidate_dispatch.mjs already reserves an attempt, creates, audits,
// starts and verifiably removes one disposable rootless container, and already stops
// at requireGeneratedExecutionGrant(), which is a bare refusal with nothing behind it.
// Its own comment says what belongs there: "the later .NET consumed grant and Windows
// process owner must be implemented and separately qualified first." This module is
// the Node half of that grant, written so the conditions are proved while nothing can
// run, rather than at the moment the refusal is lifted.
//
// It starts nothing, creates no container and opens nothing. Every exported path that
// could be mistaken for an admission ends in the same refusal the dispatch ends in.
import { createHash } from 'node:crypto';
import { SECURITY_CASES } from './windows_aet8_trusted_guest.mjs';

const sha = value => createHash('sha256').update(value, 'utf8').digest('hex');
const fail = code => { throw Error(code); };
const digest = value => typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
const pinned = value => typeof value === 'string' && value.length === 71
  && value.startsWith('sha256:') && digest(value.slice(7));
const named = value => typeof value === 'string' && value.length > 0 && value.length <= 64
  && /^[A-Za-z0-9._-]+$/.test(value);
const instant = value => typeof value === 'string' && Number.isFinite(Date.parse(value));
function readTime(readUtc) {
  const now = Date.parse(readUtc);
  if (!Number.isFinite(now)) fail('GENERATED_READ_TIME_INVALID');
  return now;
}

export const ADAPTER_BLOCKER = 'EXECUTION_ADAPTER_NOT_QUALIFIED';
export const AUTHORIZATION_BLOCKER = 'DURABLE_OWNER_EXECUTION_AUTHORIZATION_REQUIRED';
export const PROVENANCE_BLOCKER = 'HOST_PROVENANCE_NOT_ESTABLISHED';
/// A profile that is not the qualified one is a runtime refusal, not a missing
/// authorization: it is what PilotConsentPreview.RequireClosedPolicy's FIRST gate
/// refuses, before the adapter question is reached at all.
export const RUNTIME_BLOCKER = 'EVALUATION_RUNTIME_UNQUALIFIED';

/// The subject digest, computed exactly as the domain computes it
/// (GeneratedExecutionSubject.Digest). Both sides must agree on this or they are
/// deciding about different artifacts while appearing to agree, so a shared vector
/// file holds them equal.
export const SUBJECT_FIELDS = Object.freeze(['artifactSha256', 'scopeSha256', 'reviewBindingSha256',
  'planSha256', 'profileId', 'profileVersion', 'toolchainImageDigest', 'evaluatorImageDigest']);

export function subjectDigest(subject) {
  if (!subject || typeof subject !== 'object') fail('GENERATED_SUBJECT_INVALID');
  const invalid = !digest(subject.artifactSha256) || !digest(subject.scopeSha256)
    || !digest(subject.reviewBindingSha256) || !digest(subject.planSha256)
    || !named(subject.profileId) || !named(subject.profileVersion)
    || !pinned(subject.toolchainImageDigest) || !pinned(subject.evaluatorImageDigest);
  if (invalid) fail('GENERATED_SUBJECT_INVALID');
  return sha(['codingassistant-generated-execution-subject-v1',
    ...SUBJECT_FIELDS.map(field => subject[field])].join('\n'));
}

export const confirmationPhrase = subjectSha256 =>
  'AUTHORIZE GENERATED VERIFICATION ' + subjectSha256;

/// What can be decided BEFORE anything runs: the profile the registry pins, and whether
/// the owner said yes to this exact subject. This is all a gate standing in front of a
/// run can honestly check -- there is no receipt yet, and there never will be unless
/// something runs.
export function preRunBlockers(attempt, readUtc) {
  const { subject, authorization, confirmation, profile } = attempt ?? {};
  const now = readTime(readUtc);
  const blockers = [];
  const expected = subjectDigest(subject);

  // The runtime profile the registry pins, and nothing a caller passed in. On the .NET
  // side this is read from the registry rather than handed in, which is why it refuses
  // on its own terms and ahead of everything else.
  const profileWrong = !profile || profile.qualificationStatus !== 'QUALIFIED'
    || profile.profileId !== subject.profileId || profile.version !== subject.profileVersion
    || profile.toolchainImageDigest !== subject.toolchainImageDigest
    || profile.evaluatorImageDigest !== subject.evaluatorImageDigest;
  if (profileWrong) blockers.push(RUNTIME_BLOCKER);

  // The owner said yes to THIS artifact, before the host read it back, and only once.
  const authorizationWrong = !authorization || authorization.spentByAttemptId != null
    || authorization.subjectSha256 !== expected
    || confirmation !== confirmationPhrase(expected)
    || !instant(authorization.grantedUtc) || !instant(authorization.expiresUtc)
    || Date.parse(authorization.grantedUtc) > now || now >= Date.parse(authorization.expiresUtc)
    || Date.parse(authorization.expiresUtc) - Date.parse(authorization.grantedUtc) > 2 * 60 * 60 * 1000;
  if (authorizationWrong) blockers.push(AUTHORIZATION_BLOCKER);
  return Object.freeze(blockers);
}

/// What can only be decided AFTER a run, from a receipt: whether it is about the attempt
/// this host reserved, on this host, under those images. A gate in front of the run
/// cannot ask this, so it is a separate call made where a receipt is read.
export function postRunBlockers(attempt, readUtc) {
  const { subject, reservation, receipt } = attempt ?? {};
  const now = readTime(readUtc);
  const expected = subjectDigest(subject);
  const securityComplete = receipt?.security &&
    Object.keys(receipt.security).length === SECURITY_CASES.length &&
    SECURITY_CASES.every(name => receipt.security[name] === true);
  const wrong = !receipt || !reservation || !securityComplete
    || receipt.attemptId !== reservation.attemptId
    || receipt.challengeSha256 !== reservation.challengeSha256
    || receipt.subjectSha256 !== expected
    || receipt.toolchainImageDigest !== subject.toolchainImageDigest
    || receipt.evaluatorImageDigest !== subject.evaluatorImageDigest
    || receipt.networkDisabled !== true || receipt.imagePulled !== false
    || receipt.containerRemoved !== true || receipt.reason != null
    || !instant(receipt.recordedAtUtc) || !instant(reservation.reservedUtc)
    || Date.parse(receipt.recordedAtUtc) < Date.parse(reservation.reservedUtc)
    || Date.parse(receipt.recordedAtUtc) > now;
  return Object.freeze(wrong ? [PROVENANCE_BLOCKER] : []);
}

/// Every reason this attempt could not be admitted, in a fixed order, with an empty
/// list meaning only that the first two blockers would be answered. The adapter
/// blocker is NOT in this list because it is not decided by code: see requireClosed.
export function generatedExecutionBlockers(attempt, readUtc) {
  return Object.freeze([...preRunBlockers(attempt, readUtc), ...postRunBlockers(attempt, readUtc)]);
}

/// What the dispatch's gate would call. It establishes the conditions and then refuses
/// anyway, with the refusal the whole lane ends in. There is no argument, environment
/// variable or callback that turns this into a pass; the two acts that would are the
/// owner's, and they are written out in
/// docs/qualification/EXECUTION_ADAPTER_OWNER_ACTS.md.
export function requireClosedGeneratedExecution(attempt, readUtc) {
  const blockers = generatedExecutionBlockers(attempt, readUtc);
  if (blockers.length > 0) fail(blockers[0]);
  fail('EVALUATION_EXECUTION_ADAPTER_NOT_QUALIFIED');
}

/// What a gate standing in front of a run calls: establish what is knowable now, refuse
/// with the first thing that is not answered, and otherwise refuse anyway with the
/// refusal the whole lane ends in. With no grant at all -- which is every caller today --
/// it refuses with that same adapter code and checks nothing, so wiring this in front of
/// an existing dispatch changes no caller's outcome.
export function requireClosedBeforeRun(grant, readUtc) {
  if (grant != null) {
    const blockers = preRunBlockers(grant, readUtc);
    if (blockers.length > 0) fail(blockers[0]);
  }

  fail('EVALUATION_EXECUTION_ADAPTER_NOT_QUALIFIED');
}
