import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { addressesOf, requireApproval, route } from '../src/knowledge/documentationModel.ts';

const staged = 'c'.repeat(32);
const panel = readFileSync(
  new URL('../src/knowledge/DocumentationCuration.tsx', import.meta.url),
  'utf8',
);
const api = readFileSync(new URL('../src/knowledge/documentationApi.ts', import.meta.url), 'utf8');

test('addresses are one a line, and blank lines are not addresses', () => {
  assert.deepEqual(addressesOf(''), []);
  assert.deepEqual(addressesOf('   \n\n  '), []);
  assert.deepEqual(
    addressesOf(
      ' https://docs.python.org/3.13/library/csv.html \n\nhttps://docs.python.org/3.13/library/json.html',
    ),
    [
      'https://docs.python.org/3.13/library/csv.html',
      'https://docs.python.org/3.13/library/json.html',
    ],
  );
});

test('only the owner approval phrase leaves the page', () => {
  const confirmation = 'APPROVE KNOWLEDGE ' + 'a'.repeat(64);
  assert.equal(requireApproval(confirmation), confirmation);
  for (const wrong of [
    '',
    'APPROVE KNOWLEDGE',
    'APPROVE KNOWLEDGE ' + 'a'.repeat(63),
    'APPROVE KNOWLEDGE ' + 'A'.repeat(64),
    'approve knowledge ' + 'a'.repeat(64),
    'REVOKE KNOWLEDGE ' + 'a'.repeat(64),
    'APPROVE KNOWLEDGE ' + 'a'.repeat(64) + ' and run it',
  ]) {
    assert.throws(() => requireApproval(wrong as string), /Invalid confirmation preview/);
  }
});

test('a passage id that is not one is refused here, before any request', () => {
  for (const id of ['', 'nope', 'a'.repeat(31), 'A'.repeat(32), '../../projects', 'a'.repeat(33)]) {
    for (const kind of ['preview', 'approve', 'discard'] as const) {
      assert.throws(() => route({ kind, id }), /Invalid staged passage/);
    }
  }
});

test('each call is one fixed route, built from the id and nothing else', () => {
  assert.deepEqual(route({ kind: 'read' }), { path: '/read', method: 'POST' });
  assert.deepEqual(route({ kind: 'preview', id: staged }), {
    path: '/staged/' + staged + '/preview',
    method: 'POST',
  });
  assert.deepEqual(route({ kind: 'approve', id: staged }), {
    path: '/staged/' + staged + '/approve',
    method: 'POST',
  });
  assert.deepEqual(route({ kind: 'discard', id: staged }), {
    path: '/staged/' + staged,
    method: 'DELETE',
  });
});

test('the addresses it calls are its own project, under knowledge', () => {
  assert.match(api, /projectPath\(project\) \+ '\/knowledge\/documentation'/);
  // Every route is built from that path and a fixed suffix, so no caller composes one.
  assert.match(api, /documentationPath\(project\) \+ path/);
  assert.equal(api.includes('fetch('), true);
  assert.equal([...api.matchAll(/fetch\(/g)].length, 1);
});

test('the panel reaches the host only through the module that checks what it sends', () => {
  assert.equal(panel.includes('fetch('), false);
  assert.equal(panel.includes('XMLHttpRequest'), false);
  assert.equal(panel.includes('requireApproval('), true);
});

test('the panel tells the owner what reading is, and does not hide a refusal', () => {
  assert.match(panel, /never\s*\n?\s*instruction/);
  assert.match(panel, /Reading documentation is disabled/);
  assert.match(panel, /Nothing was staged/);
  // The owner's own phrase is previewed before it can be approved.
  assert.match(panel, /Preview the approval first/);
});

test('every purpose the host accepts is offered, by the name the host takes', () => {
  const names = [...panel.matchAll(/\{ name: '([A-Za-z]+)', label: '([^']+)'/g)].map((m) => m[1]);
  assert.deepEqual(names, [
    'Requirements',
    'Architecture',
    'Planning',
    'Implementation',
    'IndependentLeadReview',
    'IndependentQaReview',
  ]);
});
