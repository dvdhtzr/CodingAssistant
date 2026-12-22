// Regenerates src/product/generated from the host's own OpenAPI documents, or with --check
// changes nothing and fails when those files are out of date.
// --schemas FOLDER reads documents that a test run already wrote (CA_V9_SCHEMA_OUTPUT).
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const scripts = dirname(fileURLToPath(import.meta.url));
const generated = resolve(scripts, '../src/product/generated');
const repository = resolve(scripts, '../../..');

/** Each generator with the files it writes, in the order of its arguments. */
export const generators = [
  ['generate-product-contract.mjs', ['product.generated.ts', 'report.json']],
  ['generate-next-contract.mjs', ['next.generated.ts']],
  ['generate-engineering-contract.mjs', ['engineering.generated.ts']],
  ['generate-coordination-contract.mjs', ['coordination.generated.ts']],
  ['generate-advanced-contract.mjs', ['advanced.generated.ts', 'capabilities.generated.ts']],
];

const typeFiles = generators.flatMap(([, files]) => files).filter((name) => name.endsWith('.ts'));

function run(command, args, options) {
  const result = spawnSync(command, args, { stdio: 'inherit', ...options });
  if (result.error) throw result.error;
  if (result.status !== 0) throw new Error(command + ' ' + args[0] + ' failed');
}

// Git may check files out with Windows line endings; that is not a difference in the types.
const text = (path) => readFileSync(path, 'utf8').replace(/\r\n/g, '\n');

/** Names of the generated files in `folder` that differ from the ones in `current`. */
export function outOfDate(folder, current = generated) {
  return typeFiles.filter((name) => {
    try {
      return text(join(folder, name)) !== text(join(current, name));
    } catch (error) {
      if (error.code === 'ENOENT') return true;
      throw error;
    }
  });
}

function main(args) {
  const check = args.includes('--check');
  const at = args.indexOf('--schemas');
  const known = args.every(
    (arg, i) => arg === '--check' || arg === '--schemas' || (at >= 0 && i === at + 1),
  );
  if (!known || (at >= 0 && !args[at + 1]))
    throw new Error('Usage: npm run api-types -- [--check] [--schemas FOLDER]');

  const work = mkdtempSync(join(tmpdir(), 'ca-api-types-'));
  try {
    let schemas = work;
    if (at >= 0) schemas = resolve(args[at + 1]);
    else
      run(
        'dotnet',
        [
          'test',
          '--project',
          'tests/CodingAssistant.Host.Tests',
          '--filter-class',
          'CodingAssistant.Host.Tests.V9ProductContractTests',
        ],
        { cwd: repository, env: { ...process.env, CA_V9_SCHEMA_OUTPUT: work } },
      );

    const documents = ['core.openapi.json', 'optional.openapi.json'].map((name) =>
      join(schemas, name),
    );
    for (const [script, files] of generators)
      run(process.execPath, [
        join(scripts, script),
        ...documents,
        ...files.map((name) => join(work, name)),
      ]);

    const changed = outOfDate(work);
    if (check && changed.length)
      throw new Error(
        'Out of date: ' +
          changed.join(', ') +
          '. Run "npm run api-types" in src/CodingAssistant.Web and commit the result.',
      );
    for (const name of changed) writeFileSync(join(generated, name), text(join(work, name)));
    console.log(
      changed.length ? 'Updated ' + changed.join(', ') : 'The generated API types are up to date.',
    );
  } finally {
    rmSync(work, { recursive: true, force: true });
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  try {
    main(process.argv.slice(2));
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  }
}
