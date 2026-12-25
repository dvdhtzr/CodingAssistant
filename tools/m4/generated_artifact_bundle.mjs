#!/usr/bin/env node
// Host-side bundler for the generated-artifact guest. It inlines the reviewed guest
// modules into one self-contained source with the payload already sealed in, the way
// windows_candidate_fixture_qualification.mjs does for the trusted fixture.
//
// The reviewed modules' own bytes never change. Where the guest needs a function that
// those modules keep private, it is exported in THIS embedded copy only, by an exact
// one-occurrence rewrite that fails if the original moved. That is deliberate: the
// alternative is a second copy of the security probe or the three checks, and two
// copies are two things that can disagree, with the one that mattered being whichever
// the attempt happened to use.
//
// Nothing here starts a container, pulls an image or runs the guest.
import fs from 'node:fs';
import { createHash } from 'node:crypto';

const sha = value => createHash('sha256').update(value).digest('hex');
const b64 = value => Buffer.from(value).toString('base64');
const fail = code => { throw Error(code); };

/// The exact closure the guest may be built from. A module outside this list is not
/// reviewed for a guest, so it is refused rather than resolved.
export const MODULES = Object.freeze([
  'windows_aet8_trusted_guest.mjs',
  'windows_chromium_sandbox_guest.mjs',
  'windows_aet8_pipe_driver.mjs',
  'calculation_journal_contract.mjs',
  'generated_zip_smoke_guest.mjs',
  'generated_artifact_guest.mjs',
]);

/// What each embedded copy exports that its original keeps private, and nothing else.
const EXPORTS = Object.freeze({
  'windows_aet8_trusted_guest.mjs': [['async function security(){', 'export async function security(){']],
  'generated_zip_smoke_guest.mjs': [
    ['function safe(p){', 'export function safe(p){'],
    ['function checkJs(text){', 'export function checkJs(text){'],
    ['function linkedAssets(files){', 'export function linkedAssets(files){'],
    ['async function browserRender(files){', 'export async function browserRender(files){'],
  ],
});

function read(name) {
  if (!MODULES.includes(name)) fail('GUEST_MODULE_NOT_REVIEWED');
  const url = new URL('./' + name, import.meta.url);
  const stat = fs.lstatSync(url);
  if (!stat.isFile() || stat.isSymbolicLink() || stat.size > 100_000) fail('GUEST_MODULE_INVALID');
  return fs.readFileSync(url, 'utf8').replace(/\r\n/g, '\n');
}

function replaceOnce(text, from, to) {
  if (text.split(from).length !== 2) fail('GUEST_BUNDLE_CHANGED');
  return text.replace(from, () => to);
}

/// One self-contained guest source with the payload sealed in. The payload is the
/// host's, built from the artifact it reconstructed and the attempt it reserved; the
/// guest reads it and nothing else.
export function generatedArtifactGuestSource(payload) {
  if (!payload || payload.schemaVersion !== 1 || !Array.isArray(payload.files)) fail('GUEST_PAYLOAD_INVALID');
  const sources = Object.fromEntries(MODULES.map(name => [name, read(name)]));
  const hashes = Object.fromEntries(MODULES.map(name => [name, sha(sources[name])]));
  const cache = new Map();

  function bundle(name, ancestors = []) {
    if (ancestors.includes(name) || !Object.hasOwn(sources, name)) fail('GUEST_BUNDLE_CHANGED');
    if (cache.has(name)) return cache.get(name);
    let code = sources[name];
    for (const [from, to] of EXPORTS[name] ?? []) {
      code = replaceOnce(code, from, to);
    }

    code = code.replace(/from '\.\/([a-z0-9_]+\.mjs)'/g, (_match, dependency) =>
      "from 'data:text/javascript;base64," + b64(bundle(dependency, [...ancestors, name])) + "'");

    // After inlining, a relative import left anywhere means the closure is not closed
    // and the guest would resolve something from a filesystem it must not read.
    if (/from ['"]\.\.?\//.test(code)) fail('GUEST_BUNDLE_CHANGED');
    cache.set(name, code);
    return code;
  }

  const sealed = replaceOnce(bundle('generated_artifact_guest.mjs'),
    "'__CA_GENERATED_ARTIFACT_PAYLOAD__'", JSON.stringify(b64(JSON.stringify(payload))));
  return { source: sealed, hashes, adapterSha256: sha(sealed) };
}
