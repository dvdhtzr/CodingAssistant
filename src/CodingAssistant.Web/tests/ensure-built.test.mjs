import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, utimesSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { buildState, ensureBuilt, needsInstall } from '../scripts/ensure-built.mjs';

const OLD = new Date('2026-01-01T00:00:00Z');
const NEW = new Date('2026-01-02T00:00:00Z');
const LATER = new Date('2026-01-03T00:00:00Z');

function workspace(t, { built = true, installed = true } = {}) {
  const root = mkdtempSync(path.join(os.tmpdir(), 'ensure-built-'));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  const web = path.join(root, 'web');
  const wwwroot = path.join(root, 'wwwroot');
  const write = (file, time) => {
    mkdirSync(path.dirname(file), { recursive: true });
    writeFileSync(file, 'x');
    utimesSync(file, time, time);
  };
  write(path.join(web, 'src', 'nested', 'App.tsx'), OLD);
  write(path.join(web, 'package-lock.json'), OLD);
  for (const folder of ['src/nested', 'src']) utimesSync(path.join(web, folder), OLD, OLD);
  if (installed) write(path.join(web, 'node_modules', '.package-lock.json'), NEW);
  if (built)
    for (const name of ['observatory/index.html', 'product/product.html'])
      write(path.join(wwwroot, name), NEW);
  return { web, wwwroot };
}

function npm(...results) {
  const calls = [];
  return {
    calls,
    run: (args) => {
      calls.push(args[0]);
      return results.shift() ?? true;
    },
  };
}

test('a current build runs nothing', (t) => {
  const { web, wwwroot } = workspace(t);
  const fake = npm();
  assert.equal(
    ensureBuilt(web, wwwroot, fake.run, () => {}),
    0,
  );
  assert.deepEqual(fake.calls, []);
});

test('a fresh checkout installs and builds', (t) => {
  const { web, wwwroot } = workspace(t, { built: false, installed: false });
  const fake = npm();
  assert.equal(
    ensureBuilt(web, wwwroot, fake.run, () => {}),
    0,
  );
  assert.deepEqual(fake.calls, ['ci', 'run']);
});

test('an edited or deleted source makes the build stale', (t) => {
  const { web, wwwroot } = workspace(t);
  utimesSync(path.join(web, 'src', 'nested', 'App.tsx'), LATER, LATER);
  assert.equal(buildState(web, wwwroot), 'stale');
  utimesSync(path.join(web, 'src', 'nested', 'App.tsx'), OLD, OLD);
  assert.equal(buildState(web, wwwroot), 'current');
  utimesSync(path.join(web, 'src', 'nested'), LATER, LATER);
  assert.equal(buildState(web, wwwroot), 'stale');
});

test('one missing output counts as missing', (t) => {
  const { web, wwwroot } = workspace(t);
  rmSync(path.join(wwwroot, 'observatory'), { recursive: true });
  assert.equal(buildState(web, wwwroot), 'missing');
});

test('a changed lock file reinstalls packages', (t) => {
  const { web } = workspace(t);
  assert.equal(needsInstall(web), false);
  utimesSync(path.join(web, 'package-lock.json'), LATER, LATER);
  assert.equal(needsInstall(web), true);
});

test('a failed install or build is reported', (t) => {
  const { web, wwwroot } = workspace(t, { built: false, installed: false });
  const install = npm(false);
  assert.equal(
    ensureBuilt(web, wwwroot, install.run, () => {}),
    1,
  );
  assert.deepEqual(install.calls, ['ci']);
  assert.equal(
    ensureBuilt(web, wwwroot, npm(true, false).run, () => {}),
    1,
  );
});
