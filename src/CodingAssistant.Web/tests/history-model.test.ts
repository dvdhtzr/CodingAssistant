import { test } from 'node:test';
import assert from 'node:assert/strict';
import { historyFilterMatches } from '../src/product/historyModel.ts';

const event = (kind: string, category: string, label: string) => ({ kind, category, label });

test('history filters classify saved reset and diagnostic evidence', () => {
  assert.equal(
    historyFilterMatches(
      event('WorkflowReset', 'WORKFLOW', 'Reset workflow to requirements'),
      'Resets',
    ),
    true,
  );
  assert.equal(
    historyFilterMatches(
      event('WorkflowReset', 'WORKFLOW', 'Reset workflow to requirements'),
      'Diagnostics',
    ),
    false,
  );
  assert.equal(
    historyFilterMatches(
      event('RunStopped', 'WORK_SCOPE', 'Engineering run stopped'),
      'Diagnostics',
    ),
    true,
  );
  assert.equal(
    historyFilterMatches(event('RunStopped', 'WORK_SCOPE', 'Engineering run stopped'), 'Runs'),
    true,
  );
});

test('history workflow filter excludes unrelated technical records', () => {
  assert.equal(
    historyFilterMatches(event('Observation', 'PERFORMANCE', 'Model latency recorded'), 'Workflow'),
    false,
  );
  assert.equal(
    historyFilterMatches(event('OwnerApproval', 'APPROVAL', 'Plan approved'), 'Workflow'),
    true,
  );
  assert.equal(
    historyFilterMatches(event('Observation', 'PERFORMANCE', 'Model latency recorded'), 'All'),
    true,
  );
});
