// Builds the frontend when its output is missing or older than its sources.
// Called by the launchers before the host starts; does nothing when the build is current.
import { spawnSync } from 'node:child_process';
import { existsSync, readdirSync, statSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const INPUTS = [
  'src',
  'index.html',
  'product.html',
  'package.json',
  'package-lock.json',
  'tsconfig.json',
  'vite.config.mjs',
  'vite.product.config.mjs',
];
const OUTPUTS = ['observatory/index.html', 'product/product.html'];

function newest(target) {
  const info = statSync(target);
  if (!info.isDirectory()) return info.mtimeMs;
  // A directory's own time covers files that were deleted.
  return readdirSync(target).reduce(
    (latest, name) => Math.max(latest, newest(path.join(target, name))),
    info.mtimeMs,
  );
}

/** @returns {'current' | 'missing' | 'stale'} */
export function buildState(web, wwwroot) {
  const outputs = OUTPUTS.map((name) => path.join(wwwroot, name));
  if (!outputs.every(existsSync)) return 'missing';
  const built = Math.min(...outputs.map((file) => statSync(file).mtimeMs));
  const inputs = INPUTS.map((name) => path.join(web, name)).filter(existsSync);
  return Math.max(...inputs.map(newest)) > built ? 'stale' : 'current';
}

/** npm writes this marker when it finishes installing, so an interrupted install is not trusted. */
export function needsInstall(web) {
  const marker = path.join(web, 'node_modules', '.package-lock.json');
  return (
    !existsSync(marker) ||
    statSync(path.join(web, 'package-lock.json')).mtimeMs > statSync(marker).mtimeMs
  );
}

/** @returns {number} process exit code */
export function ensureBuilt(web, wwwroot, npm, log = console.log) {
  const state = buildState(web, wwwroot);
  if (state === 'current') return 0;

  log(
    state === 'missing'
      ? 'Building the frontend for the first time. This can take a few minutes.'
      : 'The frontend changed since it was last built. Rebuilding it.',
  );
  const built =
    (!needsInstall(web) || npm(['ci', '--no-audit', '--no-fund'])) && npm(['run', 'build']);
  if (built) return 0;

  log('The frontend build failed. Review the npm output above.');
  return 1;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const web = fileURLToPath(new URL('..', import.meta.url));
  const wwwroot = path.join(web, '..', 'CodingAssistant.Host', 'wwwroot');
  // npm is a .cmd file on Windows, which only starts through a shell. The arguments are constants.
  process.exitCode = ensureBuilt(
    web,
    wwwroot,
    (args) =>
      spawnSync(['npm', ...args].join(' '), { cwd: web, stdio: 'inherit', shell: true }).status ===
      0,
  );
}
