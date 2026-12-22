import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import test from 'node:test';
import { compare, readReport, sourcePath } from '../../../tools/coverage/check-floors.mjs';

const root = new URL('../../../', import.meta.url);
const store = 'src/CodingAssistant.Domain/A.cs';
const migration = 'src/CodingAssistant.Infrastructure/Persistence/Migrations/1_First.cs';
const report = [
  `<class name="A" filename="/work/${store}">`,
  '<line number="1" hits="0"/><line number="2" hits="0"/>',
  '</class>',
  // The same file again, as compilers report nested classes, and with Windows separators.
  `<class name="A/B" filename="C:\\work\\${store.replaceAll('/', '\\')}"><line number="2" hits="4"/></class>`,
  `<class name="M" filename="/work/${migration}"><line number="1" hits="1"/></class>`,
  '<class name="T" filename="/work/tests/CodingAssistant.Domain.Tests/T.cs"><line number="9" hits="1"/></class>',
];

test('a line counts once and is covered when any class covers it', async () => {
  const files = await readReport(report);
  assert.deepEqual([...files.keys()], [store, migration]);
  assert.deepEqual(
    [...files.get(store)],
    [
      ['1', false],
      ['2', true],
    ],
  );
});

test('a floor fails when coverage is lower or the code is not in the report', async () => {
  const files = await readReport(report);
  const rows = compare(files, [
    { path: 'src/CodingAssistant.Domain/', floor: 50 },
    { path: store, floor: 51 },
    { path: 'src/CodingAssistant.Gone/', floor: 0 },
    { path: 'src/CodingAssistant.Infrastructure/', floor: 0 },
    { path: migration.replace('1_First.cs', ''), floor: 100 },
  ]);
  // Migrations are left out of their project, which here leaves the project without any code.
  assert.deepEqual(
    rows.map((row) => [row.percent, row.ok]),
    [
      [50, true],
      [50, false],
      [null, false],
      [null, false],
      [100, true],
    ],
  );
});

test('generated code is left out and every floor names existing code', () => {
  assert.equal(sourcePath('/work/src/CodingAssistant.Host/obj/Debug/X.g.cs'), null);
  assert.equal(
    sourcePath(
      '/work/src/CodingAssistant.Infrastructure/Persistence/Migrations/1_First.Designer.cs',
    ),
    null,
  );
  const { projects, dataChanges } = JSON.parse(
    readFileSync(new URL('tools/coverage/floors.json', root), 'utf8'),
  );
  for (const { path } of [...projects, ...dataChanges])
    assert.ok(existsSync(new URL(path, root)), path);
});
