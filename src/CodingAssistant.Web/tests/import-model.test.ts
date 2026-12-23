import { test } from 'node:test';
import assert from 'node:assert/strict';
import { leftOut } from '../src/product/importModel.ts';

test('an import says in plain words how many files were left out and why', () => {
  const value = leftOut([
    'EXCLUDED_SOURCE_FILES:5',
    'EXCLUDED_BUILD_OR_DEPENDENCY_DIRECTORY:2',
    'EXCLUDED_UNSUPPORTED_FILE_TYPE:2',
    'EXCLUDED_TOO_LARGE:1',
  ]);
  assert.equal(value.total, 5);
  assert.equal(value.nothingReadable, false);
  assert.deepEqual(
    value.reasons.map((r) => r.words),
    [
      '2 files, in a dependency or build output folder',
      '2 files, of a file type this reader does not read',
      '1 file, larger than 192 KB on its own, or past the 10 MB total',
    ],
  );
});

test('an import with nothing left out says so, and an unreadable commit says that', () => {
  const clean = leftOut([]);
  assert.equal(clean.total, 0);
  assert.deepEqual(clean.reasons, []);
  assert.equal(clean.nothingReadable, false);
  assert.equal(leftOut(['NO_INDEXABLE_SOURCE']).nothingReadable, true);
});

test('a diagnostic this page does not understand is ignored, never shown raw', () => {
  const value = leftOut([
    'PARTIAL_SOURCE',
    'EXCLUDED_UNSUPPORTED_FILE_TYPE:not-a-number',
    'EXCLUDED_TOO_LARGE:0',
    'SEMANTIC_ANALYSIS_UNAVAILABLE',
    'EXCLUDED_NOT_UTF8_TEXT:3',
  ]);
  assert.equal(value.total, 3);
  assert.deepEqual(
    value.reasons.map((r) => r.code),
    ['EXCLUDED_NOT_UTF8_TEXT'],
  );
});

test('the same reason twice is refused rather than counted twice', () => {
  assert.throws(() => leftOut(['EXCLUDED_TOO_LARGE:1', 'EXCLUDED_TOO_LARGE:2']));
});
