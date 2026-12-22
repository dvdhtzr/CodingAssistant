import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createMutationLedger } from '../src/product/mutationLedger.ts';

test('uncertainty follows the project and reconciles only the exact original reader', async () => {
  const ledger = createMutationLedger();
  let original = 0,
    other = 0,
    updates = 0;
  const unsubscribe = ledger.subscribe(() => updates++);
  const a = ledger.begin('a', async () => {
    original++;
  });
  assert.ok(a);
  assert.equal(ledger.snapshot('a'), 'busy');
  assert.equal(ledger.rereading('a'), false);
  assert.equal(ledger.begin('a'), null);
  const b = ledger.begin('b');
  assert.ok(b);
  b.settle(false);
  a.settle(true);
  assert.equal(ledger.snapshot('a'), 'uncertain');
  assert.equal(ledger.begin('a'), null);
  assert.equal(ledger.snapshot('b'), 'idle');
  const r = ledger.reconcile('a', async () => {
    other++;
  });
  assert.ok(r?.reader);
  assert.equal(ledger.rereading('a'), true);
  await r.reader(new AbortController().signal);
  r.settle(false);
  assert.equal(original, 1);
  assert.equal(other, 0);
  assert.equal(ledger.snapshot('a'), 'idle');
  assert.equal(ledger.rereading('a'), false);
  unsubscribe();
  assert.ok(updates >= 6);
});
test('failed or abandoned reconciliation remains fenced and a stale claim cannot release a newer one', () => {
  const ledger = createMutationLedger();
  const a = ledger.begin('a', async () => {});
  assert.ok(a);
  a.settle(true);
  const r = ledger.reconcile('a', async () => {});
  assert.ok(r);
  r.settle(true);
  assert.equal(ledger.snapshot('a'), 'uncertain');
  const retry = ledger.reconcile('a', async () => {});
  assert.ok(retry);
  a.settle(false);
  r.settle(false);
  assert.equal(ledger.snapshot('a'), 'busy');
  retry.settle(false);
  assert.equal(ledger.snapshot('a'), 'idle');
});
