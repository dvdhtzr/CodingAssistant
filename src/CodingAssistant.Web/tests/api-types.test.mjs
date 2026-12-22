import assert from 'node:assert/strict';
import { cpSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { generators, outOfDate } from '../scripts/api-types.mjs';

const generated = fileURLToPath(new URL('../src/product/generated', import.meta.url));

test('every generated file has a generator', () => {
  const written = generators
    .flatMap(([, files]) => files)
    .filter((name) => name.endsWith('.ts'))
    .sort();
  assert.deepEqual(readdirSync(generated).sort(), written);
});

test('a changed or missing file is out of date, other line endings are not', () => {
  const folder = mkdtempSync(join(tmpdir(), 'ca-api-types-test-'));
  try {
    cpSync(generated, folder, { recursive: true });
    const product = join(folder, 'product.generated.ts');
    const original = readFileSync(product, 'utf8').replace(/\r\n/g, '\n');
    writeFileSync(product, original.replace(/\n/g, '\r\n'));
    assert.deepEqual(outOfDate(folder), []);

    writeFileSync(product, original + '// changed\n');
    rmSync(join(folder, 'next.generated.ts'));
    assert.deepEqual(outOfDate(folder), ['product.generated.ts', 'next.generated.ts']);
  } finally {
    rmSync(folder, { recursive: true, force: true });
  }
});
