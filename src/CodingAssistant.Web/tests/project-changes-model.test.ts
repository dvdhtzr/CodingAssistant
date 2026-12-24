import { test } from 'node:test';
import assert from 'node:assert/strict';
import { changeReason, patchFiles, projectChanges } from '../src/product/projectChangesModel.ts';

const importId = '1'.repeat(32);
const change = (more: object = {}) => ({
  id: 'a'.repeat(32),
  sourceRevision: 'c'.repeat(64),
  request: 'Show the date of each note.',
  status: 'Proposed',
  errorCode: null,
  model: 'local:9b',
  summary: 'Each note shows its date.',
  patch: 'x',
  patchSha256: 'd'.repeat(64),
  createdUtc: '2026-12-23T00:00:00Z',
  ...more,
});
const read = (more: object = {}, id = importId) =>
  projectChanges({ importId: id, changes: [change(more)] }, importId);

test('a saved change is read only when it is complete and of this import', () => {
  assert.equal(read()[0]!.status, 'Proposed');
  assert.throws(() => read({ patch: null }));
  assert.throws(() => read({ status: 'Verified' }));
  assert.throws(() => read({}, '2'.repeat(32)));
  assert.match(changeReason('MODEL_OUTPUT_REJECTED'), /more exactly/);
});

test('a patch is split into files, and project text that looks like a header stays text', () => {
  const files = patchFiles(
    [
      'diff --git a/a.sql b/a.sql',
      '--- a/a.sql',
      '+++ b/a.sql',
      '@@ -1,2 +1,2 @@',
      ' first\r',
      '--- a comment',
      '+++ b/another.sql',
      '\\ No newline at end of file',
      'diff --git a/new.txt b/new.txt',
      'new file mode 100644',
      '--- /dev/null',
      '+++ b/new.txt',
      '@@ -0,0 +1,1 @@',
      '+hello',
      '',
    ].join('\n'),
  );
  assert.deepEqual(
    files.map((f) => [f.path, f.isNew, f.lines.map((l) => l.kind)]),
    [
      ['a.sql', false, ['place', 'same', 'removed', 'added']],
      ['new.txt', true, ['place', 'added']],
    ],
  );
  assert.equal(files[0]!.lines[1]!.text, 'first');
  assert.equal(files[0]!.lines[3]!.text, '++ b/another.sql');
});
