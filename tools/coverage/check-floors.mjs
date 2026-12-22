// Compares a Cobertura report of the .NET tests with floors.json and fails when a floor is broken.
// Runs no tests. Usage: node tools/coverage/check-floors.mjs REPORT [FLOORS]
import { createReadStream, readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { fileURLToPath, pathToFileURL } from 'node:url';

const here = dirname(fileURLToPath(import.meta.url));

/** The path from the repository root, or null for files that are not hand-written product code. */
export function sourcePath(filename) {
  const path = filename.replaceAll('\\', '/');
  const start = path.lastIndexOf('/src/CodingAssistant.');
  const local = start < 0 ? path : path.slice(start + 1);
  if (!local.startsWith('src/CodingAssistant.') || local.includes('/obj/')) return null;
  return /(\.Designer|ModelSnapshot|\.g|\.generated)\.cs$/.test(local) ? null : local;
}

/** Path -> line number -> covered. A line counts once, however many classes or methods list it. */
export async function readReport(lines) {
  const files = new Map();
  let current = null;
  for await (const line of lines) {
    for (const [tag, name] of line.matchAll(/<(class|line)\b[^>]*>/g)) {
      if (name === 'class') {
        const path = sourcePath(/\bfilename="([^"]*)"/.exec(tag)?.[1] ?? '');
        if (path && !files.has(path)) files.set(path, new Map());
        current = path && files.get(path);
      } else if (current) {
        const number = /\bnumber="(\d+)"/.exec(tag)[1];
        current.set(number, current.get(number) || Number(/\bhits="(\d+)"/.exec(tag)[1]) > 0);
      }
    }
  }
  return files;
}

const migrations = 'src/CodingAssistant.Infrastructure/Persistence/Migrations/';

/** One row per floor. A path that ends in "/" stands for everything below it. */
export function compare(files, floors) {
  return floors.map(({ path, floor }) => {
    let covered = 0;
    let total = 0;
    for (const [name, lines] of files) {
      const included = path.endsWith('/') ? name.startsWith(path) : name === path;
      // Migrations have their own floor; counted in with the project they would hide everything else.
      if (!included || (name.startsWith(migrations) && path !== migrations)) continue;
      total += lines.size;
      for (const hit of lines.values()) if (hit) covered += 1;
    }
    const percent = total ? Math.floor((covered * 1000) / total) / 10 : null;
    return { path, floor, percent, ok: percent !== null && percent >= floor };
  });
}

async function main([report, floorsPath = join(here, 'floors.json')]) {
  if (!report) throw new Error('Usage: node tools/coverage/check-floors.mjs REPORT [FLOORS]');
  const { projects, dataChanges } = JSON.parse(readFileSync(floorsPath, 'utf8'));
  const files = await readReport(createInterface({ input: createReadStream(report), crlfDelay: Infinity }));
  const rows = compare(files, [...projects, ...dataChanges]);
  for (const { path, floor, percent, ok } of rows)
    console.log((ok ? 'ok    ' : 'BELOW ') + (percent === null ? 'missing' : percent.toFixed(1) + '%').padStart(7) +
      '  floor ' + floor + '%  ' + path);
  const broken = rows.filter(row => !row.ok);
  if (broken.length) throw new Error('Coverage is below its floor for: ' + broken.map(row => row.path).join(', '));
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  main(process.argv.slice(2)).catch(error => {
    console.error(error.message);
    process.exitCode = 1;
  });
}
